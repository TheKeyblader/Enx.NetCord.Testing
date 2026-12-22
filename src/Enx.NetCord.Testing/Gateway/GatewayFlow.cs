namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The mark of the frame a flow of execution handles (ADR 0009, amendment 09D). NetCord reads a frame and runs its handlers in one flow: a value
/// set by <see cref="FakeWebSocketConnection.ReceiveAsync"/> follows the handlers, across their suspensions, down to the log of their failure.
/// </summary>
internal static class GatewayFlow
{
    private static readonly AsyncLocal<GatewayFlowMark?> CurrentMark = new();

    /// <summary>Gets the mark of the current flow, or <see langword="null"/> outside the flow of a frame of any fake.</summary>
    public static GatewayFlowMark? Current => CurrentMark.Value;

    /// <summary>
    /// Marks the current flow for the next frame of a connection; the mark of the previous frame stays with the handlers it started. Only for a
    /// caller that is not an <c>async</c> method: the value set in one is undone when it returns.
    /// </summary>
    /// <param name="connection">The connection that is read.</param>
    /// <returns>The new mark, still empty.</returns>
    public static GatewayFlowMark Begin(FakeWebSocketConnection connection)
    {
        var mark = new GatewayFlowMark(connection);
        CurrentMark.Value = mark;
        return mark;
    }
}

/// <summary>
/// What the current flow handles: filled once, under the Gateway lock, when the read that carries it returns the end of a text frame; read without
/// the lock afterwards, from the flow that read returned to.
/// </summary>
/// <param name="connection">The connection that is read.</param>
internal sealed class GatewayFlowMark(FakeWebSocketConnection connection)
{
    /// <summary>Gets the connection the frame was read from.</summary>
    public FakeWebSocketConnection Connection { get; } = connection;

    /// <summary>Gets the order of the session the frame was dispatched to, or <see langword="null"/> when it delivers no interaction.</summary>
    public long? SessionNumber { get; private set; }

    /// <summary>Gets the interaction the frame delivers, or <see langword="null"/>.</summary>
    public ulong? InteractionId { get; private set; }

    /// <summary>Copies the origin of a frame. Never read from the connection: it has no session any more once a close is queued behind the frame.</summary>
    /// <param name="frame">The frame whose last fragment is returned.</param>
    public void Fill(GatewayFrame frame)
    {
        SessionNumber = frame.SessionNumber;
        InteractionId = frame.InteractionId;
    }
}
