using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The 5.5 s between two <c>IDENTIFY</c> (ADR 0015, amendment 15C, section 5; MP-03C): the connection of NetCord waits for the slot
/// before an <c>op 2</c> leaves, whoever sent it (another shard, a reconnection, a scenario of the same launch).
/// </summary>
public sealed class IdentifySpacingTests
{
    private static readonly Uri Gateway = new("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed");
    private static readonly byte[] Identify = Encoding.UTF8.GetBytes("""{"op":2,"d":{"token":"x","intents":1}}""");
    private static readonly TimeSpan Spacing = TimeSpan.FromSeconds(5.5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(IWebSocketConnection Connection, ScriptedWebSocketConnection Server)> ConnectionAsync(
        GatewayFixture fixture,
        int shard
    )
    {
        var server = new ScriptedWebSocketConnection();
        var provider = new CapturingWebSocketConnectionProvider(
            new ScriptedWebSocketProvider(() => server),
            new HandleCapture("bot", fixture.Runtime),
            shard
        );
        var connection = provider.CreateConnection();
        await connection.OpenAsync(Gateway, Ct);
        return (connection, server);
    }

    private static ValueTask Send(IWebSocketConnection connection) =>
        connection.SendAsync(Identify, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, Ct);

    /// <summary>The waits for a slot (not the extra waits after a late <c>IDENTIFY</c>), in order.</summary>
    private static IReadOnlyList<JsonObject> Waits(GatewayFixture fixture) =>
        [.. fixture.Journal.Of("gateway.wait").Where(w => w["cause"]!.GetValue<string>() == "identify-spacing")];

    /// <summary>Lets the continuations that are ready run: a send that did not wait would have completed by now.</summary>
    private static async Task SettleAsync()
    {
        for (var i = 0; i < 20; i++)
        {
            await Task.Delay(1, CancellationToken.None);
        }
    }

    [Theory(Timeout = 30_000)]
    [InlineData(1)] // the next shard of a Connect: NetCord starts it by itself
    [InlineData(0)] // a reconnection of the same shard after an invalid session: NetCord makes it by itself
    public async Task Send_ASecondIdentifyOfNetCord_WaitsForItsSlotBeforeItLeaves(int secondShard)
    {
        var fixture = new GatewayFixture(plannedIdentify: 5);
        var said = new List<string>();
        fixture.Runtime.Notify = said.Add;
        var (first, firstServer) = await ConnectionAsync(fixture, 0);
        var (second, secondServer) = await ConnectionAsync(fixture, secondShard);

        await Send(first);
        var pending = Send(second).AsTask();
        await SettleAsync();

        Assert.Single(firstServer.Sent);
        Assert.False(pending.IsCompleted, "the second IDENTIFY must wait for its slot");
        Assert.Empty(secondServer.Sent);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);

        fixture.Time.Advance(Spacing - TimeSpan.FromMilliseconds(1));
        await SettleAsync();
        Assert.False(pending.IsCompleted, "5.499 s is not enough");

        fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
        await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Single(secondServer.Sent);
        Assert.Equal(2, fixture.Runtime.IdentifyCount);
        var wait = Assert.Single(Waits(fixture));
        Assert.Equal("bot", wait["handle"]!.GetValue<string>());
        Assert.Equal(5500, wait["wait_ms"]!.GetValue<long>());
        Assert.Equal("[wait] 5.5 s before the IDENTIFY of bot (spacing between two IDENTIFY)", Assert.Single(said));
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_TwoIdentifyAtTheSameTime_AreSpacedFromEachOther()
    {
        var fixture = new GatewayFixture(plannedIdentify: 5);
        var (a, _) = await ConnectionAsync(fixture, 0);
        var (b, serverB) = await ConnectionAsync(fixture, 1);
        var (c, serverC) = await ConnectionAsync(fixture, 2);
        await Send(a);

        var secondTask = Send(b).AsTask();
        var thirdTask = Send(c).AsTask();
        await SettleAsync();
        fixture.Time.Advance(Spacing);
        await secondTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await SettleAsync();

        // Each caller reserved its own slot: the third one still waits a whole spacing after the second.
        Assert.False(thirdTask.IsCompleted, "the third IDENTIFY has its own slot, 5.5 s after the second");
        Assert.Single(serverB.Sent);
        Assert.Empty(serverC.Sent);

        fixture.Time.Advance(Spacing);
        await thirdTask.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Single(serverC.Sent);
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_AnIdentifyAfterTheLastOneOfAnotherScenarioOfTheSameLaunch_WaitsForTheSpacing()
    {
        // `run` creates a Gateway runtime per scenario and gives them one pacer: the last IDENTIFY of the first one still counts.
        var time = new ObservedTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var pacer = new IdentifyPacer(time);
        var firstScenario = new GatewayFixture(pacer: pacer, time: time);
        var secondScenario = new GatewayFixture(pacer: pacer, time: time);
        var (first, _) = await ConnectionAsync(firstScenario, 0);
        var (second, secondServer) = await ConnectionAsync(secondScenario, 0);
        await Send(first);

        time.Advance(TimeSpan.FromSeconds(2));
        var pending = Send(second).AsTask();
        await SettleAsync();

        Assert.False(pending.IsCompleted, "the first IDENTIFY of the second scenario waits for the last one of the first");
        Assert.Empty(secondServer.Sent);

        time.Advance(TimeSpan.FromSeconds(3.5));
        await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Single(secondServer.Sent);
        var wait = Assert.Single(Waits(secondScenario));
        Assert.Equal(3500, wait["wait_ms"]!.GetValue<long>());
        Assert.Empty(firstScenario.Journal.Of("gateway.wait"));
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_AnIdentifyWhenTheSlotIsAlreadyFree_DoesNotWait()
    {
        var fixture = new GatewayFixture();
        var (first, _) = await ConnectionAsync(fixture, 0);
        var (second, secondServer) = await ConnectionAsync(fixture, 1);
        await Send(first);
        fixture.Time.Advance(Spacing + TimeSpan.FromSeconds(1));

        await Send(second).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Single(secondServer.Sent);
        Assert.Empty(fixture.Journal.Of("gateway.wait"));
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_AFailureOfTheRunDuringTheWait_EndsItAndTheIdentifyDoesNotLeave()
    {
        var fixture = new GatewayFixture();
        var (first, _) = await ConnectionAsync(fixture, 0);
        var (second, secondServer) = await ConnectionAsync(fixture, 1);
        await Send(first);
        var pending = Send(second).AsTask();
        await SettleAsync();
        Assert.False(pending.IsCompleted);

        // The clock does not move: the failure is what wakes the wait (MP-TEST-02: a stop wakes the waits).
        fixture.Runtime.Fail("a guild outside the whitelist");

        await Assert.ThrowsAsync<ProbeAbortException>(async () =>
            await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)
        );
        Assert.Empty(secondServer.Sent);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
    }

    [Fact(Timeout = 30_000)]
    public async Task Send_AnIdentifyOnARunThatAlreadyFailed_IsRefusedAtOnceWithoutWaiting()
    {
        var fixture = new GatewayFixture(plannedIdentify: 5);
        var (first, _) = await ConnectionAsync(fixture, 0);
        var (second, secondServer) = await ConnectionAsync(fixture, 1);
        await Send(first);
        fixture.Runtime.Fail("a guild outside the whitelist");

        // The clock never moves: a wait would never end.
        await Assert.ThrowsAsync<ProbeAbortException>(async () =>
            await Send(second).AsTask().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)
        );

        Assert.Empty(secondServer.Sent);
        Assert.Empty(fixture.Journal.Of("gateway.wait"));
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
    }

    [Fact(Timeout = 30_000)]
    public async Task Wait_Cancelled_GivesItsSlotBack_SoTheNextOneDoesNotWaitOneMoreSpacing()
    {
        var fixture = new GatewayFixture();
        var token = TestContext.Current.CancellationToken;
        await fixture.Runtime.WaitIdentifySpacingAsync("a", token);
        Assert.True(fixture.Runtime.CountIdentify());

        // NetCord cancels the token of a connection it drops (a reconnection): the slot that wait reserved is released.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cancelled = fixture.Runtime.WaitIdentifySpacingAsync("b", cancel.Token);
        await SettleAsync();
        Assert.False(cancelled.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await cancelled.WaitAsync(TimeSpan.FromSeconds(10), token));

        var next = fixture.Runtime.WaitIdentifySpacingAsync("c", token);
        await SettleAsync();
        fixture.Time.Advance(Spacing);
        await next.WaitAsync(TimeSpan.FromSeconds(10), token);

        // Without the release the slot of "b" would still be reserved and "c" would wait 11 s.
        var waits = fixture
            .Journal.Of("gateway.wait")
            .Select(w => (w["handle"]!.GetValue<string>(), w["wait_ms"]!.GetValue<long>()))
            .ToList();
        Assert.Equal([("b", 5500L), ("c", 5500L)], waits);
    }

    [Fact(Timeout = 30_000)]
    public async Task Wait_WhenThePreviousIdentifyLeftLate_WaitsWhatIsStillMissing()
    {
        var fixture = new GatewayFixture();
        var token = TestContext.Current.CancellationToken;

        // t = 0: "x" is claimed at once. "a" reserves the slot at 5.5 s and "b" the one at 11 s.
        await fixture.Runtime.WaitIdentifySpacingAsync("x", token);
        Assert.True(fixture.Runtime.CountIdentify());
        var a = fixture.Runtime.WaitIdentifySpacingAsync("a", token);
        var b = fixture.Runtime.WaitIdentifySpacingAsync("b", token);

        // The clock jumps to 8 s: the timer of "a" fired 2.5 s late, so "a" is claimed at 8 s. The test waits for it, so that the next advance
        // cannot overtake the claim.
        fixture.Time.Advance(TimeSpan.FromSeconds(8));
        await a.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.True(fixture.Runtime.CountIdentify());

        // t = 11 s: the slot of "b" opens, but "a" left 3 s before: 2.5 s are missing. The test waits for "b" to wait for them: the entry of
        // the journal is written before the delay is armed, and an advance between the two would be lost.
        fixture.Time.Advance(TimeSpan.FromSeconds(3));
        await fixture.Time.ArmedAsync(TimeSpan.FromSeconds(2.5));
        Assert.False(b.IsCompleted, "the gap to the IDENTIFY of a, which left late, is only 3 s");

        fixture.Time.Advance(TimeSpan.FromSeconds(2.4));
        await SettleAsync();
        Assert.False(b.IsCompleted, "5.4 s after the IDENTIFY of a is not enough");

        fixture.Time.Advance(TimeSpan.FromSeconds(0.1));
        await b.WaitAsync(TimeSpan.FromSeconds(10), token);

        var late = Assert.Single(fixture.Journal.Of("gateway.wait"), w => w["cause"]!.GetValue<string>() == "identify-spacing-late");
        Assert.Equal(2500, late["wait_ms"]!.GetValue<long>());
        Assert.Equal("b", late["handle"]!.GetValue<string>());
    }

    [Fact]
    public void Pacer_TryClaim_ChecksAndRecordsInOneStep_AndAnUnclaimGivesTheSlotBack()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var pacer = new IdentifyPacer(time);

        Assert.Equal(TimeSpan.Zero, pacer.TryClaim(Spacing));
        pacer.Confirm();

        // The second claim sees the first one at once and records nothing: it owes the whole spacing.
        Assert.Equal(Spacing, pacer.TryClaim(Spacing));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(TimeSpan.FromSeconds(3.5), pacer.TryClaim(Spacing));
        time.Advance(TimeSpan.FromSeconds(3.5));

        // Claimed, then refused by the budget: given back, the next one is not held up by an IDENTIFY that never left.
        Assert.Equal(TimeSpan.Zero, pacer.TryClaim(Spacing));
        pacer.Unclaim();
        Assert.Equal(TimeSpan.Zero, pacer.TryClaim(Spacing));
        pacer.Confirm();
        pacer.Unclaim();
        Assert.Equal(Spacing, pacer.TryClaim(Spacing));
    }

    [Fact(Timeout = 30_000)]
    public async Task Wait_ASmallComplement_IsWaitedButNotJournaled()
    {
        var fixture = new GatewayFixture();
        var token = TestContext.Current.CancellationToken;
        await fixture.Runtime.WaitIdentifySpacingAsync("x", token);
        Assert.True(fixture.Runtime.CountIdentify());
        var a = fixture.Runtime.WaitIdentifySpacingAsync("a", token);
        var b = fixture.Runtime.WaitIdentifySpacingAsync("b", token);

        // "a" wakes 0.5 ms late (clock at 5.5005 s), so "b" (slot at 11 s) owes 0.5 ms more than 11 s after "x": it is claimed late by less than 1 ms.
        fixture.Time.Advance(TimeSpan.FromSeconds(5.5) + TimeSpan.FromMilliseconds(0.5));
        await a.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.True(fixture.Runtime.CountIdentify());
        fixture.Time.Advance(TimeSpan.FromSeconds(5.5) - TimeSpan.FromMilliseconds(0.5));

        // The 0.5 ms are waited on a timer of 1 ms. A delay of 0.5 ms ends at once: "b" then claimed again in a loop until the clock moved,
        // on a thread of the pool, or on the very thread that was to move it (MP-TEST-03).
        try
        {
            await fixture.Time.ArmedAsync(TimeSpan.FromMilliseconds(1));
            Assert.False(b.IsCompleted, "the 0.5 ms that are missing are still waited");
        }
        finally
        {
            fixture.Time.Advance(TimeSpan.FromMilliseconds(1));
        }

        await b.WaitAsync(TimeSpan.FromSeconds(10), token);

        Assert.DoesNotContain(fixture.Journal.Of("gateway.wait"), w => w["cause"]!.GetValue<string>() == "identify-spacing-late");
    }

    [Fact(Timeout = 30_000)]
    public async Task Connect_TwoShards_TheSecondIdentifyLeavesFiveAndAHalfSecondsAfterTheFirst()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient(null);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds, shards: 2);
            s.Step("A.connect", "two shards").Connect(bot);
        });

        // The clock moves once, so the stamps of the journal are exact (a free-running clock moved between the claim of an IDENTIFY and its
        // stamp, MP-TEST-07). Each shard sends from its own thread, so two things must have happened first: the wait of the second is armed, and
        // the IDENTIFY of the first is in the journal. The armed timer alone does not say the first one, which reserved its slot before, is
        // done: an advance would then stamp it with the second (a gap of 0), or let the second claim before it (a wait nobody advances).
        var run = fixture.Runner().RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        await fixture.Time.ArmedAsync(Spacing);
        await TestWait.UntilAsync(() => fixture.Journal.Of("gateway.frame").Any(f => f["op"]?.GetValue<int>() == 2));
        fixture.Time.Advance(Spacing);
        var outcome = await run.WaitAsync(TestWait.Guard, TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed);
        var wait = Assert.Single(Waits(fixture));
        Assert.Equal(5500, wait["wait_ms"]!.GetValue<long>());
        var identifies = fixture
            .Journal.Of("gateway.frame")
            .Where(f => f["op"]!.GetValue<int>() == 2)
            .Select(f => DateTimeOffset.Parse(f["at"]!.GetValue<string>(), CultureInfo.InvariantCulture))
            .ToList();
        Assert.Equal(2, identifies.Count);
        Assert.Equal(Spacing, identifies[1] - identifies[0]);
    }
}
