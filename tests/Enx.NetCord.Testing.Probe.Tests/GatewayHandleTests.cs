using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The NetCord route: <c>Connect</c>, <c>Disconnect</c>, the windows of dispatches and what the run does with the connection.</summary>
public sealed class GatewayHandleTests
{
    /// <summary>A client that keeps itself, so that a REST script can make the server say something.</summary>
    private static (GatewayFixture Fixture, Func<ScriptedGatewayClient> Client) Fixture(
        Action<ScriptedWebSocketConnection, int>? afterReady = null,
        params string[] guilds
    )
    {
        var fixture = new GatewayFixture();
        ScriptedGatewayClient? created = null;
        var inner = fixture.ScriptedClient(afterReady, guilds);
        fixture.Transports.Client = (spec, capture) => created = (ScriptedGatewayClient)inner(spec, capture);
        return (fixture, () => created ?? throw new InvalidOperationException("no client yet"));
    }

    private static ProbeRestResponse NoContent() => Replies.Empty(204);

    [Fact]
    public async Task Connect_ReadyAndTheGuilds_IsAMatchAndChecksTheCompressionOnce()
    {
        var (fixture, _) = Fixture(null, Ids.G1);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("9.disconnect", "close").Disconnect(bot);
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.True(outcome.Completed);
        var spec = Assert.Single(fixture.Transports.Specs);
        Assert.Equal(GatewayIntents.Guilds, spec.Intents);
        Assert.Equal(1, spec.Shards);
        Assert.Equal(GatewayCompressionMode.Uncompressed, spec.Compression);
        Assert.Equal("match", fixture.Verdicts()["0.connect"]);
        var compression = Assert.Single(fixture.Expectations("0.connect"));
        Assert.Equal("gateway.compression", compression["subject"]!.GetValue<string>());
        Assert.Contains("HELLO then READY", compression["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("observed", fixture.Verdicts()["9.disconnect"]);
        Assert.Equal(1, fixture.Journal.Of("run.end").Single()["identify"]!.GetValue<int>());
    }

    [Fact]
    public async Task Connect_TheCompressionIsOnlyCheckedByTheFirstConnectionOfTheRun()
    {
        var (fixture, _) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var first = s.Gateway("A", GatewayIntents.Guilds);
            var second = s.Gateway("B", GatewayIntents.Guilds);
            s.Step("A.connect", "first").Connect(first);
            s.Step("A.disconnect", "first").Disconnect(first);
            s.Step("B.connect", "second").Connect(second);
            s.Step("B.disconnect", "second").Disconnect(second);
        });

        await fixture.RunAsync(plan);

        Assert.Single(fixture.Journal.Of("expectation"), e => e["subject"]!.GetValue<string>() == "gateway.compression");
        Assert.Equal("observed", fixture.Verdicts()["B.connect"]);
    }

