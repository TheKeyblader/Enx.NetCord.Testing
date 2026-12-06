using Enx.NetCord.Testing.Probe.Gateways;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The waits on a capture (<c>READY</c>, <c>GUILD_CREATE</c>, end of the connections) never sleep on a change they already missed.
/// A run on a virtual clock that does not move waits for ever when one is missed (MP-TEST-02).
/// </summary>
public sealed class GatewayWaitTests
{
    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AChangeThatLandsRightAfterTheFirstCheck_IsNotMissed()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var checks = 0;

        // The server answers while the condition is being evaluated: the change comes after the check of this round, before the wait.
        // The virtual clock never moves, so only the change can end the wait.
        var holds = await capture.WaitUntilAsync(
            () =>
            {
                if (checks++ == 0)
                {
                    capture.OnClose(1, 0, 1000, null, "client");
                    return false;
                }

                return capture.Closes > 0;
            },
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(holds);
        Assert.Equal(2, checks);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AConditionThatNeverHolds_ReturnsFalseWhenTheClockOfTheRunReachesTheTimeout()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);

        var holds = await fixture.Time.CompleteRealAsync(capture.WaitUntilAsync(() => false, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        Assert.False(holds);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AConditionThatThrows_StopsTheWait()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);

        await Assert.ThrowsAsync<InvalidOperationException>(() => capture.WaitUntilAsync(
            () => throw new InvalidOperationException("stop"),
            TimeSpan.FromSeconds(30),
            TestContext.Current.CancellationToken));
    }
}
