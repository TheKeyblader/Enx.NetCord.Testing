using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>What the handler observed for one request, handed back to the transport that sent it.</summary>
internal sealed class ProbeRequestOutcome
{
    /// <summary>The status of the last attempt.</summary>
    public int Status { get; set; }

    /// <summary>The headers of the last attempt, names in lower case.</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.Ordinal);

    /// <summary>The body of the last attempt.</summary>
    public string BodyText { get; set; } = string.Empty;

    /// <summary>Duration of the last attempt, in milliseconds.</summary>
    public long ElapsedMs { get; set; }

    /// <summary>How many times the request was sent.</summary>
    public int Attempts { get; set; }

    /// <summary>True when the last response is a 429 that was not replayed any further.</summary>
    public bool RateLimitExhausted { get; set; }

    /// <summary>Why it was not replayed, with the wait Discord announced.</summary>
    public string? RateLimitReason { get; set; }

    /// <summary>The <c>seq</c> of the journal entry of the last attempt.</summary>
    public long JournalSeq { get; set; }
}

/// <summary>
/// The only way a REST request leaves the tool (ADR 0015 section 2): it refuses anything outside
/// <c>https://discord.com/api/v10/</c> and any target the policy does not allow, adds the credentials and the
/// <c>User-Agent</c>, journals every attempt, replays a 429 after the wait Discord asks for, spaces the requests, counts the
/// invalid responses, and sends one request at a time.
/// </summary>
internal sealed partial class ProbeHttpHandler(HttpMessageHandler inner, RestRuntime runtime, TimeProvider time) : DelegatingHandler(inner)
{
    /// <summary>The only base URI a request may have.</summary>
    internal const string ApiBase = "https://discord.com/api/v10";

    /// <summary>Option key carrying the request description.</summary>
    internal static readonly HttpRequestOptionsKey<ProbeRestRequest> RequestKey = new("probe.request");

