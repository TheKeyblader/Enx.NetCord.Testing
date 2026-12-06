using System.Globalization;
using System.Text;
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

    private static async Task<(IWebSocketConnection Connection, ScriptedWebSocketConnection Server)> ConnectionAsync(GatewayFixture fixture, int shard)
    {
        var server = new ScriptedWebSocketConnection();
        var provider = new CapturingWebSocketConnectionProvider(new ScriptedWebSocketProvider(() => server), new HandleCapture("bot", fixture.Runtime), shard);
        var connection = provider.CreateConnection();
        await connection.OpenAsync(Gateway, Ct);
        return (connection, server);
    }

    private static ValueTask Send(IWebSocketConnection connection) =>
        connection.SendAsync(Identify, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, Ct);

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
        var wait = Assert.Single(fixture.Journal.Of("gateway.wait"));
        Assert.Equal("identify-spacing", wait["cause"]!.GetValue<string>());
        Assert.Equal("bot", wait["handle"]!.GetValue<string>());
        Assert.Equal(5500, wait["wait_ms"]!.GetValue<long>());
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
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        var pacer = new IdentifyPacer();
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
        var wait = Assert.Single(secondScenario.Journal.Of("gateway.wait"));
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

        await Assert.ThrowsAsync<ProbeAbortException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Empty(secondServer.Sent);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
    }

    [Fact]
    public async Task Connect_TwoShards_TheSecondIdentifyLeavesFiveAndAHalfSecondsAfterTheFirst()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient(null);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds, shards: 2);
            s.Step("A.connect", "two shards").Connect(bot);
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.True(outcome.Completed);
        var wait = Assert.Single(fixture.Journal.Of("gateway.wait"));
        Assert.Equal(5500, wait["wait_ms"]!.GetValue<long>());
        var identifies = fixture.Journal.Of("gateway.frame")
            .Where(f => f["op"]!.GetValue<int>() == 2)
            .Select(f => DateTimeOffset.Parse(f["at"]!.GetValue<string>(), CultureInfo.InvariantCulture))
            .ToList();
        Assert.Equal(2, identifies.Count);
        Assert.True(identifies[1] - identifies[0] >= Spacing - TimeSpan.FromMilliseconds(250), "the shards are about 5.5 s apart");
    }
}
