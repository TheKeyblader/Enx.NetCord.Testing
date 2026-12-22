using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The WebSocket provider of one client, or of one shard of a sharded client (ADR 0009, § 1): each call to
/// <see cref="CreateConnection"/> returns a new single-use <see cref="FakeWebSocketConnection"/> attached to the fake.
/// </summary>
/// <remarks>
/// It also remembers, under the Gateway lock, that NetCord is expected to reconnect after a close or a Reconnect (opcode 7) the fake
/// sent (condition 5 of the barrier, ADR 0009, § 7), until a later connection of this provider is bound to a session.
/// </remarks>
internal sealed class FakeWebSocketConnectionProvider : IWebSocketConnectionProvider
{
    private readonly FakeGatewayServer _server;

    /// <summary>Initializes a new instance of the <see cref="FakeWebSocketConnectionProvider"/> class.</summary>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="number">The order of the provider in the fake, used in diagnostics.</param>
    internal FakeWebSocketConnectionProvider(FakeGatewayServer server, int number)
    {
        _server = server;
        Number = number;
    }

    /// <summary>Gets the order of the provider in the fake.</summary>
    public int Number { get; }

    /// <summary>
    /// Gets what makes a reconnection expected, for the diagnostics, such as <c>the close 4000 Unknown error</c>, or <see langword="null"/> when
    /// none is; read under the Gateway lock.
    /// </summary>
    internal string? ReconnectCause { get; private set; }

    /// <summary>Gets the number of the connection that received that close or that Reconnect; read under the Gateway lock.</summary>
    internal int ReconnectAfterConnection { get; private set; }

    /// <summary>Creates a new connection to the fake.</summary>
    /// <returns>A new, unopened connection.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IWebSocketConnection CreateConnection() => _server.CreateConnection(this);

    /// <summary>Records that NetCord will reconnect after a close or a Reconnect. Call under the Gateway lock.</summary>
    /// <param name="cause">What makes it reconnect, for the diagnostics.</param>
    /// <param name="connection">The connection number.</param>
    internal void ExpectReconnect(string cause, int connection)
    {
        ReconnectCause = cause;
        ReconnectAfterConnection = connection;
    }

    /// <summary>Forgets the expected reconnection. Call under the Gateway lock.</summary>
    internal void ClearReconnect() => ReconnectCause = null;
}
