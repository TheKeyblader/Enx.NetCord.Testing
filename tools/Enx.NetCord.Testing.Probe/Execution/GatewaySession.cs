using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Execution;

/// <summary>The constants of the raw route.</summary>
internal static class GatewayConstants
{
    /// <summary>
    /// A token that belongs to no account, for the step that sends a wrong one (UR-039 step 1). It has the form of a token (the base64
    /// of an ID, a stamp, a signature) so that Discord reads it as one and answers 4004; the ID it encodes is <c>1</c>, the snowflake that
    /// names nobody, never an account. It is registered for masking before any frame carries it.
    /// </summary>
    public static readonly string InvalidToken = string.Join('.', "MQ", "Gaaaaa", "probe-not-a-token-of-any-account-0000");
}

/// <summary>
/// Runs the Gateway steps of a scenario: the NetCord handles (<c>Connect</c>, <c>Disconnect</c>, windows of dispatches) and the
/// raw connections (<c>Raw</c> exchanges). Everything it opens is closed by <see cref="ShutdownAsync"/>.
/// </summary>
internal sealed class GatewaySession
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan GuildTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(10);

    private readonly GatewayRuntime _runtime;
    private readonly IJournal _journal;
    private readonly Dictionary<GatewayHandle, ConnectedHandle> _handles = new();
    private readonly Dictionary<RawGatewayHandle, RawGatewayConnection> _raws = new();
    private bool _compressionReported;

    /// <summary>Creates the Gateway part of a run.</summary>
    public GatewaySession(GatewayRuntime runtime, IJournal journal, Redactor redactor)
    {
        _runtime = runtime;
        _journal = journal;
        runtime.Secrets = redactor;
        redactor.Register(GatewayConstants.InvalidToken, "invalid-token");
    }

    /// <summary>The runtime shared by every connection of the run.</summary>
    public GatewayRuntime Runtime => _runtime;

    /// <summary>The position of the capture of a handle before a step's trigger runs, or <see langword="null"/> when it is not connected.</summary>
    public CaptureMark? MarkOf(GatewayHandle handle) =>
        _handles.TryGetValue(handle, out var connected) && connected.Connected ? connected.Capture.Mark() : null;

    /// <summary>The capture of a connected handle, or <see langword="null"/>.</summary>
    public HandleCapture? CaptureOf(GatewayHandle handle) =>
        _handles.TryGetValue(handle, out var connected) && connected.Connected ? connected.Capture : null;

    /// <summary>Starts the client of a handle and waits for <c>READY</c> (and the <c>GUILD_CREATE</c> of its guilds).</summary>
    public async Task<(Verdict Verdict, string? Reason)> ConnectAsync(ProbeStep step, CancellationToken cancellationToken)
    {
        var handle = step.Handle!;
        if (_handles.ContainsKey(handle))
        {
            return (Verdict.Inconclusive, $"the gateway '{handle.Label}' is already connected: a handle connects once");
        }

        // The 5.5 s between two IDENTIFY are awaited by the connection of each shard, right before its IDENTIFY leaves (the decorator).
        var maxConcurrency = Math.Max(1, _runtime.Settings.MaxConcurrency);
        string? failure = null;
        foreach (var mode in new[] { GatewayCompressionMode.Uncompressed, GatewayCompressionMode.ZLibStream })
        {
            var capture = new HandleCapture(handle.Label, _runtime);
            var client = _runtime.Transports.CreateClient(
                new GatewayClientSpec(handle.Label, handle.Intents, handle.Shards, maxConcurrency, mode),
                capture
            );
            var connected = new ConnectedHandle(capture, client);
            _handles[handle] = connected;
            failure = await StartAndWaitAsync(handle, connected, cancellationToken).ConfigureAwait(false);
            if (failure is null)
            {
                connected.Connected = true;
                return ReportCompression(step, capture, mode);
            }

            // Nothing at all came in: the real Gateway may refuse compress=uncompressed (UR-060). Once, try NetCord's zlib stream.
            if (mode == GatewayCompressionMode.Uncompressed && !capture.HasInbound && capture.Closes > 0)
            {
                _journal.Write(
                    "observation",
                    step.Number,
                    new JsonObject
                    {
                        ["name"] = "compress=uncompressed",
                        ["value"] =
                            "no frame arrived with compress=uncompressed ("
                            + failure
                            + "): trying again once with the zlib stream, which the decorator of the compression journals (UR-060)",
                    }
                );
                await DisposeQuietlyAsync(connected).ConfigureAwait(false);
                _handles.Remove(handle);
                continue;
            }

            break;
        }

        return (Verdict.Inconclusive, failure);
    }

    /// <summary>
    /// UR-060, checked by the first connection of the run: the real Gateway accepted <c>compress=uncompressed</c>, so that <c>HELLO</c>
    /// then <c>READY</c> arrived as JSON text with no closing. The later connections add nothing to it.
    /// </summary>
    private (Verdict Verdict, string? Reason) ReportCompression(ProbeStep step, HandleCapture capture, GatewayCompressionMode mode)
    {
        if (_compressionReported)
        {
            return (Verdict.Observed, null);
        }

        _compressionReported = true;
        var frames = capture.FramesSince(new CaptureMark(0, 0)).ToList();
        var hello = frames.FindIndex(f => f.Frame.Op == 10);
        var ready = frames.FindIndex(f => f.Frame is { Op: 0, Type: "READY" });
        var closes = capture.AllCloses().Count(c => c.By == "server");
        var accepted = mode == GatewayCompressionMode.Uncompressed && hello >= 0 && ready > hello && closes == 0;
        var observed =
            mode == GatewayCompressionMode.ZLibStream ? "compress=uncompressed was refused: the zlib stream of NetCord was used instead"
            : accepted ? "HELLO then READY arrived as JSON text, no closing"
            : $"HELLO at {(hello >= 0 ? hello.ToString(CultureInfo.InvariantCulture) : "never")}, READY at {(ready >= 0 ? ready.ToString(CultureInfo.InvariantCulture) : "never")}, {closes} closing(s) by the server";
        var verdict = accepted ? Verdict.Match : Verdict.Mismatch;
        var reason = accepted ? null : "the real Gateway did not behave as compress=uncompressed (UR-060) assumes";
        _journal.Write(
            "expectation",
            step.Number,
            new JsonObject
            {
                ["subject"] = "gateway.compression",
                ["handle"] = capture.Label,
                ["expected_text"] = "compress=uncompressed accepted (UR-060): HELLO then READY in JSON text, no closing",
                ["observed_text"] = observed,
                ["verdict"] = verdict.ToJournal(),
                ["reason"] = reason,
                ["evidence"] = new JsonArray([
                    .. new[] { hello, ready }.Where(i => i >= 0).Select(i => (JsonNode?)JsonValue.Create(frames[i].JournalSeq)),
                ]),
            }
        );
        return (verdict, reason);
    }

    /// <summary>Closes the client of a handle and waits for its connections to end.</summary>
    public async Task<(Verdict Verdict, string? Reason)> DisconnectAsync(ProbeStep step, CancellationToken cancellationToken)
    {
        var handle = step.Handle!;
        if (!_handles.TryGetValue(handle, out var connected))
        {
            return (
                Verdict.Inconclusive,
                $"the gateway '{handle.Label}' was never started: the step that connects it failed or was not selected"
            );
        }

        await CloseHandleAsync(connected, cancellationToken).ConfigureAwait(false);
        return (Verdict.Observed, null);
    }

    /// <summary>Evaluates the window of dispatches a step expects, on the frames that came in since <paramref name="mark"/>.</summary>
    public async Task<(Verdict Verdict, string? Reason)> EvaluateDispatchesAsync(
        ProbeStep step,
        CaptureMark? mark,
        RunState state,
        CancellationToken cancellationToken
    )
    {
        var spec = step.Dispatches!;
        var expectedText = DispatchEvaluator.Text(spec.Expectation);
        if (spec.Since is { } origin && mark is null)
        {
            return Inconclusive($"the window opens at step {origin}, which did not run: nothing is judged");
        }

        if (!_handles.TryGetValue(spec.Handle, out var connected) || !connected.Connected || mark is null)
        {
            return Inconclusive(
                $"the gateway '{spec.Handle.Label}' is not connected: the step that connects it failed or was not selected"
            );
        }

        HashSet<string> scope;
        try
        {
            scope = DispatchEvaluator.ScopeIds(spec.Expectation, state.Resolve);
        }
        catch (UnresolvedException exception)
        {
            return Inconclusive(exception.Message);
        }

        var started = _runtime.Time.GetTimestamp();
        var frames = await CollectWindowAsync(connected.Capture, mark.Value, spec.Expectation, scope, cancellationToken)
            .ConfigureAwait(false);
        var elapsed = _runtime.Time.GetElapsedTime(started);
        var closes = connected.Capture.ClosesSince(mark.Value);

        var result = DispatchEvaluator.Evaluate(spec.Expectation, frames, scope, reference => state.TryResolve(reference), Shown);
        var verdict = result.Verdict;
        var reason = result.Reason;
        if (verdict == Verdict.Mismatch && closes.Count > 0 && result.Alternative is null)
        {
            // The connection ended during the window: what is missing may have been lost with it.
            verdict = Verdict.Inconclusive;
            reason =
                $"a connection ended during the window ({string.Join(", ", closes.Select(c => "close " + (c.Code?.ToString(CultureInfo.InvariantCulture) ?? "without a code") + ", seq " + c.JournalSeq.ToString(CultureInfo.InvariantCulture)))}): {reason}";
        }

        // A window opened at an earlier step spans a gesture: a dispatch lost with a connection would read as never sent.
        // An alternative too: it often names exactly that silence.
        if (spec.Since is not null && closes.Count > 0 && (spec.Expectation.Forbidden.Count > 0 || verdict != Verdict.Match))
        {
            verdict = Verdict.Inconclusive;
            reason = "a connection ended since the window opened: a dispatch that must not be received may have been lost with it";
        }

        // An absence is proved only on frames that were read: one that cannot be read (no op, no t) may be the forbidden dispatch.
        var unreadable = frames.Where(f => f.Frame.Root is null).Select(f => f.JournalSeq).ToList();
        IEnumerable<long> evidence = result.Evidence;
        if (verdict == Verdict.Match && spec.Expectation.Forbidden.Count > 0 && unreadable.Count > 0)
        {
            verdict = Verdict.Inconclusive;
            reason =
                $"an unreadable frame came in during the window (seq {string.Join(", ", unreadable)}): it may be a dispatch that must not be received";
            evidence = evidence.Concat(unreadable);
        }

        _journal.Write(
            "expectation",
            step.Number,
            new JsonObject
            {
                ["subject"] = "gateway",
                ["handle"] = spec.Handle.Label,
                ["expected"] = result.Expected,
                ["observed"] = result.Observed,
                ["expected_text"] = result.ExpectedText,
                ["observed_text"] = result.ObservedText,
                ["verdict"] = verdict.ToJournal(),
                ["alternative"] = result.Alternative,
                ["reason"] = reason,
                ["window_ms"] = DispatchEvaluator.Window(elapsed),
                ["evidence"] = new JsonArray([.. evidence.Distinct().Order().Select(seq => (JsonNode?)JsonValue.Create(seq))]),
            }
        );
        var verdicts = new List<Verdict> { verdict };
        foreach (var (name, value) in result.Observations)
        {
            _journal.Write(
                "observation",
                step.Number,
                new JsonObject
                {
                    ["name"] = name,
                    ["path"] = name,
                    ["value"] = value,
                }
            );
            verdicts.Add(Verdict.Observed);
        }

        return (VerdictExtensions.Worst(verdicts), reason);

        (Verdict, string?) Inconclusive(string why)
        {
            _journal.Write(
                "expectation",
                step.Number,
                new JsonObject
                {
                    ["subject"] = "gateway",
                    ["handle"] = spec.Handle.Label,
                    ["expected_text"] = expectedText,
                    ["observed_text"] = null,
                    ["verdict"] = "inconclusive",
                    ["reason"] = why,
                    ["evidence"] = new JsonArray(),
                }
            );
            return (Verdict.Inconclusive, why);
        }
    }

    /// <summary>Runs an exchange on a raw connection.</summary>
    public async Task<(Verdict Verdict, string? Reason)> RunExchangeAsync(
        ProbeStep step,
        RunState state,
        CancellationToken cancellationToken
    )
    {
        var exchange = step.Exchange!;
        var handle = exchange.Handle;
        _raws.TryGetValue(handle, out var connection);
        var verdicts = new List<Verdict>();
        string? reason = null;
        var broken = false;
        RawEvent.Frame? last = null;

        if (!exchange.Actions.OfType<RawAction.Open>().Any())
        {
            if (connection is null)
            {
                return Record(
                    Verdict.Inconclusive,
                    $"the raw connection '{handle.Label}' was never opened: the exchange that opens it failed or was not selected"
                );
            }

            if (connection.ServerClose is { } closed)
            {
                return Record(
                    Verdict.Inconclusive,
                    $"the server closed '{handle.Label}' between two exchanges (close {CloseCode(closed)}, seq {closed.JournalSeq.ToString(CultureInfo.InvariantCulture)}), so this exchange cannot run"
                );
            }
        }

        connection?.BeginExchange();
        try
        {
            foreach (var action in exchange.Actions)
            {
                switch (action)
                {
                    case RawAction.Open open:
                        if (connection is not null)
                        {
                            await connection.DisposeAsync().ConfigureAwait(false);
                        }

                        connection = new RawGatewayConnection(handle, _runtime, _runtime.Transports.CreateRawSocket());
                        _raws[handle] = connection;
                        connection.BeginExchange();
                        try
                        {
                            await connection
                                .OpenAsync(
                                    new Uri($"wss://{GatewayHostPolicy.DefaultHost}/{open.Query ?? "?v=10&encoding=json"}"),
                                    cancellationToken
                                )
                                .ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is not OperationCanceledException and not OutOfMemoryException)
                        {
                            broken = true;
                            Add(Verdict.Inconclusive, $"the connection '{handle.Label}' could not be opened: {exception.Message}", action);
                        }

                        break;
                    case RawAction.Send send:
                        if (broken || connection is null)
                        {
                            Add(Verdict.Inconclusive, "the connection is not usable: this frame was not sent", action);
                            break;
                        }

                        try
                        {
                            var (frame, binary) = send.Frame is BinaryFrame wrapped ? (wrapped.Inner, true) : (send.Frame, false);
                            await connection.SendAsync(RenderFrame(frame, state), binary, cancellationToken).ConfigureAwait(false);
                        }
                        catch (Exception exception) when (exception is UnresolvedException or ProbeGuardException)
                        {
                            // A guard refusal is a fault of the scenario: the frame does not leave, as a request would not.
                            broken = true;
                            Add(Verdict.Inconclusive, exception.Message, action);
                        }
                        catch (Exception exception)
                            when (exception
                                    is System.Net.WebSockets.WebSocketException
                                        or ObjectDisposedException
                                        or InvalidOperationException
                                        or IOException
                            )
                        {
                            broken = true;
                            Add(Verdict.Inconclusive, $"the frame could not be sent: {exception.Message}", action);
                        }

                        break;
                    case RawAction.Expect expect:
                        if (broken || connection is null)
                        {
                            Add(Verdict.Inconclusive, "the connection is not usable: nothing to compare", action, expect.Expectation);
                            break;
                        }

                        last = await ExpectAsync(expect.Expectation, connection, state, step, last, cancellationToken, verdicts, r =>
                                reason ??= r
                            )
                            .ConfigureAwait(false);
                        break;
                    case RawAction.Collect collect:
                        if (connection is null)
                        {
                            Add(Verdict.Inconclusive, "the connection is not usable: nothing to collect", action);
                            break;
                        }

                        await CollectAsync(collect, connection, step, verdicts, cancellationToken).ConfigureAwait(false);
                        break;
                    case RawAction.CaptureFromLast capture:
                        // A frame whose payload the journal drops is never captured from: the decision taken once, when the frame was received and
                        // journaled, is the one that travels with it (`Dropped`); the rule is never asked again, it learns as the run goes on.
                        if (
                            last is { Dropped: false }
                            && JsonPath.TryGet(last.Value.Root, capture.Path, out var node)
                            && node is JsonValue value
                            && value.TryGetValue<string>(out var text)
                            && text.Length > 0
                        )
                        {
                            state.Define(capture.Target, text);
                            _journal.Write(
                                "resource",
                                step.Number,
                                new JsonObject
                                {
                                    ["alias"] = capture.Target.Label,
                                    ["id"] = text,
                                    ["created"] = false,
                                }
                            );
                        }
                        else
                        {
                            var why =
                                $"capture '{capture.Path}' failed: the last frame has no such value, so the steps that use it are inconclusive";
                            _journal.Write("observation", step.Number, new JsonObject { ["name"] = "capture failed", ["value"] = why });
                            Add(Verdict.Inconclusive, why, action);
                        }

                        break;
                    case RawAction.CaptureSecretFromLast secret:
                        if (
                            last is { Dropped: false }
                            && JsonPath.TryGet(last.Value.Root, secret.Path, out var found)
                            && found is JsonValue secretValue
                            && secretValue.TryGetValue<string>(out var token)
                            && token.Length >= 8
                        )
                        {
                            _runtime.Secrets.Register(token, secret.Target.Kind);
                            state.Define(secret.Target, token);
                            if (last.Value.Type == "INTERACTION_CREATE")
                            {
                                state.Received(secret.Target, last.ReceivedAt);
                            }
                        }
                        else
                        {
                            var why =
                                $"capture '{secret.Path}' failed: the last frame has no such value, so the steps that use it are inconclusive";
                            _journal.Write("observation", step.Number, new JsonObject { ["name"] = "capture failed", ["value"] = why });
                            Add(Verdict.Inconclusive, why, action);
                        }

                        break;
                    case RawAction.Abort:
                        connection?.Abort();
                        break;
                    case RawAction.CloseClient close:
                        if (connection is { IsOpen: true })
                        {
                            await connection.CloseAsync(close.Code, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                }
            }
        }
        finally
        {
            connection?.EndExchange();
        }

        return (VerdictExtensions.Worst(verdicts), reason);

        void Add(Verdict verdict, string why, RawAction action, FrameExpectation? expectation = null)
        {
            verdicts.Add(verdict);
            reason ??= why;
            _journal.Write(
                "expectation",
                step.Number,
                new JsonObject
                {
                    ["subject"] = "gateway.raw",
                    ["handle"] = handle.Label,
                    ["expected_text"] = expectation is null ? Describe(action) : FrameEvaluator.Text(expectation),
                    ["observed_text"] = null,
                    ["verdict"] = verdict.ToJournal(),
                    ["reason"] = why,
                    ["evidence"] = new JsonArray(),
                }
            );
        }

        (Verdict, string?) Record(Verdict verdict, string why)
        {
            Add(verdict, why, exchange.Actions[0]);
            return (verdict, why);
        }
    }

    /// <summary>Closes everything the run opened: raw connections first, then the NetCord clients. Never throws.</summary>
    public async Task ShutdownAsync()
    {
        foreach (var connection in _raws.Values)
        {
            try
            {
                if (connection.IsOpen)
                {
                    await connection.CloseAsync(1000, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Dropped below.
            }

            await DisposeQuietlyAsync(connection).ConfigureAwait(false);
        }

        foreach (var connected in _handles.Values)
        {
            await CloseHandleAsync(connected, CancellationToken.None).ConfigureAwait(false);
        }

        _raws.Clear();
        _handles.Clear();
    }

    /// <summary>
    /// How long the <c>READY</c> of every shard is awaited: 30 s, plus one spacing per shard (each <c>IDENTIFY</c> waits for its slot, the first
    /// one too when the last <c>IDENTIFY</c> of the launch is recent).
    /// </summary>
    private TimeSpan ReadyBudget(GatewayHandle handle) => ReadyTimeout + handle.Shards * _runtime.Settings.Spacing;

    private async Task<string?> StartAndWaitAsync(GatewayHandle handle, ConnectedHandle connected, CancellationToken cancellationToken)
    {
        var capture = connected.Capture;
        string? startFailure = null;
        try
        {
            await connected.Client.StartAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException and not ProbeAbortException and not OutOfMemoryException)
        {
            startFailure = $"the client did not start ({exception.GetType().Name}: {exception.Message})";
        }

        // Every wait goes through WaitUntilAsync, which reads the capture's version before the condition (see there): never write
        // `while (!condition) await WaitForChangeAsync(capture.Version, …)`, a change between the two is lost (MP-TEST-02).
        string? early = null;
        var ready = await capture
            .WaitUntilAsync(
                () =>
                {
                    if (capture.ReadyShards.Count >= handle.Shards)
                    {
                        return true;
                    }

                    _runtime.ThrowIfFailed();
                    if (capture.AllCloses().LastOrDefault() is { } close && close.Code is not null)
                    {
                        early =
                            $"READY was not reached: the connection was closed with code {close.Code} ({close.Description ?? "no reason"}, seq {close.JournalSeq.ToString(CultureInfo.InvariantCulture)})";
                        return true;
                    }

                    early = startFailure;
                    return startFailure is not null;
                },
                ReadyBudget(handle),
                cancellationToken
            )
            .ConfigureAwait(false);
        if (early is not null)
        {
            return early;
        }

        if (!ready)
        {
            return $"READY was not reached within {GatewayRuntime.Seconds(ReadyBudget(handle))} s";
        }

        if (handle.Intents.HasFlag(GatewayIntents.Guilds))
        {
            var allGuilds = await capture
                .WaitUntilAsync(
                    () =>
                    {
                        if (capture.GuildCreates >= capture.ReadyGuilds)
                        {
                            return true;
                        }

                        _runtime.ThrowIfFailed();
                        return false;
                    },
                    GuildTimeout,
                    cancellationToken
                )
                .ConfigureAwait(false);
            if (!allGuilds)
            {
                _journal.Write(
                    "observation",
                    _runtime.CurrentStep,
                    new JsonObject
                    {
                        ["name"] = "guilds after READY",
                        ["value"] =
                            $"{capture.GuildCreates} of {capture.ReadyGuilds} GUILD_CREATE arrived within {GatewayRuntime.Seconds(GuildTimeout)} s",
                    }
                );
            }
        }

        return null;
    }

    private async Task CloseHandleAsync(ConnectedHandle connected, CancellationToken cancellationToken)
    {
        try
        {
            await connected.Client.CloseAsync(cancellationToken).ConfigureAwait(false);
            await connected
                .Capture.WaitUntilAsync(() => connected.Capture.Closes >= connected.Capture.Opens, EndTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not OperationCanceledException)
        {
            // The client is disposed below.
        }

        connected.Connected = false;
        await DisposeQuietlyAsync(connected).ConfigureAwait(false);
    }

    internal async Task<List<CapturedFrame>> CollectWindowAsync(
        HandleCapture capture,
        CaptureMark mark,
        DispatchExpectation expectation,
        HashSet<string> scope,
        CancellationToken cancellationToken
    )
    {
        var started = _runtime.Time.GetTimestamp();
        var lastActivity = started;
        var scopedSeen = 0;
        while (true)
        {
            _runtime.ThrowIfFailed();

            // The clock is read before the frames: a window never closes on a list older than the instant that closes it.
            var now = _runtime.Time.GetTimestamp();
            var version = capture.Version;
            var frames = capture.FramesSince(mark);
            var scoped = frames.Count(f => DispatchEvaluator.InScope(f, scope));
            if (scoped != scopedSeen)
            {
                scopedSeen = scoped;
                lastActivity = now;
            }

            var quiet = _runtime.Time.GetElapsedTime(lastActivity, now);
            var total = _runtime.Time.GetElapsedTime(started, now);
            if (quiet >= expectation.Quiet || total >= expectation.Max || capture.ClosesSince(mark).Count > 0)
            {
                return [.. frames];
            }

            var wait = TimeSpan.FromTicks(Math.Min((expectation.Quiet - quiet).Ticks, (expectation.Max - total).Ticks));
            await capture.WaitForChangeAsync(version, wait, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<RawEvent.Frame?> ExpectAsync(
        FrameExpectation expectation,
        RawGatewayConnection connection,
        RunState state,
        ProbeStep step,
        RawEvent.Frame? last,
        CancellationToken cancellationToken,
        List<Verdict> verdicts,
        Action<string?> setReason
    )
    {
        var wait = expectation.Kind == FrameKind.Quiet ? expectation.Duration : FrameTimeout;

        // A valid IDENTIFY asks for GUILDS, so a GUILD_CREATE per guild follows READY (and a replay precedes RESUMED): the dispatches
        // the expectation does not name are skipped, journaled and reported as skipped, not compared. READY and RESUMED are never
        // skipped: they say which session the connection has.
        var skipped = new List<string>();
        RawEvent? received;
        var started = _runtime.Time.GetTimestamp();
        while (true)
        {
            received = await connection.NextAsync(started, wait, cancellationToken).ConfigureAwait(false);
            if (received is RawEvent.Frame { Value: { Op: 0 } dispatch } raw && IsSkippable(expectation, raw))
            {
                skipped.Add(dispatch.Type ?? "?");
                continue;
            }

            break;
        }

        var skippedText =
            skipped.Count == 0
                ? string.Empty
                : " (skipped: "
                    + string.Join(", ", skipped.GroupBy(name => name).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ×{g.Count()}"))
                    + ")";

        if (expectation.Kind == FrameKind.Quiet)
        {
            // Something arrived: it is a mismatch whatever it is, and a named alternative of the silence may say what it is.
            var broken = received is null
                ? null
                : FrameEvaluator.Evaluate(expectation, received, reference => state.TryResolve(reference), Shown);
            var why =
                broken is null ? null
                : broken.Alternative is null ? $"{DescribeEvent(received!)} arrived within {GatewayRuntime.Seconds(wait)} s"
                : broken.Reason;
            var verdict = broken is null ? Verdict.Match : Verdict.Mismatch;
            WriteExpectation(
                step,
                expectation,
                (received is null ? "nothing" : DescribeEvent(received)) + skippedText,
                verdict,
                broken?.Alternative,
                why,
                broken?.Evidence ?? [],
                new JsonObject { ["expected"] = expectation.Describe() },
                broken?.Observed ?? new JsonObject(),
                skipped
            );
            verdicts.Add(verdict);
            if (why is not null)
            {
                setReason(why);
            }

            return received is RawEvent.Frame quietFrame ? quietFrame : last;
        }

        if (received is null)
        {
            var why = $"nothing arrived within {GatewayRuntime.Seconds(wait)} s{skippedText}";
            WriteExpectation(
                step,
                expectation,
                skippedText.Trim(),
                Verdict.Inconclusive,
                null,
                why,
                [],
                new JsonObject { ["expected"] = expectation.Describe() },
                new JsonObject(),
                skipped
            );
            verdicts.Add(Verdict.Inconclusive);
            setReason(why);
            return last;
        }

        var result = FrameEvaluator.Evaluate(expectation, received, reference => state.TryResolve(reference), Shown);
        WriteExpectation(
            step,
            expectation,
            result.ObservedText + skippedText,
            result.Verdict,
            result.Alternative,
            result.Reason,
            result.Evidence,
            result.Expected,
            result.Observed,
            skipped
        );
        verdicts.Add(result.Verdict);
        setReason(result.Reason);
        return received is RawEvent.Frame frame ? frame : last;
    }

    /// <summary>
    /// True for a dispatch that is not what the expectation waits for and that does not define the session (READY, RESUMED): the
    /// <c>GUILD_CREATE</c> that follow a READY, the events a RESUME replays. An expectation of any dispatch (no name) skips none, <b>except</b>
    /// a dispatch whose payload the journal does not carry (a guild outside the whitelist, data of a third party): that one is
    /// skipped whatever the expectation says, so that nothing of it is compared, quoted in a <c>reason</c> or captured (MP-03C, ADR 0015
    /// section 6). It is only listed in <c>skipped</c>, by its event name.
    /// </summary>
    private static bool IsSkippable(FrameExpectation expectation, RawEvent.Frame frame)
    {
        var dispatch = frame.Value;
        if (frame.Dropped)
        {
            return true;
        }

        if (dispatch.Type is null or "READY" or "RESUMED")
        {
            return false;
        }

        // A silence that names a dispatch (Frame.NoDispatch) reads that one.
        if (expectation.Kind == FrameKind.Quiet)
        {
            return expectation.Type != dispatch.Type;
        }

        return !(
            expectation.Kind == FrameKind.Op && expectation.Code == 0 && (expectation.Type is null || expectation.Type == dispatch.Type)
        );
    }

    private void WriteExpectation(
        ProbeStep step,
        FrameExpectation expectation,
        string? observedText,
        Verdict verdict,
        string? alternative,
        string? reason,
        IReadOnlyList<long> evidence,
        JsonObject expected,
        JsonObject observed,
        IReadOnlyList<string> skipped
    ) =>
        _journal.Write(
            "expectation",
            step.Number,
            new JsonObject
            {
                ["subject"] = "gateway.raw",
                ["handle"] = step.Exchange!.Handle.Label,
                ["expected"] = expected,
                ["observed"] = observed,
                ["expected_text"] = FrameEvaluator.Text(expectation),
                ["observed_text"] = observedText,
                ["verdict"] = verdict.ToJournal(),
                ["alternative"] = alternative,
                ["reason"] = reason,
                ["skipped"] = skipped.Count == 0 ? null : new JsonArray([.. skipped.Select(name => (JsonNode?)JsonValue.Create(name))]),
                ["evidence"] = new JsonArray([.. evidence.Where(seq => seq != 0).Select(seq => (JsonNode?)JsonValue.Create(seq))]),
            }
        );

    private async Task CollectAsync(
        RawAction.Collect collect,
        RawGatewayConnection connection,
        ProbeStep step,
        List<Verdict> verdicts,
        CancellationToken cancellationToken
    )
    {
        var started = _runtime.Time.GetTimestamp();
        var seen = new JsonArray();
        while (true)
        {
            var received = await connection.NextAsync(started, collect.Duration, cancellationToken).ConfigureAwait(false);
            if (received is null)
            {
                break;
            }

            seen.Add(DescribeEvent(received));
            if (received is RawEvent.Close)
            {
                break;
            }
        }

        _journal.Write(
            "observation",
            step.Number,
            new JsonObject
            {
                ["name"] = collect.Name,
                ["path"] = "frames",
                ["value"] = seen.Count == 0 ? "nothing" : seen,
            }
        );
        verdicts.Add(Verdict.Observed);
    }

    // What may be written of a payload: a value quoted out of its object is read from this, never from the frame itself.
    private JsonNode? Shown(JsonNode? payload) =>
        PathMasks.Masked(_journal.ThirdParties is { } thirdParties ? thirdParties.Filter(payload) : payload);

    private string RenderFrame(RawFrame frame, RunState state)
    {
        switch (frame)
        {
            case IdentifyFrame identify:
                var data = new JsonObject();

                // The token is read only when the frame sends it: a replaced or omitted one needs none.
                if (!identify.Omitted.Contains("token") && !identify.Overrides.Any(o => o.Key == "token"))
                {
                    data["token"] = Token(identify.Token);
                }

                data["properties"] = new JsonObject
                {
                    ["os"] = "linux",
                    ["browser"] = "probe",
                    ["device"] = "probe",
                };
                if (identify.Intents is { } intents)
                {
                    data["intents"] = intents;
                }

                if (identify.Shard is { } shard)
                {
                    data["shard"] = new JsonArray(shard.Index, shard.Total);
                }

                foreach (var (field, json) in identify.Overrides)
                {
                    data[field] = JsonNode.Parse(json);
                }

                foreach (var field in identify.Omitted)
                {
                    data.Remove(field);
                }

                return new JsonObject { ["op"] = 2, ["d"] = data }.ToJsonString();
            case ResumeFrame resume:
                var resumed = new JsonObject();

                // A left out token or seq is not read: the seq of a connection that never received one must not hold the frame back.
                if (!resume.Omitted.Contains("token"))
                {
                    resumed["token"] = Token(resume.Token);
                }

                resumed["session_id"] = state.Resolve(resume.Session);
                if (!resume.Omitted.Contains("seq"))
                {
                    resumed["seq"] = Seq(resume.Seq);
                }

                foreach (var (field, json) in resume.Overrides)
                {
                    resumed[field] = JsonNode.Parse(json);
                }

                foreach (var field in resume.Omitted)
                {
                    resumed.Remove(field);
                }

                return new JsonObject { ["op"] = 6, ["d"] = resumed }.ToJsonString();
            case HeartbeatFrame heartbeat:
                return new JsonObject { ["op"] = 1, ["d"] = heartbeat.Seq is { } seq ? Seq(seq) : null }.ToJsonString();
            case OpFrame op:
                return new JsonObject { ["op"] = op.Op, ["d"] = JsonNode.Parse(op.DataJson) }.ToJsonString();
            case TextFrame text:
                return text.Text;
            case TargetingFrame targeting:
                return RenderTargeting(targeting, state);
            default:
                throw new InvalidOperationException("Unknown frame kind " + frame.GetType().Name);
        }
    }

    // The only frame that names IDs: each value cited is an ID, and the d as a whole is judged before it leaves (FrameTargets).
    private string RenderTargeting(TargetingFrame frame, RunState state)
    {
        var data = frame.Data.Render(reference =>
        {
            var value = state.Resolve(reference);
            return FrameTargets.IsSnowflake(value)
                ? value
                : throw new ProbeGuardException($"A frame cites {reference.Label}, whose value is not an ID: it is not sent.");
        });

        var configuration = _runtime.Configuration;
        var refusal = FrameTargets.Refusal(
            frame.Op,
            data,
            guild => configuration.WhitelistedGuilds.Contains(guild),
            account => account == state.BotId || configuration.ConfiguredUsers.Contains(account)
        );
        if (refusal is not null)
        {
            throw new ProbeGuardException(refusal);
        }

        return new JsonObject { ["op"] = frame.Op, ["d"] = JsonNode.Parse(data) }.ToJsonString();
    }

    private string Token(TokenKind kind) =>
        kind == TokenKind.Bot ? _runtime.Credentials.BotTokenForGateway() : GatewayConstants.InvalidToken;

    private long Seq(SeqSpec spec) =>
        spec switch
        {
            SeqSpec.LiteralSeq literal => literal.Value,
            SeqSpec.LastSeq last when _raws.TryGetValue(last.Handle, out var connection) && connection.LastSequence is { } value => value
                + last.Plus,
            SeqSpec.LastSeq last => throw new UnresolvedException(
                $"the connection '{last.Handle.Label}' has not received a sequence number: the step that opens it failed or was not selected"
            ),
            _ => throw new InvalidOperationException("Unknown seq spec " + spec.GetType().Name),
        };

    private static string Describe(RawAction action) =>
        action switch
        {
            RawAction.Open open => "open " + (open.Query ?? "?v=10&encoding=json"),
            RawAction.Send send => "send " + send.Frame.Describe(),
            RawAction.Collect collect => "collect " + collect.Name,
            RawAction.CaptureFromLast capture => "capture " + capture.Path,
            RawAction.CaptureSecretFromLast secret => "capture " + secret.Path,
            RawAction.Abort => "abort",
            RawAction.CloseClient close => "close " + close.Code.ToString(CultureInfo.InvariantCulture),
            _ => action.GetType().Name,
        };

    private static string DescribeEvent(RawEvent received) =>
        received switch
        {
            RawEvent.Close close => "close " + CloseCode(close),
            RawEvent.Frame frame => frame.Value.Op is { } op
                ? $"op {op}{(frame.Value.Type is null ? string.Empty : " " + frame.Value.Type)}"
                : "a frame that is not a frame",
            _ => "?",
        };

    private static string CloseCode(RawEvent.Close close) => close.Code?.ToString(CultureInfo.InvariantCulture) ?? "without a code";

    private static async Task DisposeQuietlyAsync(IAsyncDisposable disposable)
    {
        try
        {
            await disposable.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Closing: a failure here changes nothing.
        }
    }

    private sealed class ConnectedHandle(HandleCapture capture, IGatewayClientHandle client) : IAsyncDisposable
    {
        public HandleCapture Capture { get; } = capture;

        public IGatewayClientHandle Client { get; } = client;

        public bool Connected { get; set; }

        public ValueTask DisposeAsync() => Client.DisposeAsync();
    }
}