    [Fact]
    public async Task Window_TheDispatchesOfAPinInOrder_AreAMatchWithTheirObservation()
    {
        var (fixture, client) = Fixture(null, Ids.G1);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
            var channel = s.TempTextChannel(s.Guild("G1"), "ur017");
            var message = s.TempMessage(channel, "m");
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1.a", "pin")
                .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{message}")
                .Expect(Expect.Status(204))
                .ExpectDispatches(bot, w =>
                    w.Scope(channel)
                        .InOrder(
                            Dispatch.Named("MESSAGE_UPDATE").Where("pinned", Json.Is(true)),
                            Dispatch.Named("CHANNEL_PINS_UPDATE").Observing("last_pin_timestamp"),
                            Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(6))
                        )
                );
        });
        var created = false;

        await fixture.RunAsync(plan, request =>
        {
            if (request.Method == HttpMethod.Post && request.Path == $"/guilds/{Ids.G1}/channels")
            {
                return Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""");
            }

            if (request.Method == HttpMethod.Post)
            {
                return Replies.Json(200, """{"id":"600000000000000001"}""");
            }

            if (request.Method == HttpMethod.Put && !created)
            {
                created = true;
                var server = client().Servers[0];
                server.Push(Wire.Dispatch("MESSAGE_UPDATE", 3, $$"""{"id":"1","channel_id":"{{Ids.TempChannel}}","pinned":true}"""));
                server.Push(
                    Wire.Dispatch(
                        "CHANNEL_PINS_UPDATE",
                        4,
                        $$"""{"channel_id":"{{Ids.TempChannel}}","last_pin_timestamp":"2026-12-06T10:00:00+00:00"}"""
                    )
                );
                server.Push(Wire.Dispatch("MESSAGE_CREATE", 5, $$"""{"id":"2","channel_id":"{{Ids.TempChannel}}","type":6}"""));
            }

            return request.Method == HttpMethod.Delete ? Replies.Json(200, "{}") : NoContent();
        });

        Assert.Equal("match", fixture.Verdicts()["1.a"]);
        var window = fixture.Expectations("1.a").Single(e => e["subject"]!.GetValue<string>() == "gateway");
        Assert.Equal("match", window["verdict"]!.GetValue<string>());
        Assert.Equal("MESSAGE_UPDATE, CHANNEL_PINS_UPDATE, MESSAGE_CREATE", window["observed_text"]!.GetValue<string>());
        Assert.Equal(3, window["evidence"]!.AsArray().Count);
        var observation = Assert.Single(fixture.Journal.Of("observation"), o => o["step"]!.GetValue<string>() == "1.a");
        Assert.Equal("CHANNEL_PINS_UPDATE.last_pin_timestamp", observation["name"]!.GetValue<string>());
        Assert.Equal("2026-12-06T10:00:00+00:00", observation["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Window_AnOrderThatIsNotTheExpectedOne_IsAMismatchThatNamesTheAlternative()
    {
        var (fixture, client) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "do")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing")
                .ExpectDispatches(bot, w =>
                    w.InOrder(Dispatch.Named("A"), Dispatch.Named("B"))
                        .Or("B first", other => other.InOrder(Dispatch.Named("B"), Dispatch.Named("A")))
                );
        });

        await fixture.RunAsync(plan, _ =>
        {
            var server = client().Servers[0];
            server.Push(Wire.Dispatch("B", 3, "{}"));
            server.Push(Wire.Dispatch("A", 4, "{}"));
            return NoContent();
        });

        Assert.Equal("mismatch", fixture.Verdicts()["1"]);
        var window = fixture.Expectations("1").Single(e => e["subject"]!.GetValue<string>() == "gateway");
        Assert.Equal("B first", window["alternative"]!.GetValue<string>());
        Assert.Equal("B, A", window["observed_text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Window_ADispatchThatMustNotArrive_IsAMismatchNamingIt_AndSilenceIsAMatch()
    {
        var (fixture, client) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1.a", "quiet")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing")
                .ExpectDispatches(bot, w => w.Never("CHANNEL_PINS_UPDATE"));
            s.Step("1.b", "noisy")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/pins")
                .ExpectDispatches(bot, w => w.Never("CHANNEL_PINS_UPDATE"));
        });

        await fixture.RunAsync(plan, request =>
        {
            if (request.Step == "1.b")
            {
                client().Servers[0].Push(Wire.Dispatch("CHANNEL_PINS_UPDATE", 3, "{}"));
            }

            return NoContent();
        });

        Assert.Equal("match", fixture.Verdicts()["1.a"]);
        Assert.Equal("mismatch", fixture.Verdicts()["1.b"]);
        Assert.Contains("must not be", fixture.Expectations("1.b").Last()["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Window_TheScopeKeepsTheDispatchesOfItsChannelsAndGuilds()
    {
        var (fixture, client) = Fixture(null, Ids.G1);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "do")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing")
                .ExpectDispatches(bot, w => w.Scope(s.Channel("CH1")).InOrder(Dispatch.Named("X")).Never("Y"));
        });

        await fixture.RunAsync(plan, _ =>
        {
            var server = client().Servers[0];
            server.Push(Wire.Dispatch("Y", 3, $$"""{"channel_id":"{{Ids.CH2}}"}"""));
            server.Push(Wire.Dispatch("X", 4, $$"""{"channel_id":"{{Ids.CH1}}"}"""));
            return NoContent();
        });

        Assert.Equal("match", fixture.Verdicts()["1"]);
        Assert.Equal(
            "X",
            fixture.Expectations("1").Single(e => e["subject"]!.GetValue<string>() == "gateway")["observed_text"]!.GetValue<string>()
        );
    }

    [Fact]
    public async Task Window_AValueOfAReferenceIsComparedWithItsResolvedId()
    {
        var (fixture, client) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "do")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing")
                .ExpectDispatches(bot, w => w.InOrder(Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(s.Bot))));
        });

        await fixture.RunAsync(plan, _ =>
        {
            client()
                .Servers[0]
                .Push(Wire.Dispatch("MESSAGE_CREATE", 3, $$"""{"author":{"id":"{{Ids.Bot}}"},"channel_id":"{{Ids.CH1}}"}"""));
            return NoContent();
        });

        Assert.Equal("match", fixture.Verdicts()["1"]);
    }

    [Fact]
    public async Task Connect_TheClosingBeforeReady_IsInconclusiveWithTheCodeAndTheStepsThatNeedTheHandleAreToo()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.Client(
            (server, _) =>
            {
                server.Push(Wire.Hello());
                server.WhenSent(1, () => server.PushClose(4014, "Disallowed intent(s)"));
            }
        );
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "needs it").Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing").ExpectDispatches(bot, w => w.Never("X"));
            s.Step("9.disconnect", "close").Disconnect(bot);
        });

        await fixture.RunAsync(plan, _ => NoContent());

        Assert.Equal("inconclusive", fixture.Verdicts()["0.connect"]);
        var end = fixture.Journal.Of("step.end").Single(e => e["step"]!.GetValue<string>() == "0.connect");
        Assert.Contains("4014", end["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        Assert.Single(fixture.Transports.Specs);
    }

    [Fact]
    public async Task Connect_WhenNothingComesInWithTheUncompressedUrl_TheClientIsBuiltAgainWithTheZlibStream()
    {
        var fixture = new GatewayFixture();
        // The first client built is the uncompressed one, refused; the second one is the zlib one.
        fixture.Transports.Client = (spec, capture) =>
            fixture.Client(
                (server, _) =>
                {
                    if (spec.Compression == GatewayCompressionMode.Uncompressed)
                    {
                        server.PushClose(4000, "unknown compression");
                        return;
                    }

                    server.Push(Wire.Hello());
                    server.WhenSent(1, () => server.Push(Wire.Ready()));
                }
            )(spec, capture);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
        });

        await fixture.RunAsync(plan);

        Assert.Equal(
            [GatewayCompressionMode.Uncompressed, GatewayCompressionMode.ZLibStream],
            fixture.Transports.Specs.Select(x => x.Compression).ToArray()
        );
        Assert.Contains(fixture.Journal.Of("observation"), o => o["name"]!.GetValue<string>() == "compress=uncompressed");
        var compression = Assert.Single(fixture.Journal.Of("expectation"), e => e["subject"]!.GetValue<string>() == "gateway.compression");
        Assert.Equal("mismatch", compression["verdict"]!.GetValue<string>());
        Assert.Contains("zlib", compression["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_AGuildCreateOutsideTheWhitelist_StopsTheRunAndTheHandleIsClosed()
    {
        var (fixture, client) = Fixture((server, _) => server.Push(Wire.GuildCreate("999999999999999999", 9)));
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "wait").Wait(TimeSpan.FromSeconds(1), "let it arrive");
            s.Step("2", "never run").Wait(TimeSpan.FromSeconds(1), "after the stop");
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.False(outcome.Completed);
        Assert.Contains("GUILD_CREATE", outcome.AbortReason, StringComparison.Ordinal);
        Assert.DoesNotContain("2", fixture.Verdicts().Keys);
        Assert.True(client().Disposed);
    }

    [Fact]
    public async Task Run_AHandleLeftConnected_IsClosedAndDisposedBeforeTheCleanup()
    {
        var (fixture, client) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            var channel = s.TempTextChannel(s.Guild("G1"), "t");
            s.Step("0.connect", "connect").Connect(bot);
            _ = channel;
        });

        await fixture.RunAsync(plan, request =>
            request.Method == HttpMethod.Post ? Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""") : Replies.Json(200, "{}")
        );

        Assert.True(client().Disposed);
        var kinds = fixture.Kinds.ToList();
        Assert.True(
            kinds.LastIndexOf("gateway.close") < kinds.IndexOf("cleanup"),
            "the connection is closed before the temporary channel is deleted"
        );
        Assert.Equal([1000], client().Servers[0].ClosedByClient);
    }

    [Fact]
    public async Task Step_NotAutomatedWithDispatches_IsInconclusiveAndTheWindowIsNotEvaluated()
    {
        var (fixture, _) = Fixture(null, Ids.G1);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "invite").NotAutomated("a human gesture").ExpectDispatches(bot, w => w.InOrder(Dispatch.Named("GUILD_CREATE")));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        Assert.Empty(fixture.Expectations("1"));
    }

    [Fact]
    public async Task Step_ADispatchWindowOnARequestThatDidNotRun_IsInconclusive()
    {
        var (fixture, _) = Fixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            var channel = s.TempTextChannel(s.Guild("G1"), "t");
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "needs the channel").Rest(HttpMethod.Get, $"/channels/{channel}").ExpectDispatches(bot, w => w.Never("X"));
        });

        // The creation of the temporary channel fails: step 1 cannot run.
        await fixture.RunAsync(plan, _ => Replies.Json(403, """{"code":50013}"""));

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
    }

    [Fact]
    public async Task Connect_TwoShards_OpenTwoConnectionsAndWaitForReadyOnBoth()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient(null);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds, shards: 2);
            s.Step("A.connect", "two shards").Connect(bot);
        });

        await fixture.RunAsync(plan);

        Assert.Equal(2, fixture.Transports.Specs.Single().Shards);
        Assert.Equal(2, fixture.Journal.Of("gateway.frame").Count(f => f["op"]!.GetValue<int>() == 2));
        Assert.Equal(2, fixture.Journal.Of("run.end").Single()["identify"]!.GetValue<int>());
        Assert.Equal([0, 1], fixture.Journal.Of("gateway.open").Select(o => o["shard"]!.GetValue<int>()).Order().ToArray());
    }

    [Fact]
    public void Journal_AFrameOfTheNetCordRoute_NeverHoldsTheBotToken()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var token = FakeTokens.Bot();

        capture.OnFrame(
            1,
            0,
            "out",
            new JsonObject
            {
                ["op"] = 2,
                ["d"] = new JsonObject { ["token"] = token },
            }.ToJsonString()
        );

        Assert.DoesNotContain(token, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
    }
}
