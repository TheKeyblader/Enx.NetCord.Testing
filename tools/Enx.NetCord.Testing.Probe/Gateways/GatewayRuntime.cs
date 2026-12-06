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
                throw new ProbeGuardException($"The Gateway host '{uri.Host}' is neither {DefaultHost} nor the host of a resume_gateway_url received in this run: refused.");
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
internal sealed class IdentifyPacer
{
    private readonly object _lock = new();
    private DateTimeOffset _next = DateTimeOffset.MinValue;
    private DateTimeOffset? _lastSent;

    /// <summary>Reserves the next slot and returns the instant it opens (never before <paramref name="now"/>).</summary>
    public DateTimeOffset Reserve(DateTimeOffset now, TimeSpan spacing)
    {
        lock (_lock)
        {
            var at = _next > now ? _next : now;
            _next = at + spacing;
            return at;
        }
    }

    /// <summary>
    /// Gives a reserved slot back (the wait was cancelled): it is released only while it is still the last one reserved, so that a slot reserved
    /// after it keeps its place. Without it, each reconnection NetCord cancels would push the next wait back by one spacing.
    /// </summary>
    public void Release(DateTimeOffset slot, TimeSpan spacing)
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
    /// How much of the spacing is still missing since the last <c>IDENTIFY</c> that really left. The slot is fixed at the reservation, so an
    /// <c>IDENTIFY</c> that left late (a timer that fired late) leaves the next one too close: the caller waits this long more, then asks again.
    /// </summary>
    public TimeSpan Shortfall(DateTimeOffset now, TimeSpan spacing)
    {
        lock (_lock)
        {
            return _lastSent is { } last ? last + spacing - now : TimeSpan.Zero;
        }
    }

    /// <summary>An <c>IDENTIFY</c> is leaving now: the slot after it is one spacing later (never earlier than a slot already reserved).</summary>
    public void Sent(DateTimeOffset now, TimeSpan spacing)
    {
        lock (_lock)
        {
            _lastSent = now;
            var earliest = now + spacing;
            if (earliest > _next)
            {
                _next = earliest;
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
        IdentifyPacer? pacer = null)
    {
        Transports = transports;
        Journal = journal;
        Configuration = configuration;
        Credentials = credentials;
        Time = time;
        Settings = settings;
        Privacy = new GatewayFramePrivacy(configuration);
        _pacer = pacer ?? new IdentifyPacer();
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
                return false;
            }

            if (_identify + 1 > Settings.PlannedIdentify + Settings.Slack)
            {
                _refused++;
                _failure = $"{_identify + 1} IDENTIFY would have been sent, {Settings.Slack} more than the {Settings.PlannedIdentify} of the plan: the run stops (a client reconnecting in a loop?).";
                _failureSignal.TrySetResult();
                return false;
            }

            _identify++;
            _pacer.Sent(Time.GetUtcNow(), Settings.Spacing);
            return true;
        }
    }

    /// <summary>
    /// Waits for the slot of an <c>IDENTIFY</c> about to leave: 5.5 s after the last one of the launch, scenarios before this one included
    /// (journaled as <c>gateway.wait</c>). Every <c>IDENTIFY</c> goes through here before it is counted and sent: the connection of NetCord for
    /// the shards and the reconnections it makes by itself, the raw connection for its frames. A run that already failed does not wait (the
    /// <c>IDENTIFY</c> is refused right after), and a failure that comes during the wait ends it. A cancelled wait gives its slot back. On
    /// waking, the wait looks again at the instant the last <c>IDENTIFY</c> really left and waits what is still missing (entry
    /// <c>identify-spacing-late</c>): the gap is never under the spacing, whatever the delay of the timers.
    /// </summary>
    public async Task WaitIdentifySpacingAsync(string handle, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return;
        }

        var now = Time.GetUtcNow();
        var slot = _pacer.Reserve(now, Settings.Spacing);
        var wait = slot - now;
        var cause = "identify-spacing";
        try
        {
            while (true)
            {
                if (wait > TimeSpan.Zero)
                {
                    Journal.Write("gateway.wait", CurrentStep, new JsonObject
                    {
                        ["handle"] = handle,
                        ["cause"] = cause,
                        ["wait_ms"] = (long)wait.TotalMilliseconds,
                    });
                    if (!await DelayUnlessFailedAsync(wait, cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }

                wait = _pacer.Shortfall(Time.GetUtcNow(), Settings.Spacing);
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

    /// <summary>Waits <paramref name="wait"/> on the clock of the run; returns <see langword="false"/> when a failure of the run ended the wait.</summary>
    private async Task<bool> DelayUnlessFailedAsync(TimeSpan wait, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(wait, Time, stop.Token);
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
