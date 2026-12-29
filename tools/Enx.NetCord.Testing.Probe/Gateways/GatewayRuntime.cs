using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>What a launch decided about the Gateway of one scenario run.</summary>
/// <param name="PlannedIdentify">How many <c>IDENTIFY</c> frames the plan sends.</param>
/// <param name="MaxConcurrency"><c>session_start_limit.max_concurrency</c> of <c>GET /gateway/bot</c> (1 when unknown).</param>
/// <param name="IdentifySpacing">The wait between two <c>IDENTIFY</c> (5.5 s: Discord allows one per 5 s per bucket).</param>
/// <param name="Slack">How many <c>IDENTIFY</c> more than the plan stop the run (reconnections of NetCord in a loop).</param>
internal sealed record GatewaySettings(int PlannedIdentify, int MaxConcurrency = 1, TimeSpan? IdentifySpacing = null, int Slack = 10)
{
    /// <summary>Discord lets one <c>IDENTIFY</c> through per bucket every 5 s; the tool adds half a second.</summary>
    public static readonly TimeSpan DefaultSpacing = TimeSpan.FromSeconds(5.5);

    /// <summary>The wait between two <c>IDENTIFY</c>.</summary>
    public TimeSpan Spacing => IdentifySpacing ?? DefaultSpacing;
}

/// <summary>
/// The hosts a Gateway connection may reach (ADR 0015 section 3): <c>gateway.discord.gg</c>, or the host of a
/// <c>resume_gateway_url</c> received in a <c>READY</c> of this run. The path and the query are free (UR-039 step 13 opens <c>?v=9</c>).
/// </summary>
internal sealed class GatewayHostPolicy
{
    /// <summary>The default Gateway host.</summary>
    public const string DefaultHost = "gateway.discord.gg";

    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase) { DefaultHost };

    /// <summary>Throws <see cref="ProbeGuardException"/> when the URI is not one a connection may open.</summary>
    public void Check(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != "wss" || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ProbeGuardException("A Gateway connection only opens wss://<host>/ on the default port: another URI was refused.");
        }

        lock (_hosts)
        {
            if (!_hosts.Contains(uri.Host))
            {
                throw new ProbeGuardException(
                    $"The Gateway host '{uri.Host}' is neither {DefaultHost} nor the host of a resume_gateway_url received in this run: refused."
                );
            }
        }
    }

    /// <summary>Allows the host of the <c>resume_gateway_url</c> of a <c>READY</c> (a <c>wss</c> URL only).</summary>
    public void AllowResumeUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "wss" && string.IsNullOrEmpty(uri.UserInfo))
        {
            lock (_hosts)
            {
                _hosts.Add(uri.Host);
            }
        }
    }
}

/// <summary>
/// When the next <c>IDENTIFY</c> of a launch may leave. One pacer is created by <c>run</c> and given to the runtime of every scenario it
/// runs, because a runtime is created per scenario: without it the first <c>IDENTIFY</c> of a scenario would ignore the last one of the
/// scenario before (MP-03C). Each caller reserves its own slot, so two shards that send at once are still spaced.
/// </summary>
internal sealed class IdentifyPacer(TimeProvider time)
{
    private readonly object _lock = new();
    private readonly long _origin = time.GetTimestamp();
    private TimeSpan _next = TimeSpan.MinValue;
    private TimeSpan? _lastSent;
    private (TimeSpan? LastSent, TimeSpan Next)? _undo;

    // Every instant is a monotonic offset from the creation of the pacer (TimeProvider.GetTimestamp), never the wall clock: a clock that
    // is set back or forward must not shorten or stretch the spacing. The journal keeps its own wall-clock stamps.
    private TimeSpan Now() => time.GetElapsedTime(_origin);

    /// <summary>Reserves the next slot: the instant it opens (never before now) and how long to wait for it.</summary>
    public (TimeSpan Slot, TimeSpan Wait) Reserve(TimeSpan spacing)
    {
        lock (_lock)
        {
            var now = Now();
            var at = _next > now ? _next : now;
            _next = at + spacing;
            return (at, at - now);
        }
    }

