using System.Buffers;
using Enx.NetCord.Testing.Recording;
using NetCord.Gateway.WebSockets;
using WebSocketError = System.Net.WebSockets.WebSocketError;
using WebSocketException = System.Net.WebSockets.WebSocketException;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// One in-memory WebSocket connection between a NetCord client and the fake (ADR 0009, § 1). Single use: NetCord creates a
/// new one for each attempt. A message from the client is processed inside <see cref="SendAsync"/>, before it returns;
/// frames to the client wait in a queue and are handed out by <see cref="ReceiveAsync"/>, split to the size of the buffer.
/// </summary>
/// <remarks>
/// Every field is guarded by the Gateway lock of <see cref="FakeGatewayServer"/>, the only lock of the Gateway: the queue
/// needs no lock of its own. A pending read is completed without synchronous continuation, so NetCord never runs under
/// that lock.
/// </remarks>
internal sealed class FakeWebSocketConnection : IWebSocketConnection
{
    /// <summary>The largest message a client may send (<c>gateway.mdx</c>: 4096 bytes); a larger one closes with 4002.</summary>
    public const int MaxClientMessageSize = 4096;

    private readonly FakeGatewayServer _server;
    private readonly Queue<OutgoingFrame> _outgoing = new();
    private readonly ArrayBufferWriter<byte> _incoming = new();
    private WebSocketMessageType? _incomingType;
    private bool _incomingTooLarge;
    private int _headOffset;
    private TaskCompletionSource<WebSocketConnectionReceiveResult>? _pendingReceive;
    private Memory<byte> _pendingBuffer;
    private GatewayFlowMark? _pendingMark;
    private CancellationTokenRegistration _pendingRegistration;
    private OutgoingFrame? _heldClose;

    /// <summary>Initializes a new instance of the <see cref="FakeWebSocketConnection"/> class.</summary>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="provider">The provider that created the connection.</param>
    /// <param name="number">The order of the connection in the fake, used in diagnostics.</param>
    internal FakeWebSocketConnection(FakeGatewayServer server, FakeWebSocketConnectionProvider provider, int number)
    {
        _server = server;
        Provider = provider;
        Number = number;
    }

    /// <summary>Gets the provider that created the connection.</summary>
    internal FakeWebSocketConnectionProvider Provider { get; }

    /// <summary>Gets the order of the connection in the fake.</summary>
    internal int Number { get; }

