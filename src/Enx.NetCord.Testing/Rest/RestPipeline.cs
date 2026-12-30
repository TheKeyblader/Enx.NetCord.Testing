using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The REST pipeline of ADR 0005: resolution, authentication, structural reading, interception, handler,
/// serialization, rate limit headers and one journal entry per call.
/// </summary>
internal sealed class RestPipeline(RestPipelineContext context)
{
    /// <summary>Processes one transport attempt.</summary>
    /// <param name="request">The request NetCord built.</param>
    /// <param name="defaultAuthorization">The client's default <c>Authorization</c> value, used when the request has none.</param>
    /// <param name="cancellationToken">The attempt's cancellation token.</param>
    /// <returns>The HTTP response.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="NotSupportedException">The operation is not implemented and the fake is in strict mode.</exception>
    public async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        string? defaultAuthorization,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        context.ThrowIfClosed();

        var attempt = new RestAttempt { Method = request.Method.Method.ToUpperInvariant() };
        FakeRestResponse response;
        try
        {
            response = await ProcessAsync(request, defaultAuthorization, attempt, cancellationToken).ConfigureAwait(false);
            if (attempt.Outcome != RestAttemptOutcome.Unimplemented)
            {
                attempt.Outcome = RestAttemptOutcome.Responded;
            }

            attempt.StatusCode = response.Status;
            attempt.ResponseHeaders = [.. response.Headers];
            attempt.ResponseBody = RestRedaction.RedactResponseBody(attempt.RouteTemplate, response.Body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            attempt.Outcome = RestAttemptOutcome.Canceled;
            Record(attempt);
            throw;
        }
        catch (Exception exception)
        {
            attempt.FaultMessage = exception.Message;
            Record(attempt);
            throw;
        }

        Record(attempt);
        return Materialize(request, response);
    }

    // The recording step: the instant is read once here, on the fake's clock and outside any state lock, then the attempt is journaled.
    // A refusal the pipeline answered itself is written to the state here, with the same instant and before the journal entry (ADR 0007,
    // amendment 07B, § 5): a request the journal shows has already left its refusal. Never for a canceled or faulted attempt.
    // The interaction an attempt belongs to is named here too, for every attempt that got a response (the handler called or not), from the
    // detached request: its route parameters still hold the real tokens that the journal entry masks. The journal raises the signal of readers
    // when it adds an attached attempt, so the name is set before the attempt is added.
    private void Record(RestAttempt attempt)
    {
        attempt.RecordedAt = context.TimeProvider.GetUtcNow();
        if (attempt is { Outcome: RestAttemptOutcome.Responded, PendingRefusal: { } refusal })
        {
            refusal.Recorder(refusal.Request, refusal.Status, refusal.Code, attempt.RecordedAt);
        }

        if (attempt is { Outcome: RestAttemptOutcome.Responded, PendingAttachment: { } attachment })
        {
            attempt.InteractionId = attachment.Attacher(attachment.Request);
        }

        // Written once: the journal keeps the attempt, which must not keep the detached request alive.
        attempt.PendingRefusal = null;
        attempt.PendingAttachment = null;

        context.Journal.Record(attempt);
    }

    // Keeps the latest detached request for the note of the route that attaches its attempts to an interaction.
    private static void Track(RestAttempt attempt, FakeRestRequest request)
    {
        if (attempt.PendingAttachment is { } attachment)
        {
            attempt.PendingAttachment = attachment with { Request = request };
        }
    }

    // Marks the attempt, for the recording step, when the route keeps a note of the attempts the pipeline refuses before the handler.
    private static void MarkRefused(RestAttempt attempt, RouteEntry entry, FakeRestRequest request, HttpStatusCode status, int code)
    {
        if (entry.RefusalRecorder is { } recorder)
        {
            attempt.PendingRefusal = new PendingRestRefusal(recorder, request, status, code);
        }
    }