    /// <summary>
    /// Gives a reserved slot back (the wait was cancelled): it is released only while it is still the last one reserved, so that a slot reserved
    /// after it keeps its place. Without it, each reconnection NetCord cancels would push the next wait back by one spacing.
    /// </summary>
    public void Release(TimeSpan slot, TimeSpan spacing)
    {
        lock (_lock)
        {
            if (_next == slot + spacing)
            {
                _next = slot;
            }
        }
    }

    /// <summary>
    /// Checks the gap to the last <c>IDENTIFY</c> and records this one, in one step under the lock. Returns zero when the <c>IDENTIFY</c> is
    /// claimed (it may leave now), or how long is still missing (nothing is recorded: the caller waits, then claims again). The slot is fixed
    /// at the reservation, so an <c>IDENTIFY</c> that woke late leaves the next one too close: this is where that is caught.
    /// </summary>
    public TimeSpan TryClaim(TimeSpan spacing)
    {
        lock (_lock)
        {
            var now = Now();
            if (_lastSent is { } last && last + spacing > now)
            {
                return last + spacing - now;
            }

            _undo = (_lastSent, _next);
            _lastSent = now;
            var earliest = now + spacing;
            if (earliest > _next)
            {
                _next = earliest;
            }

            return TimeSpan.Zero;
        }
    }

    // Invariant of _undo (MP-03D): there is ONE undo slot, shared by every claim of the launch, and that is enough because Unclaim is only
    // reachable once the run has failed (GatewayRuntime.CountIdentify calls it in its two refusals, both with the failure set), after which
    // no IDENTIFY is claimed or sent any more. Every other claim ends in Confirm, which empties the slot. A second claim can overwrite the
    // slot of a first one that was claimed and not yet counted only if the clock moved a whole spacing in between (TryClaim refuses a gap
    // under the spacing), and CountIdentify follows the claim without an await; and if it ever happened, the first one's Confirm or
    // Unclaim would act on the second one's slot, which can only give back too much once the run is already stopping. Do not call
    // Unclaim from anywhere else, and do not add a claim that is not followed by CountIdentify.

    /// <summary>The claimed <c>IDENTIFY</c> is counted and leaves: the claim stands.</summary>
    public void Confirm()
    {
        lock (_lock)
        {
            _undo = null;
        }
    }

    /// <summary>The claimed <c>IDENTIFY</c> was refused (the budget, a failed run) and does not leave: the claim is given back.</summary>
    public void Unclaim()
    {
        lock (_lock)
        {
            if (_undo is { } undo)
            {
                _lastSent = undo.LastSent;
                _next = undo.Next;
                _undo = null;
            }
        }
    }
}

/// <summary>
/// What every Gateway connection of a run shares: the journal, the guards, the budget and the spacing of the
/// <c>IDENTIFY</c>. An <c>IDENTIFY</c> counts wherever it is sent (the capturing connection, the raw connection).
/// </summary>
internal sealed class GatewayRuntime
{
    private readonly object _lock = new();
    private readonly IdentifyPacer _pacer;
    private readonly TaskCompletionSource _failureSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _connections;
    private int _identify;
    private int _refused;
    private string? _failure;
    private readonly List<Action> _wakers = new();

    /// <summary>Creates the runtime of one scenario run.</summary>
    /// <param name="pacer">The spacing shared by the scenarios of a launch; a runtime that runs alone gets its own.</param>
    public GatewayRuntime(
        IProbeGatewayTransports transports,
        IJournal journal,
        ProbeConfiguration configuration,
        ProbeCredentials credentials,
        TimeProvider time,
        GatewaySettings settings,
        IdentifyPacer? pacer = null
    )
    {
        Transports = transports;
        Journal = journal;
        Configuration = configuration;
        Credentials = credentials;
        Time = time;
        Settings = settings;
        Privacy = new GatewayFramePrivacy(configuration);
        Secrets = credentials.Redactor;
        _pacer = pacer ?? new IdentifyPacer(time);
    }

    /// <summary>Where the wait between two <c>IDENTIFY</c> is announced (handle and duration): the console of the run.</summary>
    public Action<string> Notify { get; set; } = static _ => { };

    /// <summary>The masking registry of the journal of the run: what a frame carries of a secret goes there first.</summary>
    public Redactor Secrets { get; set; }

