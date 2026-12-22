using NetCord.Gateway.ReconnectStrategies;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The reconnect strategy of the fake's clients (ADR 0009, § 4): one attempt, with no delay. <c>Task.Delay(TimeSpan.Zero)</c>
/// is already completed, so NetCord reconnects without waiting; a single attempt stops it from looping when the fake is closed.
/// </summary>
/// <remarks>
/// It also tells the fake when NetCord is done reconnecting: <c>WebSocketClient.ResumeAsync</c> enumerates the delays in a <c>foreach</c>, so the
/// enumerator is disposed on every way out (connected, failed, client closed meanwhile). Without it, a client closed while NetCord handles a
/// disconnection would leave the barrier waiting for a reconnection that never comes.
/// </remarks>
/// <param name="provider">The provider of the client that uses the strategy, or <see langword="null"/> to tell nothing.</param>
internal sealed class ImmediateReconnectStrategy(FakeWebSocketConnectionProvider? provider = null) : IReconnectStrategy
{
    /// <summary>Gets the delays before each attempt: a single zero.</summary>
    /// <returns>One <see cref="TimeSpan.Zero"/>.</returns>
    public IEnumerable<TimeSpan> GetDelays()
    {
        var expected = provider?.BeginReconnect();
        try
        {
            yield return TimeSpan.Zero;
        }
        finally
        {
            if (expected is not null)
            {
                provider!.EndReconnect(expected);
            }
        }
    }
}
