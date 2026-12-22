using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The WebSocket provider of one client, or of one shard of a sharded client (ADR 0009, § 1): each call to
/// <see cref="CreateConnection"/> returns a new single-use <see cref="FakeWebSocketConnection"/> attached to the fake.
/// </summary>
/// <remarks>
/// It also remembers, under the Gateway lock, that NetCord is expected to reconnect after a close or a Reconnect (opcode 7) the fake
/// sent (condition 5 of the barrier, ADR 0009, § 7), until a later connection of this provider is bound to a session, or until NetCord
/// gives up (<see cref="BeginReconnect"/>, <see cref="EndReconnect"/>).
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

    /// <summary>Gets the reconnection NetCord owes, or <see langword="null"/> when none is due; read under the Gateway lock.</summary>
    internal ExpectedReconnect? ExpectedReconnect { get; private set; }

    /// <summary>Creates a new connection to the fake.</summary>
    /// <returns>A new, unopened connection.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IWebSocketConnection CreateConnection() => _server.CreateConnection(this);

    /// <summary>Records that NetCord will reconnect after a close or a Reconnect. Call under the Gateway lock.</summary>
    /// <param name="cause">What makes it reconnect, for the diagnostics.</param>
    /// <param name="connection">The connection number.</param>
    internal void ExpectReconnect(string cause, int connection) => ExpectedReconnect = new(cause, connection);

    /// <summary>Forgets the expected reconnection. Call under the Gateway lock.</summary>
    internal void ClearReconnect() => ExpectedReconnect = null;

    /// <summary>Tells the fake that NetCord starts to reconnect. Takes the Gateway lock.</summary>
    /// <returns>The reconnection the attempt answers, to give to <see cref="EndReconnect"/>; <see langword="null"/> when none is due.</returns>
    internal ExpectedReconnect? BeginReconnect() => _server.BeginReconnect(this);

    /// <summary>Tells the fake that NetCord stops trying to reconnect, whether it succeeded or not. Takes the Gateway lock.</summary>
    /// <param name="expected">The result of <see cref="BeginReconnect"/>.</param>
    internal void EndReconnect(ExpectedReconnect expected) => _server.EndReconnect(this, expected);
}

/// <summary>A reconnection NetCord owes after a close or a Reconnect of the fake. Compared by instance: each cause makes a new one.</summary>
/// <param name="cause">What makes it reconnect, for the diagnostics, such as <c>the close 4000 Unknown error</c>.</param>
/// <param name="afterConnection">The number of the connection that received that close or that Reconnect.</param>
internal sealed class ExpectedReconnect(string cause, int afterConnection)
{
    /// <summary>Gets what makes the client reconnect.</summary>
    public string Cause { get; } = cause;

    /// <summary>Gets the number of the connection that received the close or the Reconnect.</summary>
    public int AfterConnection { get; } = afterConnection;

    /// <summary>
    /// Gets or sets the connection NetCord opened before it stopped trying, not bound to a session yet: when the client leaves it, no other will
    /// come. <see langword="null"/> while NetCord may still open one. Under the Gateway lock.
    /// </summary>
    public FakeWebSocketConnection? LastAttempt { get; set; }
}