    /// <summary>Gets or sets the session bound to the connection; under the Gateway lock.</summary>
    internal FakeGatewaySession? Session { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether another connection resumed the session this one held: it behaves like a connection without session,
    /// but no handshake is awaited from its client. Cleared by its next IDENTIFY or RESUME; under the Gateway lock.
    /// </summary>
    internal bool Dispossessed { get; set; }

    /// <summary>Gets the API version the URI asked for, 9 or 10 (10 when absent), which READY returns; meaningless for an unsupported one.</summary>
    internal int ApiVersion { get; private set; } = 10;

    /// <summary>Gets a value indicating whether <see cref="OpenAsync"/> succeeded.</summary>
    internal bool Opened { get; private set; }

    /// <summary>Gets the code of the close the fake queued, or <see langword="null"/>.</summary>
    internal int? QueuedCloseCode { get; private set; }

    /// <summary>Gets a value indicating whether the client has read the close frame.</summary>
    internal bool CloseDelivered { get; private set; }

    /// <summary>Gets a value indicating whether the client has read a Reconnect (opcode 7).</summary>
    internal bool ReconnectDelivered { get; private set; }

    /// <summary>Gets a value indicating whether the client closed, aborted or disposed the connection.</summary>
    internal bool ClientEnded { get; private set; }

    /// <summary>Gets a value indicating whether the fake cut the connection because it was disposed.</summary>
    internal bool ServerCut { get; private set; }

    /// <summary>Gets the number of frames, close included, the client has not read yet.</summary>
    internal int PendingFrames => _outgoing.Count;

    /// <summary>Gets a value indicating whether the client waits in <see cref="ReceiveAsync"/> with nothing to read.</summary>
    internal bool ReaderWaiting => _pendingReceive is not null;

    /// <summary>Gets a value indicating whether the client can no longer use the connection.</summary>
    private bool IsClosedForClient => ClientEnded || CloseDelivered || ServerCut;

    /// <inheritdoc/>
    public int? CloseStatus { get; private set; }

    /// <inheritdoc/>
    public string? CloseStatusDescription { get; private set; }

    /// <summary>
    /// Opens the connection synchronously: reads the query, then queues Hello, or the 4012 close for a version other than 9 and 10.
    /// </summary>
    /// <param name="uri">The URI NetCord built; host and path are ignored.</param>
    /// <param name="cancellationToken">Unused: the operation completes synchronously.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="NotSupportedException">The URI asks for a compression or an encoding the fake does not speak.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uri);
        var query = ParseQuery(uri.Query);

        if (query.TryGetValue("encoding", out var encoding) && string.Equals(encoding, "etf", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("The fake Discord Gateway only speaks JSON (encoding=json); ETF is not supported.");
        }

        if (query.TryGetValue("compress", out var compress) && compress is "zlib-stream" or "zstd-stream")
        {
            throw new NotSupportedException(
                $"The fake Discord Gateway sends uncompressed text frames, but the client asked for compress={compress}. "
                    + "Use UncompressedGatewayCompression (FakeDiscord.CreateGatewayClient sets it)."
            );
        }

        int? supportedVersion = query.TryGetValue("v", out var version)
            ? version switch
            {
                "9" => 9,
                "10" => 10,
                _ => null,
            }
            : 10;

        lock (_server.Gate)
        {
            _server.ThrowIfDisposedUnderLock();
            if (Opened || IsClosedForClient)
            {
                throw new InvalidOperationException("A fake WebSocket connection can be opened only once.");
            }

            Opened = true;
            ApiVersion = supportedVersion ?? ApiVersion;
            _server.OnOpenedUnderLock(this, versionSupported: supportedVersion is not null);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Collects the fragments of a message and processes it once complete, before returning: parsing, session transition and
    /// answers queued. Once the fake has queued a close, read or not, a message is ignored without exception; sending throws
    /// only after the client released the connection or the fake was disposed.
    /// </summary>
    /// <param name="buffer">The fragment.</param>
    /// <param name="messageType">The message type.</param>
    /// <param name="messageFlags">The flags; <see cref="WebSocketMessageFlags.EndOfMessage"/> ends the message.</param>
    /// <param name="cancellationToken">Unused: the operation completes synchronously.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="WebSocketException">The connection is closed.</exception>
    public ValueTask SendAsync(
        ReadOnlyMemory<byte> buffer,
        WebSocketMessageType messageType,
        WebSocketMessageFlags messageFlags,
        CancellationToken cancellationToken = default
    )
    {
        lock (_server.Gate)
        {
            // Like ClientWebSocket in the CloseReceived state, sending stays allowed once the close is read, until the client
            // releases the connection: NetCord's IDENTIFY may cross a 4012 close its reader has already consumed.
            if (!Opened || ClientEnded || ServerCut)
            {
                throw new WebSocketException(WebSocketError.InvalidState, "The fake WebSocket connection is not open.");
            }

            _incomingType ??= messageType;
            if (_incoming.WrittenCount + buffer.Length > MaxClientMessageSize)
            {
                _incomingTooLarge = true;
            }
            else
            {
                _incoming.Write(buffer.Span);
            }

            if ((messageFlags & WebSocketMessageFlags.EndOfMessage) == 0)
            {
                return ValueTask.CompletedTask;
            }

            var type = _incomingType.Value;
            var tooLarge = _incomingTooLarge;
            var message = _incoming.WrittenSpan.ToArray();
            _incoming.ResetWrittenCount();
            _incomingType = null;
            _incomingTooLarge = false;

            _server.OnMessageUnderLock(this, type, message, tooLarge);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Returns the next frame, split to the size of <paramref name="buffer"/>; waits when there is none. A close frame
    /// carries no byte and sets <see cref="CloseStatus"/>.
    /// </summary>
    /// <param name="buffer">The destination.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns>The result.</returns>
    /// <exception cref="WebSocketException">The connection is closed, or ends while waiting.</exception>
    /// <exception cref="InvalidOperationException">Another read is pending.</exception>
    public ValueTask<WebSocketConnectionReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        // Must stay a non-async method: an async one would undo the mark of the flow when it returns, and NetCord's read loop, which runs the
        // handlers of the frame after this call, would not carry it (ADR 0009, amendment 09D). First, and at each call, so that the mark of the
        // previous frame never survives in the loop, even when this read throws.
        var mark = GatewayFlow.Begin(this);
        TaskCompletionSource<WebSocketConnectionReceiveResult> pending;
        lock (_server.Gate)
        {
            if (_pendingReceive is not null)
            {
                throw new InvalidOperationException("Only one read at a time is allowed on a fake WebSocket connection.");
            }

            if (!Opened || IsClosedForClient)
            {
                throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "The fake WebSocket connection is closed.");
            }

            if (_outgoing.Count > 0)
            {
                return new(TakeUnderLock(buffer.Span, mark));
            }

            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingReceive = pending;
            _pendingBuffer = buffer;
            _pendingMark = mark;
            _server.SignalUnderLock();
        }

        if (cancellationToken.CanBeCanceled)
        {
            var registration = cancellationToken.UnsafeRegister(
                static (state, token) =>
                {
                    var (connection, tcs) = ((FakeWebSocketConnection, TaskCompletionSource<WebSocketConnectionReceiveResult>))state!;
                    connection.CancelPendingReceive(tcs, token);
                },
                (this, pending)
            );
            lock (_server.Gate)
            {
                if (ReferenceEquals(_pendingReceive, pending))
                {
                    _pendingRegistration = registration;
                }
                else
                {
                    registration.Unregister();
                }
            }
        }

        return new(pending.Task);
    }

    /// <summary>Closes the connection from the client side: 1000 or 1001 end the session, another code leaves it resumable.</summary>
    /// <param name="closeStatus">The close code.</param>
    /// <param name="closeStatusDescription">The reason, only recorded.</param>
    /// <param name="cancellationToken">Unused: the operation completes synchronously.</param>
    /// <returns>A completed task.</returns>
    public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default)
    {
        lock (_server.Gate)
        {
            if (!ClientEnded)
            {
                CloseStatus ??= closeStatus;
                CloseStatusDescription ??= closeStatusDescription;
                if (Opened && !ServerCut)
                {
                    _server.Frames.Record(
                        new GatewayFrameEntry
                        {
                            ConnectionNumber = Number,
                            SessionId = Session?.Id,
                            Direction = GatewayFrameDirection.FromClient,
                            CloseCode = closeStatus,
                            CloseDescription = closeStatusDescription,
                        }
                    );
                }

                EndByClientUnderLock(ClientEnd.Closed, closeStatus);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Cuts the connection without close: the session stays resumable. Idempotent.</summary>
    public void Abort()
    {
        lock (_server.Gate)
        {
            EndByClientUnderLock(ClientEnd.Aborted, null);
        }
    }

    /// <summary>Releases the connection without close: the session stays resumable. Idempotent.</summary>
    public void Dispose()
    {
        lock (_server.Gate)
        {
            EndByClientUnderLock(ClientEnd.Disposed, null);
        }
    }

    /// <summary>Queues a frame for the client and hands it to a pending read. Call under the Gateway lock.</summary>
    /// <param name="frame">The text frame.</param>
    /// <param name="replay">Whether the frame is a retained dispatch replayed by a RESUME, for the journal.</param>
    internal void EnqueueUnderLock(GatewayFrame frame, bool replay = false) =>
        EnqueueUnderLock(new OutgoingFrame(frame, replay, null, null));

    /// <summary>Queues the close frame after the frames already waiting. Call under the Gateway lock.</summary>
    /// <param name="code">The close code.</param>
    /// <param name="description">The close reason.</param>
    /// <param name="holdUntilClientMessage">
    /// Whether the frame waits for the client's first message (the 4012 of an unsupported version): NetCord sends IDENTIFY
    /// right after opening, and its reader would otherwise race it, release the connection and make <c>StartAsync</c> throw.
    /// </param>
    internal void QueueCloseUnderLock(int code, string? description, bool holdUntilClientMessage = false)
    {
        QueuedCloseCode = code;
        var frame = new OutgoingFrame(null, false, code, description);
        if (holdUntilClientMessage)
        {
            _heldClose = frame;
        }
        else
        {
            EnqueueUnderLock(frame);
        }
    }

    /// <summary>Queues the close that waited for the client's first message, if there is one. Call under the Gateway lock.</summary>
    internal void ReleaseHeldCloseUnderLock()
    {
        if (_heldClose is { } held)
        {
            _heldClose = null;
            EnqueueUnderLock(held);
            _server.SignalUnderLock();
        }
    }

    /// <summary>Cuts the connection because the fake is disposed: a pending read fails like on a dropped socket. Call under the Gateway lock.</summary>
    internal void CutUnderLock()
    {
        ServerCut = true;
        Session = null;
        FailPendingUnderLock();
    }

    private void EnqueueUnderLock(OutgoingFrame frame)
    {
        if (IsClosedForClient || QueuedCloseCode is not null && frame.CloseCode is null)
        {
            return; // nothing is written after a close
        }

        _server.Frames.Record(
            new GatewayFrameEntry
            {
                ConnectionNumber = Number,
                SessionId = Session?.Id,
                Direction = GatewayFrameDirection.ToClient,
                Opcode = frame.Text?.Opcode,
                EventName = frame.Text?.EventName,
                Sequence = frame.Text?.Sequence,
                Json = frame.Text?.Json,
                IsReplay = frame.Replay,
                CloseCode = frame.CloseCode,
                CloseDescription = frame.Description,
            }
        );
        _outgoing.Enqueue(frame);
        if (_pendingReceive is { } pending)
        {
            var result = TakeUnderLock(_pendingBuffer.Span, _pendingMark!); // filled before the reader is released
            _pendingReceive = null;
            _pendingBuffer = default;
            _pendingMark = null;
            _pendingRegistration.Unregister();
            _pendingRegistration = default;
            pending.TrySetResult(result);
        }
    }

    /// <summary>
    /// Takes the next fragment for a reader, whose mark receives the origin of the frame with its last fragment: it is the flow of that read that
    /// runs the handlers. Call under the Gateway lock.
    /// </summary>
    private WebSocketConnectionReceiveResult TakeUnderLock(Span<byte> destination, GatewayFlowMark mark)
    {
        var head = _outgoing.Peek();
        if (head.CloseCode is { } code)
        {
            _outgoing.Dequeue();
            CloseStatus = code;
            CloseStatusDescription = head.Description;
            CloseDelivered = true;
            _server.SignalUnderLock();
            return new(0, WebSocketMessageType.Close, true);
        }

        var remaining = head.Data.AsSpan(_headOffset);
        var count = Math.Min(remaining.Length, destination.Length);
        remaining[..count].CopyTo(destination);
        _headOffset += count;
        if (_headOffset < head.Data.Length)
        {
            return new(count, WebSocketMessageType.Text, false);
        }

        _outgoing.Dequeue();
        _headOffset = 0;
        ReconnectDelivered |= head.Text?.Opcode == GatewayFrames.Reconnect;
        if (head.Text is { } frame)
        {
            mark.Fill(frame);
        }

        return new(count, WebSocketMessageType.Text, true);
    }

    private void EndByClientUnderLock(ClientEnd end, int? closeStatus)
    {
        if (ClientEnded)
        {
            return;
        }

        ClientEnded = true;
        FailPendingUnderLock();
        _server.OnClientEndedUnderLock(this, end, closeStatus);
    }

    private void FailPendingUnderLock()
    {
        if (_pendingReceive is { } pending)
        {
            _pendingReceive = null;
            _pendingBuffer = default;
            _pendingMark = null;
            _pendingRegistration.Unregister();
            _pendingRegistration = default;
            pending.TrySetException(
                new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "The fake WebSocket connection was closed.")
            );
        }
    }

    private void CancelPendingReceive(TaskCompletionSource<WebSocketConnectionReceiveResult> tcs, CancellationToken token)
    {
        lock (_server.Gate)
        {
            if (!ReferenceEquals(_pendingReceive, tcs))
            {
                return;
            }

            _pendingReceive = null;
            _pendingBuffer = default;
            _pendingMark = null;
            _pendingRegistration = default;
            _server.SignalUnderLock();
        }

        tcs.TrySetCanceled(token);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString(separator < 0 ? pair : pair[..separator]);
            var value = separator < 0 ? string.Empty : Uri.UnescapeDataString(pair[(separator + 1)..]);
            values[name] = value;
        }

        return values;
    }

    // Either a text frame, or a close (Text is null).
    private sealed record OutgoingFrame(GatewayFrame? Text, bool Replay, int? CloseCode, string? Description)
    {
        public byte[] Data => Text?.Json ?? [];
    }
}

/// <summary>How the client left a connection: which member of <see cref="IWebSocketConnection"/> it called first.</summary>
internal enum ClientEnd
{
    /// <summary><c>CloseAsync</c>: the client is being closed and does not reconnect.</summary>
    Closed,

    /// <summary><c>Abort</c>: how NetCord leaves a connection after a Reconnect (opcode 7), before it reconnects.</summary>
    Aborted,

    /// <summary><c>Dispose</c>: how NetCord leaves a connection whose close it has read.</summary>
    Disposed,
}
