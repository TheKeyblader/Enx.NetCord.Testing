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

    private static ObservedTimeProvider Observed() => new(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero));

    /// <summary>MP-TEST-12: by steps of 250 ms alone, a virtual day outlasts the real guard whatever a pause costs.</summary>
    [Fact]
    public async Task CompleteRealAsync_ALongDelay_IsReachedWithoutGoingThroughEveryStep()
    {
        var time = Observed();
        var started = time.GetUtcNow();

        async Task<TimeSpan> RunAsync()
        {
            await Task.Delay(TimeSpan.FromDays(1), time);
            return time.GetUtcNow() - started;
        }

        // A few steps may pass before the continuation reads the clock, on a loaded machine.
        Assert.InRange(await time.CompleteRealAsync(RunAsync()), TimeSpan.FromDays(1), TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task CompleteRealAsync_SeveralTimers_StopsAtEachOfThem()
    {
        var time = Observed();
        var started = time.GetUtcNow();
        var beats = new List<TimeSpan>();
        using var heartbeat = time.CreateTimer(
            _ => beats.Add(time.GetUtcNow() - started),
            null,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1)
        );

        async Task<bool> RunAsync()
        {
            await Task.Delay(TimeSpan.FromMinutes(5.5), time);
            return true;
        }

        await time.CompleteRealAsync(RunAsync());

        Assert.Equal(5, beats.Count);
        Assert.All(beats, (beat, i) => Assert.InRange(beat - TimeSpan.FromMinutes(i + 1), TimeSpan.Zero, TimeSpan.FromMilliseconds(250)));
    }

    [Fact]
    public async Task CompleteRealAsync_WorkThatUsesTheClock_IsNotOvertakenByAFarTimeout()
    {
        var time = Observed();

        async Task<bool> RunAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromHours(1), time);
            var started = Stopwatch.GetTimestamp();
            await Task.Run(() =>
            {
                // As a tool that writes its journal: longer than the silence after which it is taken to wait, but never silent.
                while (Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(500))
                {
                    _ = time.GetUtcNow();
                    Thread.SpinWait(1_000);
                }
            });
            return timeout.IsCancellationRequested;
        }

        Assert.False(await time.CompleteRealAsync(RunAsync()), "a timeout around work in progress must not expire");
    }

    [Fact]
    public async Task ObservedTimeProvider_UntilNextTimer_FollowsTheTimersThatAreStillArmed()
    {
        var time = Observed();
        Assert.Null(time.UntilNextTimer);

        var far = time.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);
        var near = time.CreateTimer(_ => { }, null, TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        Assert.Equal(TimeSpan.FromMinutes(1), time.UntilNextTimer);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(9), time.UntilNextTimer);

        near.Change(TimeSpan.FromMinutes(2), Timeout.InfiniteTimeSpan);
        Assert.Equal(TimeSpan.FromMinutes(2), time.UntilNextTimer);

        await near.DisposeAsync();
        await far.DisposeAsync();
        Assert.Null(time.UntilNextTimer);
    }
}