    /// <summary>Option key carrying the outcome object the handler fills.</summary>
    internal static readonly HttpRequestOptionsKey<ProbeRequestOutcome> OutcomeKey = new("probe.outcome");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, DateTimeOffset> _bucketUntil = new(StringComparer.Ordinal);
    private DateTimeOffset _globalUntil;
    private DateTimeOffset _lastSent;

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(RequestKey, out var info) || !request.Options.TryGetValue(OutcomeKey, out var outcome))
        {
            throw new ProbeGuardException(
                "A request without a probe description was refused: every request goes through the probe transport."
            );
        }

        info.Trace?.Held();
        var path = CheckHost(request.RequestUri);
        var bodyBytes = request.Content is null
            ? null
            : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        // Of a multipart body, only payload_json is text: the guards and the journal never decode the files. A form has none.
        var bodyText =
            info.Form is not null || info.RawBytes is not null ? null
            : info.Files.Count > 0 ? info.Body
            : bodyBytes is null ? null
            : Encoding.UTF8.GetString(bodyBytes);
        // The guards read what actually leaves, the parts of a multipart body included.
        var payload = await GuardPayload.ReadAsync(request.Content, cancellationToken).ConfigureAwait(false);
        runtime.Policy.Check(request.Method, path, payload, info.Exemption);
        var authorization = runtime.Credentials.HeaderFor(info.Auth);
        if (runtime.Budget.Exhausted && !info.IsCleanup)
        {
            throw new ProbeAbortException("The budget of invalid responses (401, 403, 429) is spent: the run stops.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var guarded = (path, payload);
            return await SendWithRetriesAsync(request, info, outcome, bodyBytes, bodyText, guarded, authorization, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Checks the host and the version prefix, and returns the path after <c>/api/v10</c>.</summary>
    private static string CheckHost(Uri? uri)
    {
        if (
            uri is null
            || !uri.IsAbsoluteUri
            || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "discord.com", StringComparison.Ordinal)
            || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !uri.AbsolutePath.StartsWith("/api/v10/", StringComparison.Ordinal)
        )
        {
            throw new ProbeGuardException($"The host is frozen to {ApiBase}/: another URI was refused.");
        }

        return uri.AbsolutePath["/api/v10".Length..];
    }

    private async Task<HttpResponseMessage> SendWithRetriesAsync(
        HttpRequestMessage original,
        ProbeRestRequest info,
        ProbeRequestOutcome outcome,
        byte[]? bodyBytes,
        string? bodyText,
        (string Path, GuardPayload Payload) guarded,
        string? authorization,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            info.Trace?.Held();
            await PaceAsync(info, cancellationToken).ConfigureAwait(false);

            using var message = Clone(original, bodyBytes, authorization);
            var started = time.GetTimestamp();
            HttpResponseMessage? received = null;
            byte[] bytes;
            // An upload gets one more second per MiB.
            var limit = runtime.AttemptTimeout + TimeSpan.FromSeconds((bodyBytes?.Length ?? 0) / (1024 * 1024));
            using (var timeout = new CancellationTokenSource(limit, time))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token))
            {
                try
                {
                    info.Trace?.Left();
                    received = await base.SendAsync(message, linked.Token).ConfigureAwait(false);
                    bytes = await received.Content.ReadAsByteArrayAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    // The headers may have arrived before the body timed out: do not leak the response.
                    received?.Dispose();
                    throw new TimeoutException($"the attempt took longer than {limit.TotalSeconds:0.###} s");
                }
                catch
                {
                    received?.Dispose();
                    throw;
                }
            }

            var response = received;

            var elapsed = time.GetElapsedTime(started);
            var text = Encoding.UTF8.GetString(bytes);
            _lastSent = time.GetUtcNow();

            var headers = Flatten(response);
            var status = (int)response.StatusCode;
            // The invites that were there before the run are dropped here: nothing after this line, NetCord included, sees them.
            if (status is >= 200 and < 300 && runtime.Policy.OwnInvites(original.Method, guarded.Path, text) is { } own)
            {
                text = own;
                response.Content = new StringContent(own, Encoding.UTF8, "application/json");
                headers = Flatten(response);
            }

            outcome.Status = status;
            outcome.Headers.Clear();
            foreach (var (name, value) in headers)
            {
                outcome.Headers[name] = value;
            }

            outcome.BodyText = text;
            outcome.ElapsedMs = (long)elapsed.TotalMilliseconds;
            outcome.Attempts = attempt;
            outcome.RateLimitExhausted = false;

            // What the request created is recorded before anything that can fail: the entry below may be refused by the fuse.
            info.Trace?.Answered(status);
            if (status is >= 200 and < 300)
            {
                runtime.Policy.Record(original.Method, guarded.Path, guarded.Payload, info.Exemption, text);
                info.OnSuccess?.Invoke(
                    new ProbeRestResponse(status, headers, text, ProbeRestResponse.ParseBody(text), outcome.ElapsedMs, attempt)
                );
            }

            RegisterSecrets(text);
            long? sinceInteraction = info.InteractionReceivedAt is { } interaction
                ? (long)time.GetElapsedTime(interaction, started).TotalMilliseconds
                : null;
            outcome.JournalSeq = WriteRestEntry(
                info,
                original,
                attempt,
                bodyText,
                status,
                headers,
                text,
                outcome.ElapsedMs,
                sinceInteraction
            );
            UpdateBuckets(info, headers);

            if (status is 401 or 403 or 429)
            {
                runtime.Budget.Record();
            }

            TimeSpan? retryAfter = null;
            var globalLimit = false;
            if (status == 429 && TryRetryAfter(text, headers, out var announced, out globalLimit))
            {
                retryAfter = announced;
                Block(info, announced, globalLimit);
            }

            if (status == 429 && !info.Expect429)
            {
                if (attempt <= runtime.MaxRetries && retryAfter is { } wait && wait <= Cap(info) && !runtime.Budget.Exhausted)
                {
                    response.Dispose();
                    await WaitAsync(info, wait, "429", globalLimit, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                outcome.RateLimitExhausted = true;
                outcome.RateLimitReason = retryAfter switch
                {
                    { } tooLong when tooLong > Cap(info) =>
                        $"429 after {attempt} attempt(s): Discord asks to wait {WaitText.Of(tooLong)}, more than the "
                            + $"{WaitText.Of(Cap(info))} the run waits",
                    { } last => $"still a 429 after {attempt} attempts (Discord asks to wait {WaitText.Of(last)})",
                    null => $"still a 429 after {attempt} attempts (no wait announced)",
                };
                if (retryAfter is { } unwaited && unwaited > Cap(info))
                {
                    Announce(info, unwaited, "429", globalLimit, waited: false);
                }
            }

            if (status == 401 && info.Auth != ProbeAuth.None && !info.IsCleanup && info.ExpectedStatuses?.Contains(401) != true)
            {
                throw new ProbeAbortException(
                    "A 401 on a route authenticated by the bot token: the token is wrong or revoked. The run stops."
                );
            }

            if (runtime.Budget.Exhausted && !info.IsCleanup)
            {
                throw new ProbeAbortException("The budget of invalid responses (401, 403, 429) is spent: the run stops.");
            }

            return response;
        }
    }

    private async Task PaceAsync(ProbeRestRequest info, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var key = BucketKey(info);
        var until = DateTimeOffset.MinValue;
        var cause = "pacing";
        if (_lastSent != default && _lastSent + runtime.Pacing > until)
        {
            until = _lastSent + runtime.Pacing;
        }

        if (_bucketUntil.TryGetValue(key, out var bucket) && bucket > until)
        {
            until = bucket;
            cause = "bucket";
        }

        if (_globalUntil > until)
        {
            until = _globalUntil;
            cause = "429";
        }

        var wait = until - now;
        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        var global = cause == "429";
        if (cause != "pacing" && wait > Cap(info))
        {
            Announce(info, wait, cause, global, waited: false);
            throw new ProbeQuotaException(
                $"not sent: the quota of {Route(info)}{(global ? " (global limit)" : string.Empty)} is spent for "
                    + $"{WaitText.Of(wait)}, more than the {WaitText.Of(Cap(info))} the run waits"
            );
        }

        await WaitAsync(info, wait, cause, global, cancellationToken).ConfigureAwait(false);
    }

    private TimeSpan Cap(ProbeRestRequest info) => info.IsCleanup ? runtime.MaxCleanupWait : runtime.MaxWait;

    // A 429 closes its bucket (every bucket when it is global) even when it is not replayed: what shares it does not leave.
    private void Block(ProbeRestRequest info, TimeSpan wait, bool global)
    {
        var until = time.GetUtcNow() + wait;
        if (global)
        {
            _globalUntil = until > _globalUntil ? until : _globalUntil;
            return;
        }

        var key = BucketKey(info);
        _bucketUntil[key] = _bucketUntil.TryGetValue(key, out var known) && known > until ? known : until;
    }

    private async Task WaitAsync(ProbeRestRequest info, TimeSpan wait, string cause, bool global, CancellationToken cancellationToken)
    {
        // The cleanup of a run sends with a token that cannot be cancelled: Ctrl+C does not cut its waits.
        Announce(info, wait, cause, global, waited: true, interruptible: cancellationToken.CanBeCanceled);
        await Task.Delay(wait, time, cancellationToken).ConfigureAwait(false);
    }

    // The journal holds every wait; the console says those of a quota, and those that are too long to be waited.
    private void Announce(ProbeRestRequest info, TimeSpan wait, string cause, bool global, bool waited, bool interruptible = false)
    {
        var entry = new JsonObject
        {
            ["cause"] = cause,
            ["wait_ms"] = (long)wait.TotalMilliseconds,
            ["global"] = global,
            ["scope"] = info.RouteTemplate,
        };
        if (!waited)
        {
            entry["waited"] = false;
        }

        runtime.Journal.Write("rest.wait", info.Step, entry);
        if (cause == "pacing")
        {
            return;
        }

        var limit = (global ? "global " : string.Empty) + (cause == "429" ? "429" : "quota bucket spent");
        var interrupt = interruptible ? "Ctrl+C stops the run" : "the cleanup goes on, Ctrl+C does not stop it";
        var line = waited
            ? $"[wait] {WaitText.Of(wait)} before {Route(info)} ({limit}); {interrupt}"
            : $"[not waited] {Route(info)} is held for {WaitText.Of(wait)} ({limit}), more than {WaitText.Of(Cap(info))}";
        try
        {
            runtime.Notify(line);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A console that cannot take the line must not fail the request: the journal holds the wait.
        }
    }

    private void UpdateBuckets(ProbeRestRequest info, Dictionary<string, string> headers)
    {
        if (
            headers.TryGetValue("x-ratelimit-remaining", out var remaining)
            && remaining == "0"
            && headers.TryGetValue("x-ratelimit-reset-after", out var reset)
            && double.TryParse(reset, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0
        )
        {
            _bucketUntil[BucketKey(info)] = time.GetUtcNow() + TimeSpan.FromSeconds(seconds);
        }
    }

    // Discord shares a bucket between the requests of a route that differ by a minor parameter only (a role, a message, an emoji); the
    // channel, the guild and the webhook with its token are the major ones. The key holds real IDs: it stays in memory.
    private static string BucketKey(ProbeRestRequest info)
    {
        var segments = info.Path.Split('/');
        for (var i = 1; i < segments.Length; i++)
        {
            var major = segments[i - 1] is "channels" or "guilds" or "webhooks";
            if (!major && (segments[i - 1] == "reactions" || ulong.TryParse(segments[i], out _)))
            {
                segments[i] = "{}";
            }
        }

        return info.Method.Method + " " + string.Join('/', segments);
    }

    // What is said of a bucket: the aliases, never an ID nor a token.
    private static string Route(ProbeRestRequest info) => info.Method.Method + " " + info.RouteTemplate;

    private static bool TryRetryAfter(string body, Dictionary<string, string> headers, out TimeSpan wait, out bool isGlobal)
    {
        isGlobal = false;
        wait = default;
        double? seconds = null;
        try
        {
            if (JsonNode.Parse(body) is JsonObject obj)
            {
                if (obj["retry_after"] is JsonValue value && value.TryGetValue<double>(out var retry))
                {
                    seconds = retry;
                }

                isGlobal = obj["global"] is JsonValue flag && flag.TryGetValue<bool>(out var global) && global;
            }
        }
        catch (JsonException)
        {
            // Fall back to the header.
        }

        if (
            seconds is null
            && headers.TryGetValue("retry-after", out var header)
            && double.TryParse(header, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
        )
        {
            seconds = parsed;
        }

        if (seconds is null or < 0)
        {
            return false;
        }

        wait = TimeSpan.FromSeconds(seconds.Value);
        return true;
    }

    private HttpRequestMessage Clone(HttpRequestMessage original, byte[]? bodyBytes, string? authorization)
    {
        var message = new HttpRequestMessage(original.Method, original.RequestUri);
        foreach (var header in original.Headers)
        {
            if (
                header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)
                || header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            message.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (authorization is not null)
        {
            message.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        message.Headers.TryAddWithoutValidation("User-Agent", runtime.UserAgent);
        if (bodyBytes is not null)
        {
            var content = new ByteArrayContent(bodyBytes);
            foreach (var header in original.Content!.Headers)
            {
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            message.Content = content;
        }

        return message;
    }

    private static Dictionary<string, string> Flatten(HttpResponseMessage response)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var header in response.Headers)
        {
            headers[header.Key.ToLowerInvariant()] = string.Join(", ", header.Value);
        }

        foreach (var header in response.Content.Headers)
        {
            headers[header.Key.ToLowerInvariant()] = string.Join(", ", header.Value);
        }

        return headers;
    }

    private long WriteRestEntry(
        ProbeRestRequest info,
        HttpRequestMessage request,
        int attempt,
        string? bodyText,
        int status,
        Dictionary<string, string> headers,
        string text,
        long elapsedMs,
        long? sinceInteraction
    )
    {
        var requestHeaders = info.Headers.Select(h => h).ToList();
        if (request.Content?.Headers.ContentType is { } contentType)
        {
            requestHeaders.Add(new("Content-Type", contentType.ToString()));
        }

        var query = new JsonObject();
        foreach (var (name, value) in info.Query)
        {
            query[name] = value;
        }

        var entry = new JsonObject
        {
            ["attempt"] = attempt,
            ["via"] = info.Via,
            ["auth"] = info.Auth switch
            {
                ProbeAuth.Bot => "bot",
                ProbeAuth.SecondBot => "second-bot",
                _ => "none",
            },
            ["method"] = info.Method.Method,
            ["route"] = info.RouteTemplate,
            ["path"] = info.Path,
            ["query"] = query,
            ["request_headers"] = BodySanitizer.RequestHeaderObject(requestHeaders),
            ["request_body"] =
                info.RawBytes is { } raw ? RawBytesBody(raw)
                : info.Form is { } form ? FormBody(form)
                : info.Files.Count > 0 ? MultipartBody(info.Files, bodyText)
                : Sanitized(bodyText),
            ["status"] = status,
            ["response_headers"] = BodySanitizer.ResponseHeaderObject(headers),
            ["response_body"] = Sanitized(text),
            ["elapsed_ms"] = elapsedMs,
        };
        if (sinceInteraction is { } since)
        {
            entry["since_interaction_ms"] = since;
        }

        return runtime.Journal.Write("rest", info.Step, entry);
    }

    // The content of a file is replaced by its name, type and size (ADR 0015 section 5).
    private JsonObject MultipartBody(IReadOnlyList<ProbeFile> files, string? payload)
    {
        var parts = new JsonArray();
        for (var i = 0; i < files.Count; i++)
        {
            parts.Add((JsonNode)FilePartEntry($"files[{i}]", files[i]));
        }

        return new JsonObject { ["payload_json"] = Sanitized(payload), ["files"] = parts };
    }

    // Bytes that are not text are written escaped, never parsed: they are constants of a scenario, swept like any other text.
    private JsonObject RawBytesBody(ProbeRawBytes raw)
    {
        var written = new JsonObject { ["bytes"] = runtime.Redactor.Sweep(raw.Escaped()), ["length"] = raw.Content.Count };
        if (raw.AsPayloadJson)
        {
            written["part"] = "payload_json";
        }

        return written;
    }

    // The fields go through the same masking as a JSON body; the file is named, typed and sized only.
    private JsonObject FormBody(ProbeForm form)
    {
        var fields = new JsonObject();
        foreach (var (name, value) in form.Fields)
        {
            fields[name] = value;
        }

        return new JsonObject
        {
            ["form"] = Sanitized(fields.ToJsonString()),
            ["files"] = new JsonArray((JsonNode)FilePartEntry(form.FileField, form.File)),
        };
    }

    private static JsonObject FilePartEntry(string name, ProbeFile file) =>
        new()
        {
            ["name"] = name,
            ["filename"] = file.Name,
            ["content_type"] = file.ContentType,
            ["size"] = file.Size,
        };

    private JsonNode? Sanitized(string? body) => BodySanitizer.Body(body, runtime.Redactor, runtime.Journal.ThirdParties);

    /// <summary>Registers webhook tokens found in a response (<c>token</c>, <c>url</c>) before the entry is written.</summary>
    private void RegisterSecrets(string text)
    {
        if (
            text.Length == 0
            || !text.Contains("token", StringComparison.OrdinalIgnoreCase)
                && !text.Contains("/webhooks/", StringComparison.Ordinal)
                && !text.Contains("\"code\"", StringComparison.Ordinal)
        )
        {
            return;
        }

        try
        {
            Walk(JsonNode.Parse(LoneSurrogates.Readable(text)));
        }
        catch (JsonException)
        {
            // Not JSON: the sweep and the fuse still apply to the line.
        }
    }

    private void Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                // An invite lets whoever reads its code into the guild. The code of an error is a number, not a string.
                if (
                    (obj.ContainsKey("channel") || obj.ContainsKey("channel_id") || obj.ContainsKey("guild"))
                    && obj["code"] is JsonValue code
                    && code.TryGetValue<string>(out var invite)
                    && invite.Length >= Redactor.MinimumSecretLength
                )
                {
                    runtime.Redactor.Register(invite, "invite");
                }

                foreach (var (name, value) in obj)
                {
                    if (name == "token" && value is JsonValue token && token.TryGetValue<string>(out var secret) && secret.Length >= 8)
                    {
                        runtime.Redactor.Register(secret, "webhook-token");
                    }
                    else if (value is JsonValue url && url.TryGetValue<string>(out var text))
                    {
                        RegisterWebhookUrl(text);
                    }
                    else
                    {
                        Walk(value);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Walk(item);
                }

                break;
        }
    }

    private void RegisterWebhookUrl(string text)
    {
        var match = WebhookUrl().Match(text);
        if (match.Success && match.Groups["token"].Length >= 8)
        {
            runtime.Redactor.Register(match.Groups["token"].Value, "webhook-token");
        }
    }

    [GeneratedRegex(@"/webhooks/\d+/(?<token>[A-Za-z0-9_.-]+)")]
    private static partial Regex WebhookUrl();
}
