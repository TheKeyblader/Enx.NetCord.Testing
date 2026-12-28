using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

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
            TestContext.Current.CancellationToken
        );

        Assert.True(holds);
        Assert.Equal(2, checks);
    }

    /// <summary>
    /// Parks a wait whose condition throws once the run has failed, then runs <paramref name="cause"/>. The clock of the run never moves:
    /// only a wake-up by the failure can end the wait (before the fix it ended at the timeout, 30 s in a real run).
    /// </summary>
    private static async Task AssertTheFailureWakesTheWaitAsync(
        GatewayFixture fixture,
        HandleCapture capture,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task> cause
    )
    {
        var evaluated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = capture.WaitUntilAsync(
            () =>
            {
                evaluated.TrySetResult();
                fixture.Runtime.ThrowIfFailed();
                return false;
            },
            TimeSpan.FromSeconds(30),
            cancellationToken
        );
        await evaluated.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        await cause(cancellationToken);

        await Assert.ThrowsAsync<ProbeAbortException>(() => wait.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken));
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AFailureOfTheRun_WakesTheWaitAtOnce()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);

        await AssertTheFailureWakesTheWaitAsync(fixture, capture, TestContext.Current.CancellationToken, _ =>
        {
            fixture.Runtime.Fail("a guard stopped the run");
            return Task.CompletedTask;
        });
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AnIdentifyTheBudgetRefuses_WakesTheWaitAtOnce()
    {
        var fixture = new GatewayFixture(plannedIdentify: 0, slack: 0);
        var capture = new HandleCapture("bot", fixture.Runtime);

        await AssertTheFailureWakesTheWaitAsync(fixture, capture, TestContext.Current.CancellationToken, _ =>
        {
            capture.OnFrame(1, 0, "out", """{"op":2,"d":{"token":"placeholder","intents":1,"shard":[0,1]}}""");
            return Task.CompletedTask;
        });
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AHostThatTheGuardRefusesOnAConnection_WakesTheWaitAtOnce()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var provider = new CapturingWebSocketConnectionProvider(
            new ScriptedWebSocketProvider(() => new ScriptedWebSocketConnection()),
            capture,
            0
        );

        await AssertTheFailureWakesTheWaitAsync(fixture, capture, TestContext.Current.CancellationToken, async cancellationToken =>
        {
            var connection = provider.CreateConnection();
            await Assert.ThrowsAsync<ProbeGuardException>(async () =>
                await connection.OpenAsync(new Uri("wss://not-discord.example/?v=10"), cancellationToken)
            );
        });
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AConditionThatNeverHolds_ReturnsFalseWhenTheClockOfTheRunReachesTheTimeout()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);

        var holds = await fixture.Time.CompleteRealAsync(
            capture.WaitUntilAsync(() => false, TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)
        );

        Assert.False(holds);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AChangeThatLandsAsTheTimeoutExpires_IsStillSeen()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var checks = 0;

        // The first check saw nothing, then the change and the end of the timeout both land before the wait looks at the clock again.
        var holds = await capture.WaitUntilAsync(
            () =>
            {
                if (checks++ == 0)
                {
                    capture.OnClose(1, 0, 1000, null, "client");
                    fixture.Time.Advance(TimeSpan.FromSeconds(6));
                    return false;
                }

                return capture.Closes > 0;
            },
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken
        );

        Assert.True(holds);
    }

    /// <summary>A window never closes on a list of frames older than the instant that closes it.</summary>
    [Fact(Timeout = 30_000)]
    public async Task CollectWindowAsync_AFrameThatArrivesAsTheClockIsRead_IsInTheWindow()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var expectation = new DispatchExpectation();
        var reads = 0;

        // The first read of the clock is the start of the window, the second the first look at it. A frame arrives there, then the thread is
        // held for longer than the silence that closes a window.
        fixture.Time.OnTimestamp = () =>
        {
            if (++reads == 2)
            {
                capture.OnFrame(1, 0, "in", Wire.Dispatch("MESSAGE_CREATE", 2, "{}"));
                fixture.Time.Advance(expectation.Quiet + TimeSpan.FromSeconds(1));
            }
        };

        var window = fixture.Session.CollectWindowAsync(capture, capture.Mark(), expectation, [], TestContext.Current.CancellationToken);

        Assert.False(window.IsCompleted, "the window closed on frames read before the clock");
        await fixture.Time.ArmedAsync(expectation.Quiet);
        fixture.Time.Advance(expectation.Quiet);
        var frames = await window.WaitAsync(TestWait.Guard, TestContext.Current.CancellationToken);
        Assert.Equal("MESSAGE_CREATE", Assert.Single(frames).Frame.Type);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_ATimeoutUnderAMillisecond_IsWaitedOnATimer_NotSpunOn()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var checks = 0;

        // The clock does not move: a wait that ends at once would evaluate the condition again and again.
        var wait = capture.WaitUntilAsync(
            () => ++checks > 100 ? throw new InvalidOperationException("the wait spins") : false,
            TimeSpan.FromMilliseconds(0.5),
            TestContext.Current.CancellationToken
        );
        Assert.False(wait.IsFaulted, "the wait spins");
        await fixture.Time.ArmedAsync(TimeSpan.FromMilliseconds(1));
        fixture.Time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.False(await wait.WaitAsync(TestWait.Guard, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The clock of a test must not move between the end of the spacing of an <c>IDENTIFY</c> and its send, however late the thread
    /// that sends it: it would go straight to the end of the wait for <c>READY</c>, and the handle would never be connected
    /// (MP-TEST-14). The clock moves only while the scripted world is settled, so the world is read where that late thread would be.
    /// </summary>
    [Fact(Timeout = 30_000)]
    public async Task RunAsync_AtTheClaimOfAnIdentifyAfterItsSpacing_TheClockIsHeld()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient();
        var claims = 0;
        bool? settled = null;

        // The pacer reads the clock once per claim. The first IDENTIFY of the run does not wait: the second claim follows the spacing.
        fixture.Time.OnTimestamp = () =>
        {
            if (Environment.StackTrace.Contains(nameof(IdentifyPacer.TryClaim)) && Interlocked.Increment(ref claims) == 2)
            {
                settled = fixture.Transports.World.Settled;
            }
        };
        var plan = GatewayFixture.Plan(scenario =>
        {
            var two = scenario.Gateway("two", GatewayIntents.GuildMessages, shards: 2);
            scenario.Step("1", "connect two shards").Connect(two);
        });

        var run = fixture.Runner().RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        await fixture.Time.CompleteRealAsync(run, fixture.Transports.World);

        Assert.Equal(1, fixture.Time.Armed(TimeSpan.FromSeconds(5.5)));
        Assert.Equal(2, claims);
        Assert.False(settled, "the virtual clock could move while the send after the spacing was still to be made");
        // The first connection of a run also says that compress=uncompressed was accepted: READY of both shards arrived.
        Assert.Equal("match", fixture.Verdicts()["1"]);
    }

    [Fact(Timeout = 30_000)]
    public async Task WaitUntilAsync_AConditionThatThrows_StopsTheWait()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            capture.WaitUntilAsync(
                () => throw new InvalidOperationException("stop"),
                TimeSpan.FromSeconds(30),
                TestContext.Current.CancellationToken
            )
        );
    }
}
