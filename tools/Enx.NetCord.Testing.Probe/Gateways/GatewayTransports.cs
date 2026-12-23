using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>How the NetCord client asks for the frames: JSON text (<c>compress=uncompressed</c>) or the zlib stream.</summary>
internal enum GatewayCompressionMode
{
    /// <summary>The frames are JSON text (ADR 0015 section 3; to be confirmed against the real Gateway, UR-060).</summary>
    Uncompressed,

    /// <summary>The fallback: NetCord's zlib compression, with a decorator that journals what it decompresses.</summary>
    ZLibStream,
}

/// <summary>A NetCord client to build: its intents, its shards, how it is compressed.</summary>
/// <param name="Label">The handle.</param>
/// <param name="Intents">The intents.</param>
/// <param name="Shards">The shard count.</param>
/// <param name="MaxConcurrency"><c>max_concurrency</c> of <c>GET /gateway/bot</c>, which a sharded client needs not to ask for it itself.</param>
/// <param name="Compression">How the frames are compressed.</param>
internal sealed record GatewayClientSpec(string Label, GatewayIntents Intents, int Shards, int MaxConcurrency, GatewayCompressionMode Compression);

/// <summary>The NetCord client of a handle, behind the capturing transport: started, then closed.</summary>
internal interface IGatewayClientHandle : IAsyncDisposable
{
    /// <summary>Starts the client; the frames reach the capture it was built with.</summary>
    ValueTask StartAsync(CancellationToken cancellationToken);

    /// <summary>Closes the client (close 1000) and waits for its connections to end.</summary>
    ValueTask CloseAsync(CancellationToken cancellationToken);
}

/// <summary>One message read from a raw socket.</summary>
/// <param name="IsClose">True for the closing of the connection.</param>
/// <param name="Text">The text of a frame.</param>
/// <param name="CloseCode">The close code, if the server gave one.</param>
/// <param name="CloseDescription">The close reason.</param>
internal readonly record struct RawSocketMessage(bool IsClose, string? Text, int? CloseCode, string? CloseDescription);

/// <summary>A raw WebSocket (BCL): the voice of the protocol points. The real one is built by the live session only.</summary>
internal interface IRawSocket : IAsyncDisposable
{
    /// <summary>Connects to the URI (already checked against the host policy).</summary>
    Task OpenAsync(Uri uri, CancellationToken cancellationToken);

    /// <summary>Sends a text frame.</summary>
    Task SendTextAsync(string text, CancellationToken cancellationToken);

    /// <summary>Reads the next whole message (text frames are reassembled).</summary>
    Task<RawSocketMessage> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Starts the closing handshake with this code.</summary>
    Task CloseAsync(int code, string? description, CancellationToken cancellationToken);

    /// <summary>Drops the connection without a closing handshake.</summary>
    void Abort();

    /// <summary>
    /// The reader of the connection is over: it reads nothing more, and everything it read is journaled and queued. A real socket has
    /// nothing to do; the offline tests learn from it that the closing of their scripted server has been taken in (MP-TEST-04).
    /// </summary>
    void ReadingEnded()
    {
    }
}

/// <summary>
/// What the run needs from the Gateway transports. The live implementation builds the NetCord clients, the
/// <c>WebSocketConnectionProvider</c> and the <c>ClientWebSocket</c>, and exists in <c>LiveSession</c> only; the tests script it.
/// </summary>
internal interface IProbeGatewayTransports
{
    /// <summary>Builds the NetCord client of a handle, behind a capturing provider that writes to <paramref name="capture"/>.</summary>
    IGatewayClientHandle CreateClient(GatewayClientSpec spec, HandleCapture capture);

    /// <summary>Builds a raw socket.</summary>
    IRawSocket CreateRawSocket();
}