    /// <summary>
    /// Registers the token of a dispatch (<c>d.token</c>: an interaction token, or a voice one) for masking. Both routes call it when
    /// a frame is received, <b>before</b> it is journaled, compared or captured (ADR 0015 section 5).
    /// </summary>
    public void RegisterSecrets(GatewayFrame frame)
    {
        if (
            frame is { Op: 0, Data: JsonObject data }
            && data["token"] is JsonValue value
            && value.TryGetValue<string>(out var token)
            && token.Length >= 8
        )
        {
            Secrets.Register(token, frame.Type == "INTERACTION_CREATE" ? "interaction-token" : "gateway-token");
        }

        // The code of an invite can come in before the response that creates it.
        if (
            frame is { Op: 0, Type: "INVITE_CREATE" or "INVITE_DELETE", Data: JsonObject invite }
            && invite["code"] is JsonValue code
            && code.TryGetValue<string>(out var text)
            && text.Length >= Redactor.MinimumSecretLength
        )
        {
            Secrets.Register(text, "invite");
        }
    }

    /// <summary>The factories of the transports; the real ones exist in <c>LiveSession</c> only.</summary>
    public IProbeGatewayTransports Transports { get; }

    /// <summary>The journal.</summary>
    public IJournal Journal { get; }

    /// <summary>The IDs.</summary>
    public ProbeConfiguration Configuration { get; }

