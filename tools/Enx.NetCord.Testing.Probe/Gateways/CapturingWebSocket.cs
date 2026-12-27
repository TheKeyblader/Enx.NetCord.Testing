using System.Text;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>
/// The decorator of the NetCord transport (ADR 0015 section 3): it wraps the provider NetCord would use, and every connection it
/// gives journals what it opens, sends, receives and closes with. A shard has its own provider (<paramref name="shard"/>).
/// </summary>
/// <param name="inner">The provider that really connects (the live session passes NetCord's own; the tests, a script).</param>
/// <param name="capture">Where the frames go.</param>
/// <param name="shard">The shard this provider serves.</param>
/// <param name="logReceived">False when the frames are read by the decorator of the compression instead (the fallback).</param>
internal sealed class CapturingWebSocketConnectionProvider(
    IWebSocketConnectionProvider inner,
    HandleCapture capture,
    int shard,
    bool logReceived = true
) : IWebSocketConnectionProvider
{
    /// <inheritdoc />
    public IWebSocketConnection CreateConnection() =>
        new CapturingWebSocketConnection(inner.CreateConnection(), capture, shard, logReceived);
}

/// <summary>
/// A connection that delegates everything and journals one entry per frame: the fragments of a message are gathered up to
/// <c>EndOfMessage</c> and written once, on a copy. The closing, its code and its description have their entry too.
/// </summary>
internal sealed class CapturingWebSocketConnection : IWebSocketConnection
{
    private readonly IWebSocketConnection _inner;
    private readonly HandleCapture _capture;
    private readonly int _shard;
    private readonly bool _logReceived;
    private readonly MemoryStream _incoming = new();
    private readonly MemoryStream _outgoing = new();
    private int _connection;
    private int _closeLogged;

    /// <summary>Creates a connection that observes <paramref name="inner"/>.</summary>
    public CapturingWebSocketConnection(IWebSocketConnection inner, HandleCapture capture, int shard, bool logReceived)
    {
        _inner = inner;
        _capture = capture;
        _shard = shard;
        _logReceived = logReceived;
    }

    /// <inheritdoc />
    public int? CloseStatus => _inner.CloseStatus;

    /// <inheritdoc />
    public string? CloseStatusDescription => _inner.CloseStatusDescription;

    /// <inheritdoc />
    public async ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        try
        {
            _capture.Runtime.Hosts.Check(uri);
        }
        catch (ProbeGuardException exception)
        {
            _capture.Runtime.Fail(exception.Message);
            throw;
        }

        _connection = _capture.OnOpen(_shard, uri);
        try
        {
            await _inner.OpenAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogClose(null, "the connection could not be opened: " + exception.GetType().Name, "error");
            throw;
        }
    }

    /// <inheritdoc />
    public void Abort()
    {
        LogClose(null, "aborted by the client", "client");
        _inner.Abort();
    }

    /// <inheritdoc />
    public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default)
    {
        LogClose(closeStatus, closeStatusDescription, "client");
        return _inner.CloseAsync(closeStatus, closeStatusDescription, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<WebSocketConnectionReceiveResult> ReceiveAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var result = await _inner.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (result.MessageType == WebSocketMessageType.Close)
        {
            _incoming.SetLength(0);
            LogClose(_inner.CloseStatus, _inner.CloseStatusDescription, "server");
        }
        else if (_logReceived)
        {
            _incoming.Write(buffer.Span[..result.Count]);
            if (result.EndOfMessage)
            {
                var text = Encoding.UTF8.GetString(_incoming.GetBuffer(), 0, (int)_incoming.Length);
                _incoming.SetLength(0);
                _capture.OnFrame(_connection, _shard, "in", text);
            }
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask SendAsync(
        ReadOnlyMemory<byte> buffer,
        WebSocketMessageType messageType,
        WebSocketMessageFlags messageFlags,
        CancellationToken cancellationToken = default
    )
    {
        if (messageType == WebSocketMessageType.Text)
        {
            _outgoing.Write(buffer.Span);
            if (messageFlags.HasFlag(WebSocketMessageFlags.EndOfMessage))
            {
                var text = Encoding.UTF8.GetString(_outgoing.GetBuffer(), 0, (int)_outgoing.Length);
                _outgoing.SetLength(0);
                var isIdentify = GatewayFrame.Parse(text).Op == 2;
                if (isIdentify)
                {
                    // Every IDENTIFY of NetCord waits here for its slot (5.5 s after the last one of the launch): the next shards of a
                    // Connect and the reconnections NetCord makes by itself go through this decorator too (MP-03C). NetCord sends a frame
                    // in one message, so no fragment of it has left yet.
                    await _capture.Runtime.WaitIdentifySpacingAsync(_capture.Label, cancellationToken).ConfigureAwait(false);
                }

                _capture.OnFrame(_connection, _shard, "out", text);
                if (isIdentify && _capture.Runtime.Failure is not null)
                {
                    // The budget is spent: this IDENTIFY does not leave.
                    _inner.Abort();
                    throw new ProbeAbortException(_capture.Runtime.Failure);
                }
            }
        }

        await _inner.SendAsync(buffer, messageType, messageFlags, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _inner.Dispose();

    private void LogClose(int? code, string? description, string by)
    {
        if (Interlocked.Exchange(ref _closeLogged, 1) == 0)
        {
            _capture.OnClose(_connection, _shard, code, description, by);
        }
    }
}

/// <summary>
/// The fallback of ADR 0015 section 3, for the day the real Gateway refuses <c>compress=uncompressed</c> (UR-060): NetCord keeps its
/// zlib compression and this decorator journals each message it decompresses. Frames the client sends are read by the connection.
/// </summary>
internal sealed class CapturingGatewayCompression(IGatewayCompression inner, HandleCapture capture, int shard) : IGatewayCompression
{
    /// <inheritdoc />
    public string Name => inner.Name;

    /// <inheritdoc />
    public void Initialize() => inner.Initialize();

    /// <inheritdoc />
    public ReadOnlySpan<byte> Decompress(ReadOnlySpan<byte> payload)
    {
        var output = inner.Decompress(payload);
        capture.OnFrame(capture.CurrentConnection(shard), shard, "in", Encoding.UTF8.GetString(output));
        return output;
    }

    /// <inheritdoc />
    public void Dispose() => inner.Dispose();
}
