using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>What a raw connection received and an exchange has not read yet.</summary>
internal abstract record RawEvent(long JournalSeq)
{
    /// <summary>A frame of the server.</summary>
    /// <param name="Value">The frame.</param>
    /// <param name="JournalSeq">The <c>seq</c> of its <c>gateway.frame</c> entry.</param>
    /// <param name="Dropped">
    /// True when the journal does not carry its payload (a guild outside the whitelist, a private dispatch of a third party, a frame that cannot be
    /// read), the decision taken once when the frame was received (<see cref="GatewayFramePrivacy.DropReason"/> learns, never ask it again): an exchange
    /// never compares it and never captures a value of it, or the value would reach an <c>expectation</c> or a <c>resource</c> (ADR 0015 section 6).
    /// </param>
    internal sealed record Frame(GatewayFrame Value, long JournalSeq, bool Dropped) : RawEvent(JournalSeq);

    /// <summary>The closing of the connection.</summary>
    internal sealed record Close(int? Code, string? Description, long JournalSeq) : RawEvent(JournalSeq);
}

/// <summary>
/// The events of a window of a raw connection (an expectation, a collection), opened at its creation: they are read as they come
/// until <c>duration</c> has passed on the clock of the run, then only those already queued at that moment are still read. A reader
/// that runs late therefore misses nothing that came in, and a server that never stops talking does not keep the window open.
/// </summary>
internal sealed class RawWindow(RawGatewayConnection connection, TimeSpan duration, TimeProvider time)
{
    private readonly long _started = time.GetTimestamp();
    private int? _queuedAtTheEnd;

