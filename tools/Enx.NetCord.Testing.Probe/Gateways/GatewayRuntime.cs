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
/// What every Gateway connection of a run shares: the journal, the guards, the budget and the spacing of the
/// <c>IDENTIFY</c>. An <c>IDENTIFY</c> counts wherever it is sent (the capturing connection, the raw connection).
/// </summary>
internal sealed class GatewayRuntime
{
    private readonly object _lock = new();
    private int _connections;
    private int _identify;
    private int _refused;
    private DateTimeOffset? _lastIdentify;
    private string? _failure;
    private readonly List<Action> _wakers = new();

    /// <summary>Creates the runtime of one scenario run.</summary>
    public GatewayRuntime(
        IProbeGatewayTransports transports,
        IJournal journal,
        ProbeConfiguration configuration,
        ProbeCredentials credentials,
        TimeProvider time,
        GatewaySettings settings)
    {
        Transports = transports;
        Journal = journal;
        Configuration = configuration;
        Credentials = credentials;
        Time = time;
        Settings = settings;
        Privacy = new GatewayFramePrivacy(configuration);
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
                return false;
            }

            _identify++;
            _lastIdentify = Time.GetUtcNow();
            return true;
        }
    }

    /// <summary>Waits until 5.5 s have passed since the last <c>IDENTIFY</c> (journaled as <c>gateway.wait</c>).</summary>
    public async Task WaitIdentifySpacingAsync(string handle, CancellationToken cancellationToken)
    {
        TimeSpan wait;
        lock (_lock)
        {
            wait = _lastIdentify is { } last ? Settings.Spacing - (Time.GetUtcNow() - last) : TimeSpan.Zero;
        }

        if (wait <= TimeSpan.Zero)
        {
            return;
        }

        Journal.Write("gateway.wait", CurrentStep, new JsonObject
        {
            ["handle"] = handle,
            ["cause"] = "identify-spacing",
            ["wait_ms"] = (long)wait.TotalMilliseconds,
        });
        await Task.Delay(wait, Time, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The seconds of a duration, for a plan or a message.</summary>
    internal static string Seconds(TimeSpan duration) => duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
