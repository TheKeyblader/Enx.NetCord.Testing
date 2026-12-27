using System.Diagnostics;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class VirtualTimeTests
{
    // Real CPU work, as a first regular expression on a loaded machine: nothing the virtual clock can end.
    private static Task Work() =>
        Task.Run(() =>
        {
            var started = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(500))
            {
                Thread.SpinWait(1_000);
            }
        });

    [Fact]
    public async Task DelayClock_WorkThatTakesRealTime_IsAwaitedAndOnlyTheDelayMovesTheClock()
    {
        var time = new DelayClock();
        var started = time.GetUtcNow();

        async Task<bool> RunAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30), time);
            await Work();
            var expired = timeout.IsCancellationRequested;
            await Task.Delay(TimeSpan.FromMinutes(15), time);
            await Work();
            return expired;
        }

        var expired = await time.CompleteAsync(RunAsync());

        Assert.False(expired, "a timeout around real work must not expire");
        Assert.Equal(TimeSpan.FromMinutes(15), time.GetUtcNow() - started);
    }
}
