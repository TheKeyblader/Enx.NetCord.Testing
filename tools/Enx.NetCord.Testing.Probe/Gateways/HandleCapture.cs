using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>A frame received on a NetCord connection, kept for the windows of dispatches.</summary>
/// <param name="Connection">The connection of the run (from 1).</param>
/// <param name="Shard">The shard that received it.</param>
/// <param name="Frame">The frame.</param>
/// <param name="JournalSeq">The <c>seq</c> of its <c>gateway.frame</c> entry, the evidence of an expectation.</param>
/// <param name="Dropped">True when the journal does not carry its payload (a guild or an account of a third party): it is never matched.</param>
/// <param name="ReceivedAt">The timestamp of the clock of the run when it came in (the 3 s of an interaction count from it).</param>
internal sealed record CapturedFrame(int Connection, int Shard, GatewayFrame Frame, long JournalSeq, bool Dropped, long ReceivedAt = 0);

/// <summary>The end of a NetCord connection.</summary>
/// <param name="Connection">The connection of the run.</param>
/// <param name="Shard">The shard.</param>
/// <param name="Code">The close code, if there is one.</param>
/// <param name="Description">The close reason.</param>
/// <param name="By"><c>server</c>, <c>client</c> or <c>error</c>.</param>
/// <param name="JournalSeq">The <c>seq</c> of its <c>gateway.close</c> entry.</param>
internal sealed record CapturedClose(int Connection, int Shard, int? Code, string? Description, string By, long JournalSeq);

/// <summary>A position in a capture: what arrived before it is not part of a window.</summary>
/// <param name="Frames">How many frames there were.</param>
/// <param name="Closes">How many closings there were.</param>
internal readonly record struct CaptureMark(int Frames, int Closes);

/// <summary>
/// Everything one NetCord handle sent and received, in the order it happened: the capturing transport writes here and to the
/// journal, and the steps read it (<c>READY</c> reached, window of dispatches, connections lost).
/// </summary>
internal sealed class HandleCapture
{
    private readonly object _lock = new();
    private readonly List<CapturedFrame> _frames = new();
    private readonly List<CapturedClose> _closes = new();
    private readonly HashSet<int> _readyShards = new();
    private readonly Dictionary<int, int> _connectionOfShard = new();
    private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _version;
    private int _opens;
    private int _readyGuilds;
    private int _guildCreates;

    /// <summary>Creates the capture of a handle.</summary>
    /// <param name="label">The handle.</param>
    /// <param name="runtime">The runtime of the run; a failure of the run (a guard, the budget) wakes the waits on this capture.</param>
    public HandleCapture(string label, GatewayRuntime runtime)
    {
        Label = label;
        Runtime = runtime;
        runtime.OnFail(Notify);
    }

    /// <summary>The handle.</summary>
    public string Label { get; }

    /// <summary>The runtime of the run.</summary>
    public GatewayRuntime Runtime { get; }

    /// <summary>Counts every change (frame, opening, closing): a reader waits for it to move.</summary>
    public int Version
    {
        get
        {
            lock (_lock)
            {
                return _version;
            }
        }
    }

    /// <summary>The connections opened so far.</summary>
    public int Opens
    {
        get
        {
            lock (_lock)
            {
                return _opens;
            }
        }
    }

    /// <summary>The connections that ended so far.</summary>
    public int Closes
    {
        get
        {
            lock (_lock)
            {
                return _closes.Count;
            }
        }
    }

    /// <summary>The shards that received their <c>READY</c>.</summary>
    public IReadOnlyCollection<int> ReadyShards
    {
        get
        {
            lock (_lock)
            {
                return [.. _readyShards];
            }
        }
    }

    /// <summary>The guilds the <c>READY</c> frames announce (each is followed by a <c>GUILD_CREATE</c> when the intent <c>GUILDS</c> is on).</summary>
    public int ReadyGuilds
    {
        get
        {
            lock (_lock)
            {
                return _readyGuilds;
            }
        }
    }

    /// <summary>The <c>GUILD_CREATE</c> frames received.</summary>
    public int GuildCreates
    {
        get
        {
            lock (_lock)
            {
                return _guildCreates;
            }
        }
    }

    /// <summary>True when a frame came in on any connection.</summary>
    public bool HasInbound
    {
        get
        {
            lock (_lock)
            {
                return _frames.Count > 0;
            }
        }
    }

    /// <summary>The current position, to read what comes after it.</summary>
    public CaptureMark Mark()
    {
        lock (_lock)
        {
            return new CaptureMark(_frames.Count, _closes.Count);
        }
    }

    /// <summary>The frames received after <paramref name="mark"/>.</summary>
    public IReadOnlyList<CapturedFrame> FramesSince(CaptureMark mark)
    {
        lock (_lock)
        {
            return [.. _frames.Skip(mark.Frames)];
        }
    }

    /// <summary>The closings after <paramref name="mark"/>.</summary>
    public IReadOnlyList<CapturedClose> ClosesSince(CaptureMark mark)
    {
        lock (_lock)
        {
            return [.. _closes.Skip(mark.Closes)];
        }
    }

    /// <summary>Every closing so far.</summary>
    public IReadOnlyList<CapturedClose> AllCloses()
    {
        lock (_lock)
        {
            return [.. _closes];
        }
    }

