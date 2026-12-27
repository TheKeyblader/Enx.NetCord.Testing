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
    /// True when the journal does not carry its payload (a guild outside the whitelist, a private dispatch of a third party, a <c>third-party</c>
    /// presence, voice state or member, a frame that cannot be read), the decision taken once when the frame was received
    /// (<see cref="GatewayFramePrivacy.Screen"/>; it learns from the frame, never ask it again): an exchange never compares it and never captures a
    /// value of it, or the value would reach an <c>expectation</c> or a <c>resource</c> (ADR 0015 section 6).
    /// </param>
    internal sealed record Frame(GatewayFrame Value, long JournalSeq, bool Dropped) : RawEvent(JournalSeq);

    /// <summary>The closing of the connection.</summary>
    internal sealed record Close(int? Code, string? Description, long JournalSeq) : RawEvent(JournalSeq);

    /// <summary>
    /// When the reader got it, as a timestamp of the clock of the run: a window of an exchange is about when an event arrived, not about when
    /// the exchange came to read it.
    /// </summary>
    public long ReceivedAt { get; init; }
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
    private TaskCompletionSource? _handling; // the message the reader has received and not queued yet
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
    public Task SendAsync(string text, CancellationToken cancellationToken) => SendAsync(text, binary: false, cancellationToken);

    /// <summary>
    /// The same, in a binary message or a text one. The journal entry carries the text either way (never an encoding of the bytes), so
    /// the masking of the journal reads it, and says <c>binary</c>.
    /// </summary>
    public async Task SendAsync(string text, bool binary, CancellationToken cancellationToken)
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

        GatewayJournal.Frame(
            _runtime.Journal,
            _runtime.CurrentStep,
            _runtime.Privacy.DropReason(frame, inbound: false),
            _handle.Label,
            _connection,
            0,
            "raw",
            "out",
            frame,
            binary: binary
        );
        await (binary ? _socket.SendBinaryAsync(text, cancellationToken) : _socket.SendTextAsync(text, cancellationToken)).ConfigureAwait(
            false
        );
    }

    /// <summary>The next event of the connection, or <see langword="null"/> after <paramref name="timeout"/> (or when it is over and nothing is left).</summary>
    public Task<RawEvent?> NextAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        NextAsync(_runtime.Time.GetTimestamp(), timeout, cancellationToken);

    /// <summary>
    /// The next event of the connection that arrived within <paramref name="window"/> counted from <paramref name="since"/> (a timestamp of the
    /// clock of the run), or <see langword="null"/> when there is none. An event already received counts even when the window has closed by the
    /// time it is read (the thread of the exchange may be late), and even when the reader is still handling it; one received after the window
    /// stays for the next read (MP-TEST-06).
    /// </summary>
    public async Task<RawEvent?> NextAsync(long since, TimeSpan window, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var left = window - _runtime.Time.GetElapsedTime(since);
        if (left > TimeSpan.Zero && !_events.Reader.TryPeek(out _))
        {
            using var timer = new CancellationTokenSource(left, _runtime.Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
            try
            {
                await _events.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                // The window is over: what arrived inside it is still read below.
            }
        }

        // A message the reader has stamped may not be queued yet: let it finish before saying that nothing arrived.
        if (!_events.Reader.TryPeek(out _) && Volatile.Read(ref _handling) is { } handling)
        {
            await handling.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        // One reader only (the exchange), so what is peeked is what is read.
        if (_events.Reader.TryPeek(out var next) && _runtime.Time.GetElapsedTime(since, next.ReceivedAt) <= window)
        {
            _events.Reader.TryRead(out _);
            return next;
        }

        return null;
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
        catch (Exception exception)
            when (exception
                    is TimeoutException
                        or System.Net.WebSockets.WebSocketException
                        or ObjectDisposedException
                        or InvalidOperationException
            )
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

                // Published before the stamp: whoever looks after the end of a window sees any message stamped inside it, queued or not.
                var handling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Interlocked.Exchange(ref _handling, handling); // a full fence: the clock is not read before the publication
                try
                {
                    var receivedAt = _runtime.Time.GetTimestamp();
                    if (message.IsClose)
                    {
                        var seq = LogClose(message.CloseCode, message.CloseDescription, "server");
                        var close = new RawEvent.Close(message.CloseCode, message.CloseDescription, seq) { ReceivedAt = receivedAt };
                        ServerClose = close;
                        _open = false;
                        _events.Writer.TryWrite(close);
                        break;
                    }

                    Handle(GatewayFrame.Parse(message.Text ?? string.Empty), receivedAt);
                }
                finally
                {
                    Volatile.Write(ref _handling, null);
                    handling.TrySetResult();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Aborted or disposed.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            var seq = LogClose(null, "the connection failed: " + exception.GetType().Name, "error");
            var close = new RawEvent.Close(null, exception.GetType().Name, seq) { ReceivedAt = _runtime.Time.GetTimestamp() };
            ServerClose = close;
            _open = false;
            _events.Writer.TryWrite(close);
        }
        finally
        {
            _events.Writer.TryComplete();
            _socket.OnReadingEnded();
        }
    }

    private void Handle(GatewayFrame frame, long receivedAt)
    {
        _runtime.RegisterSecrets(frame);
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
            _runtime.Fail(
                "A GUILD_CREATE for a guild outside the whitelist arrived: the run stops (the bot must be a member of the guilds of the whitelist only)."
            );
        }

        // The rule is asked ONCE per frame: it learns as the run goes on, and the journal, the event and the capture must agree.
        // From here on, only the screened frame is read: what it left out reaches nothing.
        var screened = _runtime.Privacy.Screen(frame);
        frame = screened.Frame;
        var dropReason = screened.DropReason;
        var automatic = _handle.Heartbeat == RawHeartbeat.AutomaticBetweenExchanges && !_inExchange;
        if (frame.Op == 11 && automatic && Interlocked.CompareExchange(ref _pendingAutoAcks, 0, 0) > 0)
        {
            Interlocked.Decrement(ref _pendingAutoAcks);
            GatewayJournal.Frame(
                _runtime.Journal,
                _runtime.CurrentStep,
                dropReason,
                _handle.Label,
                _connection,
                0,
                "raw",
                "in",
                frame,
                auto: true,
                filtered: screened.Filtered
            );
            return;
        }

        var seq = GatewayJournal.Frame(
            _runtime.Journal,
            _runtime.CurrentStep,
            dropReason,
            _handle.Label,
            _connection,
            0,
            "raw",
            "in",
            frame,
            filtered: screened.Filtered
        );
        if (frame.Op == 1 && automatic)
        {
            // The server asks for a heartbeat between two exchanges: answer it, the exchange never sees it.
            _ = SendHeartbeatAsync();
            return;
        }

        if (
            frame.Op == 10
            && _handle.Heartbeat == RawHeartbeat.AutomaticBetweenExchanges
            && frame.Data is JsonObject hello
            && hello["heartbeat_interval"] is JsonValue interval
            && interval.TryGetValue<double>(out var milliseconds)
            && milliseconds > 0
        )
        {
            // Started here, not on another thread: the loop runs up to its first delay before HELLO can be read, so the interval counts
            // from HELLO and an advance of the clock made after it is never missed (MP-TEST-03). Rounded up to a whole millisecond: a delay of
            // zero would make the loop spin on the reader thread.
            _heartbeat = HeartbeatLoopAsync(TimeSpan.FromMilliseconds(Math.Ceiling(milliseconds * HeartbeatShare)), _stop.Token);
        }

        _events.Writer.TryWrite(new RawEvent.Frame(frame, seq, dropReason is not null) { ReceivedAt = receivedAt });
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
            GatewayJournal.Frame(
                _runtime.Journal,
                _runtime.CurrentStep,
                null,
                _handle.Label,
                _connection,
                0,
                "raw",
                "out",
                GatewayFrame.Parse(text),
                auto: true
            );
            await _socket.SendTextAsync(text, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
            when (exception
                    is OperationCanceledException
                        or System.Net.WebSockets.WebSocketException
                        or ObjectDisposedException
                        or InvalidOperationException
            )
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
