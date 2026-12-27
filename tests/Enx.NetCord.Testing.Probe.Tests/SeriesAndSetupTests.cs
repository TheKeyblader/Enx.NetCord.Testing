using System.Globalization;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Series steps (a request repeated or sent for each item of a list), <c>TempMessage</c> and <c>GuildOnShard</c>.</summary>
public sealed class SeriesAndSetupTests
{
    private static string IdOf(int number) => (600000000000000000L + number).ToString(CultureInfo.InvariantCulture);

    private static ProbePlan Pins(int count, bool lastRefused = true) =>
        GatewayFixture.Plan(s =>
        {
            var channel = s.TempTextChannel(s.Guild("G1"), "ur017");
            s.Step("3.a", "send the messages")
                .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
                .Json($$"""{"content": "probe pin"}""")
                .Times(count)
                .CaptureEach("id", out var batch)
                .CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", channel, "/messages/", item))
                .Expect(Expect.Status(200).WithBody("id", Json.Present));
            var pin = s.Step("3.b", "pin them")
                .ForEach(HttpMethod.Put, batch, item => ProbeRoute.From("/channels/", channel, "/messages/pins/", item))
                .Expect(Expect.Status(204));
            if (lastRefused)
            {
                pin.ExpectLast(Expect.Status(400).Code(30003));
            }
        });