    /// <summary>The tokens: a raw <c>IDENTIFY</c> reads the bot token here, and the scenario never sees it.</summary>
    public ProbeCredentials Credentials { get; }

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; }

    /// <summary>What the launch decided.</summary>
    public GatewaySettings Settings { get; }

    /// <summary>The payloads the journal may carry.</summary>
    public GatewayFramePrivacy Privacy { get; }

    /// <summary>The hosts a connection may reach.</summary>
    public GatewayHostPolicy Hosts { get; } = new();

    /// <summary>The step the entries are written under; <see langword="null"/> outside a step.</summary>
    public string? CurrentStep { get; set; }

    /// <summary>The <c>IDENTIFY</c> frames sent so far.</summary>
    public int IdentifyCount
    {
        get
        {
            lock (_lock)
            {
                return _identify;
            }
        }
    }

    /// <summary>Why the run must stop (the budget, a guild outside the whitelist), or <see langword="null"/>.</summary>
    public string? Failure
    {
        get
        {
            lock (_lock)
            {
                return _failure;
            }
        }
    }

    /// <summary>Numbers a connection of the run, from 1.</summary>
    public int NextConnection() => Interlocked.Increment(ref _connections);

    /// <summary>
    /// Registers what wakes a wait when the run is told to stop (a capture notifies its waiters). Without it, a wait that sleeps on the
    /// changes of its capture would only see the failure at its timeout.
    /// </summary>
    public void OnFail(Action wake)
    {
        lock (_lock)
        {
            _wakers.Add(wake);
        }
    }

    /// <summary>Stops the run at the next check; the first reason is kept. Wakes the waits, which then see it.</summary>
    public void Fail(string reason)
    {
        Action[] wakers;
        lock (_lock)
        {
            _failure ??= reason;
            _failureSignal.TrySetResult();
            wakers = [.. _wakers];
        }

        foreach (var wake in wakers)
        {
            wake();
        }
    }

    /// <summary>Throws <see cref="ProbeAbortException"/> when a guard asked the run to stop.</summary>
    public void ThrowIfFailed()
    {
        if (Failure is { } reason)
        {
            throw new ProbeAbortException(reason);
        }
    }

    /// <summary>The <c>IDENTIFY</c> the budget stopped before they left (they are not in <see cref="IdentifyCount"/>).</summary>
    public int IdentifyRefused
    {
        get
        {
            lock (_lock)
            {
                return _refused;
            }
        }
    }

    /// <summary>
    /// Counts an <c>IDENTIFY</c> about to be sent; ten more than the plan stop the run. Returns <see langword="false"/> when the budget
    /// refuses it: it is then counted as refused, not as sent, and the caller must not send it.
    /// </summary>
    public bool CountIdentify()
    {
        lock (_lock)
        {
            // A run that already failed (the budget, a guild outside the whitelist) sends nothing more: that IDENTIFY is refused too.
            if (_failure is not null)
            {
                _refused++;
                _pacer.Unclaim();
                return false;
            }

            if (_identify + 1 > Settings.PlannedIdentify + Settings.Slack)
            {
                _refused++;
                _failure =
                    $"{_identify + 1} IDENTIFY would have been sent, {Settings.Slack} more than the {Settings.PlannedIdentify} of the plan: the run stops (a client reconnecting in a loop?).";
                _failureSignal.TrySetResult();
                _pacer.Unclaim();
                return false;
            }

            // The send was recorded by the claim that ended WaitIdentifySpacingAsync.
            _identify++;
            _pacer.Confirm();
            return true;
        }
    }

    /// <summary>
    /// Waits for the slot of an <c>IDENTIFY</c> about to leave: 5.5 s after the last one of the launch, scenarios before this one included
    /// (journaled as <c>gateway.wait</c>). Every <c>IDENTIFY</c> goes through here before it is counted and sent: the connection of NetCord for
    /// the shards and the reconnections it makes by itself, the raw connection for its frames. A run that already failed does not wait (the
    /// <c>IDENTIFY</c> is refused right after), and a failure that comes during the wait ends it. A cancelled wait gives its slot back. On
    /// waking, the wait claims its send (<see cref="IdentifyPacer.TryClaim"/>: check of the gap to the last <c>IDENTIFY</c> and record of this one,
    /// in one step) and waits what is still missing if it is too close (entry <c>identify-spacing-late</c>, journaled from 1 ms): the gap is never
    /// under the spacing, whatever the delay of the timers. The spacing is measured on the monotonic clock of the run, not the wall clock.
    /// </summary>
    public async Task WaitIdentifySpacingAsync(string handle, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return;
        }

        var (slot, wait) = _pacer.Reserve(Settings.Spacing);
        var cause = "identify-spacing";
        try
        {
            while (true)
            {
                if (wait > TimeSpan.Zero)
                {
                    // A complement under a millisecond is waited but not journaled: it says nothing to the analysis.
                    if (cause == "identify-spacing" || wait >= TimeSpan.FromMilliseconds(1))
                    {
                        Journal.Write(
                            "gateway.wait",
                            CurrentStep,
                            new JsonObject
                            {
                                ["handle"] = handle,
                                ["cause"] = cause,
                                ["wait_ms"] = (long)wait.TotalMilliseconds,
                            }
                        );
                    }

                    // The complement of a late timer is too short to be worth a line.
                    if (cause == "identify-spacing")
                    {
                        Announce($"[wait] {WaitText.Of(wait)} before the IDENTIFY of {handle} (spacing between two IDENTIFY)");
                    }

                    if (!await DelayUnlessFailedAsync(wait, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                // Checks the gap to the IDENTIFY that really left and records this one, atomically: the claim is the send.
                wait = _pacer.TryClaim(Settings.Spacing);
                if (wait <= TimeSpan.Zero)
                {
                    return;
                }

                cause = "identify-spacing-late";
            }
        }
        catch (OperationCanceledException)
        {
            _pacer.Release(slot, Settings.Spacing);
            throw;
        }
    }

    private void Announce(string line)
    {
        try
        {
            Notify(line);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A console that cannot take the line must not fail the IDENTIFY: the journal holds the wait.
        }
    }

    /// <summary>Waits <paramref name="wait"/> on the clock of the run; returns <see langword="false"/> when a failure of the run ended the wait.</summary>
    private async Task<bool> DelayUnlessFailedAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Rounded up to a whole millisecond: a delay truncates to milliseconds, so a shorter wait would end at once and the caller, which
        // claims again after it, would spin until the clock moved (for ever on a virtual clock that only the caller's thread advances).
        var delay = Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(wait.TotalMilliseconds)), Time, stop.Token);
        try
        {
            if (await Task.WhenAny(delay, _failureSignal.Task).ConfigureAwait(false) != delay)
            {
                return false;
            }

            await delay.ConfigureAwait(false);
            return true;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The seconds of a duration, for a plan or a message.</summary>
    internal static string Seconds(TimeSpan duration) => duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