    /// <summary>The next event of the window, or <see langword="null"/> when the window is over.</summary>
    public async Task<RawEvent?> NextAsync(CancellationToken cancellationToken)
    {
        var left = duration - time.GetElapsedTime(_started);
        if (left <= TimeSpan.Zero)
        {
            _queuedAtTheEnd ??= connection.Queued;
            if (_queuedAtTheEnd == 0)
            {
                return null;
            }

            _queuedAtTheEnd--;
        }

        return await connection.NextAsync(left, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// A raw WebSocket connection (ADR 0015 section 3), for the points NetCord cannot make: an <c>IDENTIFY</c> without
/// <c>intents</c>, a <c>RESUME</c> on a connection that is already identified. A reader task keeps every frame, so a connection
/// that stays open while another one acts (UR-039 step 4) loses nothing. Between two exchanges the tool beats for it, and
/// those frames are journaled <c>auto</c> and are not part of any expectation.
/// </summary>
internal sealed class RawGatewayConnection : IAsyncDisposable
{
    private const double HeartbeatShare = 0.9;
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);

    private readonly RawGatewayHandle _handle;
    private readonly GatewayRuntime _runtime;
    private readonly IRawSocket _socket;
    private readonly Channel<RawEvent> _events = Channel.CreateUnbounded<RawEvent>();
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lock = new();
    private Task? _reader;
    private Task? _heartbeat;
    private int _connection;
    private long? _lastSequence;
    private int _pendingAutoAcks;
    private int _closeLogged;
    private volatile bool _inExchange;
    private volatile bool _open;

    /// <summary>Creates the connection of a handle over a raw socket; nothing is opened yet.</summary>
    public RawGatewayConnection(RawGatewayHandle handle, GatewayRuntime runtime, IRawSocket socket)
    {
        _handle = handle;
        _runtime = runtime;
        _socket = socket;
    }

    /// <summary>True from <see cref="OpenAsync"/> until the connection is closed or dropped.</summary>
    public bool IsOpen => _open;

    /// <summary>The closing the server sent, if it did (otherwise <see langword="null"/>).</summary>
    public RawEvent.Close? ServerClose { get; private set; }

    /// <summary>The last <c>s</c> received (<c>null</c> before the first dispatch).</summary>
    public long? LastSequence
    {
        get
        {
            lock (_lock)
            {
                return _lastSequence;
            }
        }
    }

    /// <summary>During an exchange the tool does not beat: only the scenario sends.</summary>
    public void BeginExchange() => _inExchange = true;

    /// <summary>Ends the exchange: the tool beats for the connection again.</summary>
    public void EndExchange() => _inExchange = false;

    /// <summary>Opens the connection (the host is checked first) and starts reading.</summary>
    public async Task OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        try
        {
            _runtime.Hosts.Check(uri);
        }
        catch (ProbeGuardException exception)
        {
            _runtime.Fail(exception.Message);
            throw;
        }

        _connection = _runtime.NextConnection();
        GatewayJournal.Open(_runtime.Journal, _runtime.CurrentStep, _handle.Label, _connection, 0, "raw", uri);
        try
        {
            await _socket.OpenAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogClose(null, "the connection could not be opened: " + exception.GetType().Name, "error");
            throw;
        }

        _open = true;
        _reader = Task.Run(() => ReadLoopAsync(_stop.Token), CancellationToken.None);
    }

    /// <summary>Sends a frame and journals it. An <c>IDENTIFY</c> waits for its spacing, is counted, and is refused when the budget is spent.</summary>
    public async Task SendAsync(string text, CancellationToken cancellationToken)
    {
        var frame = GatewayFrame.Parse(text);
        if (frame.Op == 2)
        {
            await _runtime.WaitIdentifySpacingAsync(_handle.Label, cancellationToken).ConfigureAwait(false);
            if (!_runtime.CountIdentify())
            {
                // Refused (the budget, or a run that already failed): it is counted as refused and does not leave.
                _runtime.ThrowIfFailed();
            }
        }

        GatewayJournal.Frame(_runtime.Journal, _runtime.CurrentStep, _runtime.Privacy.DropReason(frame, inbound: false), _handle.Label, _connection, 0, "raw", "out", frame);
        await _socket.SendTextAsync(text, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How many events are queued and not read yet.</summary>
    public int Queued => _events.Reader.Count;

    /// <summary>
    /// The next event of the connection, or <see langword="null"/> when none is queued once <paramref name="timeout"/> has passed (or when the
    /// connection is over and nothing is left). An event that is already queued is returned whatever the timeout, zero included: a reader that
    /// runs late never takes a frame that came in for silence.
    /// </summary>
    public async Task<RawEvent?> NextAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_events.Reader.TryRead(out var queued))
        {
            return queued;
        }

        if (timeout <= TimeSpan.Zero)
        {
            return null;
        }

        using var timer = new CancellationTokenSource(timeout, _runtime.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            while (await _events.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                if (_events.Reader.TryRead(out var next))
                {
                    return next;
                }
            }

            return null;
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return _events.Reader.TryRead(out var late) ? late : null;
        }
    }

    /// <summary>Drops the connection without a closing handshake (the session stays resumable).</summary>
    public void Abort()
    {
        LogClose(null, "aborted by the client", "client");
        _open = false;
        _socket.Abort();
        _stop.Cancel();
    }

    /// <summary>Closes the connection from the client side and waits a few seconds for the server to finish.</summary>
    public async Task CloseAsync(int code, CancellationToken cancellationToken)
    {
        LogClose(code, "closed by the client", "client");
        _open = false;
        try
        {
            await _socket.CloseAsync(code, null, cancellationToken).ConfigureAwait(false);
            if (_reader is { } reader)
            {
                await reader.WaitAsync(CloseWait, _runtime.Time, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is TimeoutException or System.Net.WebSockets.WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            _socket.Abort();
        }
        finally
        {
            _stop.Cancel();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _open = false;
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (var task in new[] { _reader, _heartbeat })
        {
            if (task is null)
            {
                continue;
            }

            try
            {
                await task.WaitAsync(CloseWait, _runtime.Time).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or TimeoutException)
            {
                // The task was cancelled or is stuck: the socket below is disposed anyway.
            }
        }

        await _socket.DisposeAsync().ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task ReadLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await _socket.ReceiveAsync(cancellationToken).ConfigureAwait(false);
                if (message.IsClose)
                {
                    var seq = LogClose(message.CloseCode, message.CloseDescription, "server");
                    var close = new RawEvent.Close(message.CloseCode, message.CloseDescription, seq);
                    ServerClose = close;
                    _open = false;
                    _events.Writer.TryWrite(close);
                    break;
                }

                Handle(GatewayFrame.Parse(message.Text ?? string.Empty));
            }
        }
        catch (OperationCanceledException)
        {
            // Aborted or disposed.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var seq = LogClose(null, "the connection failed: " + exception.GetType().Name, "error");
            var close = new RawEvent.Close(null, exception.GetType().Name, seq);
            ServerClose = close;
            _open = false;
            _events.Writer.TryWrite(close);
        }
        finally
        {
            _events.Writer.TryComplete();
            _socket.ReadingEnded();
        }
    }

    private void Handle(GatewayFrame frame)
    {
        lock (_lock)
        {
            if (frame.Sequence is { } sequence)
            {
                _lastSequence = sequence;
            }
        }

        if (frame is { Op: 0, Type: "READY" } && frame.Data is JsonObject ready)
        {
            _runtime.Hosts.AllowResumeUrl(ready["resume_gateway_url"]?.ToString());
        }

        if (_runtime.Privacy.IsForeignGuildCreate(frame))
        {
            _runtime.Fail("A GUILD_CREATE for a guild outside the whitelist arrived: the run stops (the bot must be a member of the guilds of the whitelist only).");
        }

        // The rule is asked ONCE per frame: it learns as the run goes on, and the journal, the event and the capture must agree.
        var dropReason = _runtime.Privacy.DropReason(frame);
        var automatic = _handle.Heartbeat == RawHeartbeat.AutomaticBetweenExchanges && !_inExchange;
        if (frame.Op == 11 && automatic && Interlocked.CompareExchange(ref _pendingAutoAcks, 0, 0) > 0)
        {
            Interlocked.Decrement(ref _pendingAutoAcks);
            GatewayJournal.Frame(_runtime.Journal, _runtime.CurrentStep, dropReason, _handle.Label, _connection, 0, "raw", "in", frame, auto: true);
            return;
        }

        var seq = GatewayJournal.Frame(_runtime.Journal, _runtime.CurrentStep, dropReason, _handle.Label, _connection, 0, "raw", "in", frame);
        if (frame.Op == 1 && automatic)
        {
            // The server asks for a heartbeat between two exchanges: answer it, the exchange never sees it.
            _ = SendHeartbeatAsync();
            return;
        }

        if (frame.Op == 10 && _handle.Heartbeat == RawHeartbeat.AutomaticBetweenExchanges
            && frame.Data is JsonObject hello && hello["heartbeat_interval"] is JsonValue interval && interval.TryGetValue<double>(out var milliseconds) && milliseconds > 0)
        {
            // Called here, not queued to the pool: the loop runs up to its first delay at once, so the timer of the first beat exists before
            // the HELLO is handed out, and the interval counts from its reception (MP-TEST-03).
            _heartbeat = HeartbeatLoopAsync(TimeSpan.FromMilliseconds(milliseconds * HeartbeatShare), _stop.Token);
        }

        _events.Writer.TryWrite(new RawEvent.Frame(frame, seq, dropReason is not null));
    }

    private async Task HeartbeatLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, _runtime.Time, cancellationToken).ConfigureAwait(false);
                if (!_open)
                {
                    return;
                }

                if (!_inExchange)
                {
                    await SendHeartbeatAsync().ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The connection ended.
        }
    }

    private async Task SendHeartbeatAsync()
    {
        try
        {
            var text = new JsonObject { ["op"] = 1, ["d"] = LastSequence }.ToJsonString();
            Interlocked.Increment(ref _pendingAutoAcks);
            GatewayJournal.Frame(_runtime.Journal, _runtime.CurrentStep, null, _handle.Label, _connection, 0, "raw", "out", GatewayFrame.Parse(text), auto: true);
            await _socket.SendTextAsync(text, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is OperationCanceledException or System.Net.WebSockets.WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The connection is going away: the reader reports it.
        }
    }

    private long LogClose(int? code, string? description, string by)
    {
        if (Interlocked.Exchange(ref _closeLogged, 1) != 0)
        {
            return 0;
        }

        return GatewayJournal.Close(_runtime.Journal, _runtime.CurrentStep, _handle.Label, _connection, 0, "raw", code, description, by);
    }
}