    private async Task<FakeRestResponse> ProcessAsync(
        HttpRequestMessage request,
        string? defaultAuthorization,
        RestAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        var target = RestRequestParser.Parse(request.RequestUri, context.Hostname);
        var resolution = context.Routes.Resolve(attempt.Method, target.Segments);

        attempt.Query = RestRedaction.RedactQuery(target.Query);
        if (resolution.Template is { } template)
        {
            attempt.Path = RestRedaction.RedactResolvedPath(template, target.Segments);
            attempt.RouteTemplate = template;
            attempt.RouteParameters = RestRedaction.RedactParameters(resolution.Parameters);
        }
        else
        {
            attempt.Path = RestRedaction.RedactUnresolvedPath(target.Segments);
        }

        switch (resolution.Kind)
        {
            case RouteResolutionKind.NotFound:
                return HandleUnimplemented(attempt, null);

            case RouteResolutionKind.MethodNotAllowed:
                var notAllowed = FakeRestResponse.From(DiscordError.MethodNotAllowed());
                notAllowed.Headers.Add(new("Allow", string.Join(", ", resolution.AllowedMethods)));
                return notAllowed;
        }

        var entry = resolution.Entry!;
        var authorization = request.Headers.TryGetValues("Authorization", out var values) ? values.FirstOrDefault() : defaultAuthorization;
        var caller = context.Identities.Resolve(authorization);
        if (!caller.Satisfies(entry.Operation.Security))
        {
            return WithOrdinaryHeaders(FakeRestResponse.From(DiscordError.Unauthorized()), entry);
        }

        if (entry.Handler is not { } handler)
        {
            return HandleUnimplemented(attempt, entry);
        }

        var body = await ReadBodyAsync(request, attempt, cancellationToken).ConfigureAwait(false);

        var fakeRequest = new FakeRestRequest(
            entry.Operation,
            resolution.Parameters,
            target.Query,
            body,
            caller,
            context.State,
            auditLogReason: ReadAuditLogReason(request),
            locale: ReadLocale(request)
        );

        // From here on the route may name the interaction of the attempt, whatever the answer is (step 6).
        if (entry.InteractionAttacher is { } attacher)
        {
            attempt.PendingAttachment = new PendingRestAttachment(attacher, fakeRequest);
        }

        // Step 2 bis (ADR 0005, amendments 05C and 05I): a route that declares a scope judges the form of its path and query, then its
        // precondition when it has one, then resolves its guild or channel, access included, before or after the validation of the body as
        // its binding says. Whichever refuses, the request never consumes an interception rule.
        if (entry.Scope is { } routeScope)
        {
            var (formRequest, formError) = ReadRouteForm(entry, fakeRequest);
            if (formError is not null)
            {
                MarkRefused(attempt, entry, fakeRequest, formError.Status, formError.Code);
                return WithOrdinaryHeaders(FakeRestResponse.From(formError), entry);
            }

            fakeRequest = formRequest;
            Track(attempt, fakeRequest);

            // Step 2 bis b (amendment 05I, point 5): the resource of the path that Discord judges before the access and the body.
            if (entry.Precondition?.Invoke(fakeRequest) is { } unmet)
            {
                MarkRefused(attempt, entry, fakeRequest, unmet.Status, unmet.Code);
                return WithOrdinaryHeaders(FakeRestResponse.From(unmet), entry);
            }

            if (
                routeScope.Order == RouteScopeOrder.BeforeValidation
                && ApplyScope(attempt, entry, routeScope, ref fakeRequest) is { } early
            )
            {
                return early;
            }
        }

        // Structural validation: an invalid request never consumes an interception rule (ADR 0005).
        if (entry.Validator is { } validator)
        {
            var validation = validator(fakeRequest);
            if (validation.IsInvalid)
            {
                MarkRefused(attempt, entry, fakeRequest, validation.Error.Status, validation.Error.Code);
                return WithOrdinaryHeaders(FakeRestResponse.From(validation.Error), entry);
            }

            fakeRequest = fakeRequest.WithPayload(validation.Payload);
            Track(attempt, fakeRequest);
        }

        // The reason ranks with the validation of the body, and is only judged on the requests that would sign an entry with it.
        var audited = ReceivesAuditOrigin(caller, entry.Operation.Method, entry.Operation.Template);
        if (audited && CheckAuditLogReason(fakeRequest.AuditLogReason) is { } tooLong)
        {
            MarkRefused(attempt, entry, fakeRequest, tooLong.Status, tooLong.Code);
            return WithOrdinaryHeaders(FakeRestResponse.From(tooLong), entry);
        }

        // Step 3 bis (amendment 05I, § 3): the scope of a route that judges its body first.
        if (
            entry.Scope is { Order: RouteScopeOrder.AfterValidation } lateScope
            && ApplyScope(attempt, entry, lateScope, ref fakeRequest) is { } refused
        )
        {
            return refused;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var effect = context.Interceptions.TryTake(entry.Operation.Key);
        if (effect is not null)
        {
            attempt.Effect = effect.Kind;
            switch (effect.Kind)
            {
                case RestEffectKind.Error:
                    MarkRefused(attempt, entry, fakeRequest, effect.ErrorValue!.Status, effect.ErrorValue.Code);
                    return WithOrdinaryHeaders(FakeRestResponse.From(effect.ErrorValue!), entry);

                case RestEffectKind.RateLimited:
                    MarkRefused(attempt, entry, fakeRequest, HttpStatusCode.TooManyRequests, 0);
                    return CreateRateLimited(entry, effect.RetryAfterSeconds);

                case RestEffectKind.Delay:
                    await DelayAsync(effect.DelayDuration, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The entries the handler's operation writes are signed by the bot, with the reason of the request (ADR 0023, § 1). Set in every
        // case, so that nothing inherited from the caller's flow ever signs a request that receives no origin.
        using var origin = context.State.ActAs(audited ? new AuditOrigin(caller.UserId, fakeRequest.AuditLogReason) : null);
        var result = await handler(fakeRequest, cancellationToken).ConfigureAwait(false);
        return WithOrdinaryHeaders(FakeRestResponse.From(result), entry);
    }

    /// <summary>
    /// Whether the handler of a request runs with an audit log origin: a request of the bot that writes. A route whose path carries a token
    /// (a webhook, an interaction) has none, even when the client also sends the bot's authorization, as NetCord always does (hypothesis,
    /// UR-244).
    /// </summary>
    /// <param name="caller">The resolved caller.</param>
    /// <param name="method">The method of the operation, in upper case.</param>
    /// <param name="template">The template of the operation.</param>
    /// <returns><see langword="true"/> when the request receives an origin.</returns>
    internal static bool ReceivesAuditOrigin(RestCaller caller, string method, string template) =>
        caller.Kind == RestCallerKind.Bot
        && method != "GET"
        && !template.Split('/').Any(segment => segment is ['{', .., '}'] && RestRedaction.IsTokenName(segment[1..^1]));

    // An audit log reason over 512 code points is refused before anything is written, in a 50035 of its own (hypothesis, UR-243).
    private static DiscordError? CheckAuditLogReason(string? reason)
    {
        var errors = new FormErrors();
        return reason is null || FormValidation.CheckMaxLength(reason, "reason", FakeDiscordState.MaxAuditLogReasonLength, errors)
            ? null
            : DiscordError.InvalidFormBody(errors);
    }

    // Step 2 bis a (ADR 0005, amendment 05I, § 1): every Snowflake parameter of the template, in the order of the path, in one 50035; only for
    // a valid path, the whole query in one 50035. Either is answered alone: neither the body nor the state is read. Observed on Discord for one
    // ID and for the query (UR-011, UR-014), and on one route that the errors of the path come without those of the query (UR-160), which is
    // extrapolated to the others; that several errors of the path are united is a hypothesis.
    private static (FakeRestRequest Request, DiscordError? Error) ReadRouteForm(RouteEntry entry, FakeRestRequest request)
    {
        var errors = new FormErrors();
        var ids = new Dictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var segment in entry.Operation.Template.Split('/'))
        {
            if (segment is ['{', .., '}'] && RouteInventory.IsSnowflakeParameter(segment[1..^1]))
            {
                var name = segment[1..^1];
                ids[name] = FormValidation.ReadRouteSnowflake(request, name, errors);
            }
        }

        if (!errors.IsEmpty)
        {
            return (request, DiscordError.InvalidFormBody(errors));
        }

        var queryPayload = entry.QueryReader?.Invoke(request, errors);
        return errors.IsEmpty ? (request.WithRouteForm(ids, queryPayload), null) : (request, DiscordError.InvalidFormBody(errors));
    }

    // Resolves the scope and attaches it to the request, or returns the refusal to answer. The scope is only attached after a successful read,
    // so a request that was refused has none (RestInteractionAttacher).
    private FakeRestResponse? ApplyScope(RestAttempt attempt, RouteEntry entry, RouteScope scope, ref FakeRestRequest request)
    {
        var outcome = ResolveScope(scope, request);
        if (outcome.Error is { } error)
        {
            MarkRefused(attempt, entry, request, error.Status, error.Code);
            return WithOrdinaryHeaders(FakeRestResponse.From(error), entry);
        }

        request = request.WithScope(outcome.Scope);
        Track(attempt, request);
        return null;
    }

    // Resolves the scope by a state read that goes through GuildAccess with the caller of every route (StateCaller.Bot). The lock is released
    // at once; the operation of the handler resolves the same guild or channel again under its own lock, so a channel deleted or a
    // bot removed in between is refused there (ADR 0005, amendment 05C, § 2).
    private static (ResolvedRouteScope Scope, DiscordError? Error) ResolveScope(RouteScope scope, FakeRestRequest request)
    {
        var id = request.GetRouteId(scope.Parameter);
        var required = scope.Permissions;
        switch (scope.Kind)
        {
            case RouteScopeKind.Channel:
                var channel = request.State.ResolveChannelScope(StateCaller.Bot, id, required, scope.ThreadPermissions);
                return channel.TryGetValue(out var channelScope)
                    ? (new ResolvedRouteScope(channelScope.ChannelId, channelScope.Schema, channelScope.IsForumLike), null)
                    : (default, DiscordError.FromStateFailure(channel.Failure));

            case RouteScopeKind.Guild:
                var guild = request.State.ResolveGuildScope(StateCaller.Bot, id, scope.Profile, required);
                return guild.TryGetValue(out var guildId)
                    ? (new ResolvedRouteScope(guildId, null), null)
                    : (default, DiscordError.FromStateFailure(guild.Failure));

            default:
                throw new System.Diagnostics.UnreachableException($"Undefined route scope kind {scope.Kind}.");
        }
    }

    private FakeRestResponse HandleUnimplemented(RestAttempt attempt, RouteEntry? entry)
    {
        attempt.Outcome = RestAttemptOutcome.Unimplemented;
        if (context.UnimplementedRoutes == UnimplementedRouteMode.Strict)
        {
            var what = entry is not null
                ? $"REST operation '{entry.Operation.Key}'"
                : $"a REST operation matching '{attempt.Method} {attempt.Path}'";
            throw new NotSupportedException($"The fake does not implement {what}.");
        }

        var response = FakeRestResponse.From(DiscordError.NotFound());
        return entry is null ? response : WithOrdinaryHeaders(response, entry);
    }

    // `X-Audit-Log-Reason` is URL-encoded by the client (NetCord escapes it) and decoded by Discord (reference.mdx); a malformed
    // escape is kept as sent (UnescapeDataString does not throw). A blank reason is none.
    private static string? ReadAuditLogReason(HttpRequestMessage request) =>
        request.Headers.TryGetValues("X-Audit-Log-Reason", out var values) && values.FirstOrDefault() is { } raw
            ? FakeDiscordState.NormalizeAuditLogReason(Uri.UnescapeDataString(raw))
            : null;

    // The requester's locale (application-commands.mdx): `X-Discord-Locale`, then `Accept-Language` (NetCord's `RestRequestProperties.Localization`,
    // URL-escaped). Of an `Accept-Language` list the tag with the highest quality wins, the first one on a tie; `*` and unusable values are none.
    private static string? ReadLocale(HttpRequestMessage request)
    {
        if (
            request.Headers.TryGetValues("X-Discord-Locale", out var explicitValues)
            && explicitValues.FirstOrDefault() is { } explicitLocale
            && !string.IsNullOrWhiteSpace(explicitLocale)
        )
        {
            // Sent as is by Discord's own clients (not NetCord, which writes `Accept-Language` only): no unescaping.
            return explicitLocale.Trim();
        }

        if (!request.Headers.TryGetValues("Accept-Language", out var languages))
        {
            return null;
        }

        string? best = null;
        var bestQuality = -1.0;
        // NetCord URL-escapes the whole value (`Uri.EscapeDataString`, even the commas of a list), so it is unescaped before it is split.
        // A tag with `q <= 0` or `q > 1` is ignored.
        foreach (var entry in languages.SelectMany(value => Uri.UnescapeDataString(value).Split(',')))
        {
            var parts = entry.Split(';', 2);
            var tag = parts[0].Trim();
            if (tag.Length == 0 || tag == "*")
            {
                continue;
            }

            var quality = 1.0;
            if (parts.Length == 2)
            {
                var parameter = parts[1].Trim();
                if (
                    !parameter.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    || !double.TryParse(
                        parameter.AsSpan(2),
                        System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture,
                        out quality
                    )
                )
                {
                    continue;
                }
            }

            // A quality is within 0..1 (RFC 9110): `q=0` means "not acceptable", a value above 1 is malformed; both are ignored.
            if (quality is <= 0 or > 1 || double.IsNaN(quality))
            {
                continue;
            }

            if (quality > bestQuality)
            {
                best = tag;
                bestQuality = quality;
            }
        }

        return best;
    }

    private static async Task<RestRequestBody?> ReadBodyAsync(
        HttpRequestMessage request,
        RestAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        attempt.RequestBodyRead = true;
        if (request.Content is not { } content)
        {
            attempt.RequestBody = [];
            return null;
        }

        var bytes = await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var contentType = content.Headers.ContentType?.MediaType;
        attempt.RequestBody = bytes;
        attempt.RequestContentType = contentType;
        return new RestRequestBody(bytes, contentType);
    }

    private async Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration <= TimeSpan.Zero)
        {
            return;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // The timer is armed (finite due time) when CreateTimer returns: this is the arming barrier of ADR 0005.
        using var timer = context.TimeProvider.CreateTimer(
            static state => ((TaskCompletionSource)state!).TrySetResult(),
            completion,
            duration,
            Timeout.InfiniteTimeSpan
        );
        await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private FakeRestResponse CreateRateLimited(RouteEntry entry, int retryAfterSeconds)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(
            new RateLimitedResponse
            {
                Message = "You are being rate limited.",
                RetryAfter = retryAfterSeconds,
                Global = false,
            },
            FakeDiscordJsonContext.Default.RateLimitedResponse
        );
        var response = new FakeRestResponse(HttpStatusCode.TooManyRequests, body);
        RateLimitHeaders.AddRateLimited(response, entry, context.TimeProvider.GetUtcNow(), retryAfterSeconds);
        return response;
    }

    private FakeRestResponse WithOrdinaryHeaders(FakeRestResponse response, RouteEntry entry)
    {
        RateLimitHeaders.AddOrdinary(response, entry, context.TimeProvider.GetUtcNow());
        return response;
    }

    private static HttpResponseMessage Materialize(HttpRequestMessage request, FakeRestResponse response)
    {
        var content = new ByteArrayContent(response.Body ?? []);
        if (response.Body is not null)
        {
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        var message = new HttpResponseMessage(response.Status) { RequestMessage = request, Content = content };
        foreach (var header in response.Headers)
        {
            if (string.Equals(header.Key, "Allow", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var method in header.Value.Split(", "))
                {
                    content.Headers.Allow.Add(method);
                }
            }
            else
            {
                message.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return message;
    }
}
