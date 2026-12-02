using NetCord.Gateway.ReconnectStrategies;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The reconnect strategy of the fake's clients (ADR 0009, § 4): one attempt, with no delay. <c>Task.Delay(TimeSpan.Zero)</c>
/// is already completed, so NetCord reconnects without waiting; a single attempt stops it from looping when the fake is closed.
/// </summary>
internal sealed class ImmediateReconnectStrategy : IReconnectStrategy
{
    /// <summary>Gets the delays before each attempt: a single zero.</summary>
    /// <returns>One <see cref="TimeSpan.Zero"/>.</returns>
    public IEnumerable<TimeSpan> GetDelays()
    {
        yield return TimeSpan.Zero;
    }
}