    /// <summary>The connection a shard has now (the decorator of the compression, which sees no connection, asks).</summary>
    public int CurrentConnection(int shard)
    {
        lock (_lock)
        {
            return _connectionOfShard.GetValueOrDefault(shard);
        }
    }

    /// <summary>Records and journals the opening of a connection; returns its number.</summary>
    public int OnOpen(int shard, Uri uri)
    {
        var connection = Runtime.NextConnection();
        lock (_lock)
        {
            _opens++;
            _connectionOfShard[shard] = connection;
        }

        GatewayJournal.Open(Runtime.Journal, Runtime.CurrentStep, Label, connection, shard, "netcord", uri);
        Notify();
        return connection;
    }

    /// <summary>Records and journals a frame (<c>in</c> or <c>out</c>). An outgoing <c>IDENTIFY</c> is counted.</summary>
    public void OnFrame(int connection, int shard, string direction, string text)
    {
        var receivedAt = Runtime.Time.GetTimestamp();
        var frame = GatewayFrame.Parse(text);
        Runtime.RegisterSecrets(frame);
        var refused = direction == "out" && frame.Op == 2 && !Runtime.CountIdentify();

        // The rule is asked ONCE per frame: it learns as the run goes on, and the journal, the comparison and the capture must agree.
        // From here on, only the screened frame is read: what it left out reaches nothing.
        var screened = Runtime.Privacy.Screen(frame, inbound: direction == "in");
        frame = screened.Frame;
        var dropped = screened.DropReason is not null;
        var seq = GatewayJournal.Frame(
            Runtime.Journal,
            Runtime.CurrentStep,
            screened.DropReason,
            Label,
            connection,
            shard,
            "netcord",
            direction,
            frame,
            refused: refused,
            filtered: screened.Filtered
        );
        if (direction != "in")
        {
            if (refused)
            {
                // The budget stopped the run (it set the failure under its own lock): wake the waits so that they see it now.
                Notify();
            }

            return;
        }

        if (frame is { Op: 0, Type: "READY" } && frame.Data is JsonObject ready)
        {
            Runtime.Hosts.AllowResumeUrl(ready["resume_gateway_url"]?.ToString());
        }

        if (Runtime.Privacy.IsForeignGuildCreate(frame))
        {
            Runtime.Fail(
                "A GUILD_CREATE for a guild outside the whitelist arrived: the run stops (the bot must be a member of the guilds of the whitelist only)."
            );
        }

        lock (_lock)
        {
            _frames.Add(new CapturedFrame(connection, shard, frame, seq, dropped, receivedAt));
            if (frame is { Op: 0, Type: "READY" })
            {
                _readyShards.Add(shard);
                _readyGuilds += (frame.Data as JsonObject)?["guilds"] is JsonArray guilds ? guilds.Count : 0;
            }
            else if (frame is { Op: 0, Type: "GUILD_CREATE" })
            {
                _guildCreates++;
            }
        }

        Notify();
    }

    /// <summary>Records and journals the end of a connection.</summary>
    public void OnClose(int connection, int shard, int? code, string? description, string by)
    {
        var seq = GatewayJournal.Close(Runtime.Journal, Runtime.CurrentStep, Label, connection, shard, "netcord", code, description, by);
        lock (_lock)
        {
            _closes.Add(new CapturedClose(connection, shard, code, description, by, seq));
        }

        Notify();
    }

    /// <summary>
    /// Waits until <paramref name="condition"/> holds, or until <paramref name="timeout"/> (on the clock of the run) has passed. Returns whether
    /// it holds. The version is read <b>before</b> the condition is evaluated: a change that lands in between moves it, so the wait returns at
    /// once instead of sleeping on a signal that was already sent. Reading the version after the condition (or at the call of the wait) loses
    /// that change, and a run on a virtual clock then waits for ever (MP-TEST-02).
    /// </summary>
    /// <param name="condition">Evaluated on the thread of the caller, after every change. May throw to stop the wait.</param>
    /// <param name="timeout">The longest wait.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = Runtime.Time.GetTimestamp();
        while (true)
        {
            // The clock too is read before the condition: the wait never gives up on a state older than the instant that ends it.
            var left = timeout - Runtime.Time.GetElapsedTime(started);
            var version = Version;
            if (condition())
            {
                return true;
            }

            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            await WaitForChangeAsync(version, left, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Waits until <see cref="Version"/> is not <paramref name="version"/> any more, or until the timeout (which is not an error).</summary>
    public async Task WaitForChangeAsync(int version, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task signal;
        lock (_lock)
        {
            if (_version != version)
            {
                return;
            }

            signal = _signal.Task;
        }

        try
        {
            // Rounded up to a whole millisecond: WaitAsync truncates, so a shorter timeout would end at once and a caller that loops until
            // its deadline would spin until the clock moved.
            await signal
                .WaitAsync(TimeSpan.FromMilliseconds(Math.Ceiling(timeout.TotalMilliseconds)), Runtime.Time, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The window or the wait is over: the caller reads what there is.
        }
    }

    private void Notify()
    {
        TaskCompletionSource previous;
        lock (_lock)
        {
            _version++;
            previous = _signal;
            _signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        previous.TrySetResult();
    }
}