    private static Func<ProbeRestRequest, ProbeRestResponse> Server(int refusedFrom = int.MaxValue, int failing = -1)
    {
        var messages = 0;
        var pins = 0;
        return request =>
        {
            if (request.Method == HttpMethod.Post && request.Path.EndsWith("/channels", StringComparison.Ordinal))
            {
                return Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""");
            }

            if (request.Method == HttpMethod.Post)
            {
                return Replies.Json(200, $$"""{"id":"{{IdOf(++messages)}}"}""");
            }

            if (request.Method == HttpMethod.Put)
            {
                pins++;
                return pins >= refusedFrom || pins == failing
                    ? Replies.Json(400, """{"code":30003,"message":"Maximum number of pins reached"}""")
                    : Replies.Empty(204);
            }

            return Replies.Json(200, "{}");
        };
    }

    [Fact]
    public async Task Series_ObserveShape_WritesAWordPerFieldAndNeverTheValue()
    {
        const string words = "words that no observation may hold";
        var plan = GatewayFixture.Plan(s =>
        {
            var channel = s.Channel("CH1");
            s.Step("1", "read twice")
                .Rest(HttpMethod.Get, $"/channels/{channel}/messages/{s.Unknown}")
                .Times(2)
                .Expect(Expect.Status(200))
                .ObserveShape("fields", "$")
                .ObserveShape("content", "content");
        });
        var harness = ScenarioHarness.Create(_ => Replies.Json(200, $$"""{"content":"{{words}}","embeds":[]}"""));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), CancellationToken.None);

        var observed = harness.Journal.Of("observation").Select(e => (e["name"]!.GetValue<string>(), e["value"]!.ToJsonString())).ToList();
        Assert.Equal(
            [
                ("fields[1]", """{"content":"non-empty","embeds":"empty"}"""),
                ("content[1]", "\"non-empty\""),
                ("fields[2]", """{"content":"non-empty","embeds":"empty"}"""),
                ("content[2]", "\"non-empty\""),
            ],
            observed
        );
    }

    [Fact]
    public async Task Series_UntilRefused_SaysTheExpectedRefusalAndItsRank()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var channel = s.TempTextChannel(s.Guild("G1"), "ur017");
            s.Step("1", "until refused")
                .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{s.Unknown}")
                .Times(10)
                .UntilRefused(Expect.Status(400).Code(30003))
                .Expect(Expect.Status(204));
        });
        var harness = ScenarioHarness.Create(Server(refusedFrom: 3));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), CancellationToken.None);

        var summary = harness.Journal.Of("expectation").Single(e => e["step"]!.GetValue<string>() == "1");
        Assert.Equal("match", summary["verdict"]!.GetValue<string>());
        Assert.Equal("request 3 of 10 refused as expected, the 2 before it accepted", summary["observed_text"]!.GetValue<string>());
        Assert.EndsWith("first refusal: 400, code 30003", summary["expected_text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Series_EveryIterationIsSent_TheItemsAreCaptured_AndTheLastRefusalMatches()
    {
        var harness = ScenarioHarness.Create(Server(refusedFrom: 4));

        var outcome = await harness.Runner.RunAsync(Pins(4), ScenarioHarness.Settings(), CancellationToken.None);

        Assert.True(outcome.Completed);
        Assert.Equal("match", harness.Verdicts()["3.a"]);
        Assert.Equal("match", harness.Verdicts()["3.b"]);
        var sends = harness.Transport.Requests.Where(r => r.Step == "3.a").ToList();
        var pins = harness.Transport.Requests.Where(r => r.Step == "3.b").ToList();
        Assert.Equal(4, sends.Count);
        Assert.Equal(4, pins.Count);
        Assert.Equal(Enumerable.Range(1, 4).Select(i => $"/channels/{Ids.TempChannel}/messages/pins/{IdOf(i)}"), pins.Select(r => r.Path));
        var summary = harness.Journal.Of("expectation").Single(e => e["step"]!.GetValue<string>() == "3.b");
        Assert.Equal("all 4 iterations as expected", summary["observed_text"]!.GetValue<string>());
        Assert.Contains("last:", summary["expected_text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Single(harness.Journal.Of("expectation"), e => e["step"]!.GetValue<string>() == "3.b");
    }

    [Fact]
    public async Task Series_TheCleanupOfEachCapturedItem_RunsInReverseAfterTheSeries()
    {
        var harness = ScenarioHarness.Create(Server());

        await harness.Runner.RunAsync(Pins(3, lastRefused: false), ScenarioHarness.Settings(), CancellationToken.None);

        var deletions = harness.Transport.Requests.Where(r => r.Step == "cleanup").Select(r => r.Path).ToList();
        Assert.Equal(
            [
                $"/channels/{Ids.TempChannel}/messages/{IdOf(3)}",
                $"/channels/{Ids.TempChannel}/messages/{IdOf(2)}",
                $"/channels/{Ids.TempChannel}/messages/{IdOf(1)}",
                $"/channels/{Ids.TempChannel}",
            ],
            deletions
        );
    }

    [Fact]
    public async Task Series_AnIterationThatDiffers_IsReportedWithItsIndexAndHowManyDiffer()
    {
        var harness = ScenarioHarness.Create(Server(failing: 2));

        await harness.Runner.RunAsync(Pins(4, lastRefused: false), ScenarioHarness.Settings(), CancellationToken.None);

        Assert.Equal("mismatch", harness.Verdicts()["3.b"]);
        var entry = harness.Journal.Of("expectation").Single(e => e["step"]!.GetValue<string>() == "3.b");
        Assert.Contains("iteration 2 of 4; 1 iteration(s) differ", entry["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("status 400 instead of 204", entry["reason"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Series_ARefusalOnTheLastIteration_IsNotAFailedCaptureAndLeavesNothingToCleanUp()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var g1 = s.Guild("G1");
            s.Step("3.b", "create 3 channels, the last refused")
                .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
                .Json($$"""{"name": "probe-<run>", "type": 0}""")
                .Times(3)
                .CaptureEach("id", out var crowd)
                .CleanupEach(HttpMethod.Delete, item => ProbeRoute.From("/channels/", item))
                .Expect(Expect.Status(201))
                .ExpectLast(Expect.Status(400).Code(50035));
        });
        var created = 0;
        var harness = ScenarioHarness.Create(request =>
            request.Method == HttpMethod.Post
                ? ++created < 3
                    ? Replies.Json(201, $$"""{"id":"{{IdOf(created)}}"}""")
                    : Replies.Json(400, """{"code":50035,"message":"Invalid Form Body"}""")
                : Replies.Json(200, "{}")
        );

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), CancellationToken.None);

        Assert.Equal("match", harness.Verdicts()["3.b"]);
        Assert.Equal(2, harness.Transport.Requests.Count(r => r.Step == "cleanup"));
        Assert.DoesNotContain(harness.Journal.Of("observation"), o => o["name"]!.GetValue<string>() == "capture failed");
    }

    [Fact]
    public async Task Series_AnItemThatWasNeverCaptured_MakesItsIterationInconclusive()
    {
        var harness = ScenarioHarness.Create(request =>
        {
            if (request.Method == HttpMethod.Post && request.Path.EndsWith("/channels", StringComparison.Ordinal))
            {
                return Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""");
            }

            return request.Method == HttpMethod.Post ? Replies.Json(429, """{"retry_after":0.1}""") : Replies.Empty(204);
        });

        await harness.Runner.RunAsync(Pins(2, lastRefused: false), ScenarioHarness.Settings(["3.b"]), CancellationToken.None);

        Assert.Equal("inconclusive", harness.Verdicts()["3.b"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "3.b");
    }

    [Fact]
    public void Series_ThePlan_ShowsTheRepetitionTheCaptureAndBothExpectations()
    {
        var text = PlanRenderer.Render(Pins(251));

        Assert.Contains("× 251", text, StringComparison.Ordinal);
        Assert.Contains("capture each id -> {batch[1]} … {batch[251]}", text, StringComparison.Ordinal);
        Assert.Contains("expect each 204", text, StringComparison.Ordinal);
        Assert.Contains("expect last 400, code 30003", text, StringComparison.Ordinal);
        Assert.Contains("251 items, each once 3.a created it", text, StringComparison.Ordinal);
        Assert.Equal(PlanRenderer.Hash(Pins(251)), PlanRenderer.Hash(Pins(251)));
        Assert.NotEqual(PlanRenderer.Hash(Pins(251)), PlanRenderer.Hash(Pins(250)));
    }

    [Fact]
    public void Series_TheCost_CountsEveryIterationAndEveryCleanup()
    {
        var cost = CostAnalyzer.Analyze(Pins(251));

        // setup + its cleanup (2), 251 sends, 251 pins, 251 deletions.
        Assert.Equal(2 + 251 + 251 + 251, cost.Requests);
    }

    [Fact]
    public void Series_MisuseIsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").Times(1))
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").CaptureEach("id", out _))
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").ExpectLast(Expect.Status(400)))
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
                s.Step("1", "x").Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels").Times(2).Capture("id", out _)
            )
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var step = s.Step("1", "x").Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels").Times(2);
                step.Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}");
            })
        );
    }

    [Fact]
    public void Series_ForEachBeforeTheStepThatCapturesTheList_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                RefList list = null!;
                s.Step("1", "pins")
                    .ForEach(HttpMethod.Put, list = Capture(s), item =>
                        ProbeRoute.From("/channels/", s.Channel("CH1"), "/messages/pins/", item)
                    );
                _ = list;
            })
        );

        static RefList Capture(ScenarioBuilder scenario)
        {
            RefList batch = null!;
            scenario
                .Step("2", "later")
                .Rest(HttpMethod.Post, $"/channels/{scenario.Channel("CH1")}/messages")
                .Json($$"""{"content": "x"}""")
                .Times(2)
                .CaptureEach("id", out batch);
            return batch;
        }
    }

    [Fact]
    public async Task TempMessage_IsCreatedAfterItsChannelAndDeletedBeforeIt()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var channel = s.TempTextChannel(s.Guild("G1"), "ur017", replaces: "CH1");
            var message = s.TempMessage(channel, "probe message M");
            s.Step("1", "read it").Rest(HttpMethod.Get, $"/channels/{channel}/messages/{message}").Expect(Expect.Status(200));
        });
        var harness = ScenarioHarness.Create(request =>
            request.Method == HttpMethod.Post && request.Path.EndsWith("/channels", StringComparison.Ordinal)
                ? Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""")
            : request.Method == HttpMethod.Post ? Replies.Json(200, $$"""{"id":"{{IdOf(1)}}"}""")
            : Replies.Json(200, "{}")
        );

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), CancellationToken.None);

        var setup = harness.Transport.Requests.Where(r => r.Step == "setup").ToList();
        Assert.Equal([$"/guilds/{Ids.G1}/channels", $"/channels/{Ids.TempChannel}/messages"], setup.Select(r => r.Path));
        Assert.Contains("probe message M", setup[1].Body, StringComparison.Ordinal);
        Assert.Contains("\"allowed_mentions\":{\"parse\":[]}", setup[1].Body, StringComparison.Ordinal);
        Assert.Equal(
            [$"/channels/{Ids.TempChannel}/messages/{IdOf(1)}", $"/channels/{Ids.TempChannel}"],
            harness.Transport.Requests.Where(r => r.Step == "cleanup").Select(r => r.Path)
        );
        Assert.Equal("match", harness.Verdicts()["1"]);
    }

    [Fact]
    public void TempMessage_NeedsATemporaryOrAConfiguredChannel()
    {
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.TempMessage(s.Guild("G1"), "x")));
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.TempMessage(s.Unknown, "x")));
        var plan = GatewayFixture.Plan(s => s.TempMessage(s.Channel("CH1"), "x"));
        Assert.Contains("Channels:CH1", plan.Requires);
    }

    [Fact]
    public async Task GuildOnShard_ChoosesTheFirstGuildOfTheWhitelistThatTheBotIsInAndThatMapsToTheShard()
    {
        var shardOfG1 = (int)((ulong.Parse(Ids.G1, CultureInfo.InvariantCulture) >> 22) % 2);
        var plan = GatewayFixture.Plan(s =>
            s.Step("1", "read the guild").Rest(HttpMethod.Get, $"/guilds/{s.GuildOnShard(shardOfG1, 2)}").Expect(Expect.Status(200))
        );
        var harness = ScenarioHarness.Create(_ => Replies.Json(200, "{}"));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings() with { BotGuildIds = [Ids.G1] }, CancellationToken.None);

        Assert.Equal($"/guilds/{Ids.G1}", harness.Request("1").Path);
    }

    [Fact]
    public async Task GuildOnShard_WhenNoGuildFits_TheStepIsInconclusive()
    {
        var taken = new[] { Ids.G1, Ids.G2 }.Select(id => (int)((ulong.Parse(id, CultureInfo.InvariantCulture) >> 22) % 1000)).ToHashSet();
        var free = Enumerable.Range(0, 1000).First(shard => !taken.Contains(shard));
        var plan = GatewayFixture.Plan(s =>
            s.Step("1", "read the guild").Rest(HttpMethod.Get, $"/guilds/{s.GuildOnShard(free, 1000)}").Expect(Expect.Status(200))
        );
        var harness = ScenarioHarness.Create(_ => Replies.Json(200, "{}"));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), CancellationToken.None);

        Assert.Equal("inconclusive", harness.Verdicts()["1"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "1");
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.GuildOnShard(2, 2)));
    }

    [Fact]
    public async Task GuildOnShard_AGuildTheBotIsNotIn_IsNotChosen()
    {
        var shardOfG1 = (int)((ulong.Parse(Ids.G1, CultureInfo.InvariantCulture) >> 22) % 2);
        var plan = GatewayFixture.Plan(s =>
            s.Step("1", "read the guild").Rest(HttpMethod.Get, $"/guilds/{s.GuildOnShard(shardOfG1, 2)}").Expect(Expect.Status(200))
        );
        var harness = ScenarioHarness.Create(_ => Replies.Json(200, "{}"));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings() with { BotGuildIds = [Ids.G2] }, CancellationToken.None);

        var shardOfG2 = (int)((ulong.Parse(Ids.G2, CultureInfo.InvariantCulture) >> 22) % 2);
        Assert.Equal(shardOfG2 == shardOfG1 ? "match" : "inconclusive", harness.Verdicts()["1"]);
    }
}
