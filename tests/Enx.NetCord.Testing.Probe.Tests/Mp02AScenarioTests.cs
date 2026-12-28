using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The seven scenarios of MP-02A (UR-001, UR-003, UR-009, UR-010, UR-016, UR-019, UR-023): the plan of each, the run against a
/// replica of a Discord that behaves like the fake (<see cref="PlanReplica"/>), the named alternatives, and the cleanup that
/// restores a value instead of deleting a resource.
/// </summary>
public sealed partial class Mp02AScenarioTests
{
    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-903";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    public static TheoryData<string> Scenarios => ["UR-001", "UR-003", "UR-009", "UR-010", "UR-016", "UR-019", "UR-023"];

    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

    private const string MediaChannel = "500000000000000009";

    // Every optional key is set, so that no step is left out: the runs without one say it.
    private static ScenarioHarness Harness(string id, Action<PlanReplica>? configure = null)
    {
        var configuration = ProbeConfiguration.FromPairs(
            Ids.ConfigurationWithOtherBot()
                .Pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))
                .Append(new KeyValuePair<string, string?>("Channels:Media", MediaChannel))
        );
        var replica = new PlanReplica(PlanOf(id), configuration);
        configure?.Invoke(replica);
        return ScenarioHarness.Create(replica.Answer, configuration);
    }

    private static async Task<(ScenarioHarness Harness, RunOutcome Outcome)> RunAsync(
        string id,
        Action<PlanReplica>? configure = null,
        IReadOnlyList<string>? steps = null
    )
    {
        var harness = Harness(id, configure);
        var outcome = await harness.Runner.RunAsync(PlanOf(id), ScenarioHarness.Settings(steps), TestContext.Current.CancellationToken);
        return (harness, outcome);
    }

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    // --- The plans ---------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Catalog_HoldsTheScenario_AndItsPlanBuildsWithNoLiteralId(string id)
    {
        var plan = PlanOf(id);

        Assert.Equal(id, plan.Id);
        Assert.False(LongNumber().IsMatch(PlanRenderer.Render(plan)), $"{id} writes a literal ID");
        Assert.NotEmpty(plan.Steps);
        Assert.Equal(plan.Steps.Count, plan.Steps.Select(s => s.Number).Distinct().Count());
        Assert.All(plan.Steps.Where(s => s.Trigger == StepTrigger.Rest), s => Assert.NotNull(s.Expectation));
    }

    [Fact]
    public void Plans_RequireTheKeysTheirStepsNeed_AndNothingElse()
    {
        Assert.Equal(["ApplicationId", "Channels:CH2", "Guilds:G1", "Guilds:G2"], PlanOf("UR-001").Requires);
        Assert.Equal(["Users:OtherBot"], PlanOf("UR-003").Requires);
        Assert.Equal(["Guilds:G1"], PlanOf("UR-009").Requires);
        Assert.Equal(["Guilds:G1"], PlanOf("UR-010").Requires);
        Assert.Equal(["Guilds:G1"], PlanOf("UR-016").Requires);
        Assert.Equal(["Guilds:G1", "Guilds:G2", "Users:OtherBot", "Users:Second"], PlanOf("UR-019").Requires);
        Assert.Equal(["Guilds:G1"], PlanOf("UR-023").Requires);
    }

    [Theory]
    [InlineData("UR-001", "7")]
    [InlineData("UR-019", "4")]
    [InlineData("UR-023", "2")]
    public void Plans_TheStepsThatNeedAHumanOrAreRefusedByTheGuard_AreDeclaredNotAutomated(string id, string number)
    {
        var step = PlanOf(id).Steps.Single(s => s.Number == number);

        Assert.Equal(StepTrigger.NotAutomated, step.Trigger);
        Assert.False(string.IsNullOrWhiteSpace(step.Reason));
    }

    [Theory]
    [InlineData("UR-001")]
    [InlineData("UR-003")]
    [InlineData("UR-009")]
    [InlineData("UR-010")]
    [InlineData("UR-016")]
    [InlineData("UR-019")]
    public void Plans_TheScenariosThatChangeSomethingOutsideTheirOwnChannels_DeclareADestructiveCost(string id)
    {
        var plan = PlanOf(id);

        Assert.Contains(plan.AllCosts(), c => c is DestructiveCost);
        Assert.True(CostAnalyzer.Analyze(plan).RequiresTypedConfirmation);
    }

    [Fact]
    public void Plans_TheGatewayScenarios_ConnectOneHandleWithTheGuildsIntent_AndCloseIt()
    {
        // UR-010 connects a second handle for the GUILD_CREATE of 10.f.
        var channels = PlanOf("UR-010");
        Assert.Equal(["bot", "late"], channels.Gateways.Select(g => g.Label));
        Assert.All(channels.Gateways, g => Assert.True(g.Intents.HasFlag(GatewayIntents.Guilds)));
        Assert.Equal(2, CostAnalyzer.Analyze(channels).Identify);
        Assert.Equal(
            ["0.connect bot", "9.disconnect bot", "10.f late", "10.g late"],
            channels
                .Steps.Where(s => s.Trigger is StepTrigger.Connect or StepTrigger.Disconnect)
                .Select(s => $"{s.Number} {s.Handle!.Label}")
        );

        foreach (var id in new[] { "UR-009", "UR-016", "UR-023" })
        {
            var plan = PlanOf(id);

            var bot = Assert.Single(plan.Gateways);
            Assert.True(bot.Intents.HasFlag(GatewayIntents.Guilds));
            Assert.Equal(1, CostAnalyzer.Analyze(plan).Identify);
            Assert.Equal(
                ["0.connect", "9.disconnect"],
                plan.Steps.Where(s => s.Trigger is StepTrigger.Connect or StepTrigger.Disconnect).Select(s => s.Number)
            );
        }

        Assert.Empty(PlanOf("UR-001").Gateways);
        Assert.Empty(PlanOf("UR-003").Gateways);
        Assert.Empty(PlanOf("UR-019").Gateways);

        // The bulk event of 3.b and 5.c needs the messages of the guild.
        Assert.True(Assert.Single(PlanOf("UR-023").Gateways).Intents.HasFlag(GatewayIntents.GuildMessages));
    }

    // --- A run against a replica of the fake -------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task RunAsync_AgainstADiscordThatRepliesWithTheMainExpectation_EveryRestStepMatchesAndEverythingIsCleanedUp(string id)
    {
        var plan = PlanOf(id);

        var (harness, outcome) = await RunAsync(id);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.Equal(plan.Steps.Count, verdicts.Count);
        foreach (var step in plan.Steps)
        {
            var expected = step.Trigger == StepTrigger.Rest ? "match" : "inconclusive";
            Assert.True(verdicts[step.Number] == expected, $"{id} step {step.Number}: {verdicts[step.Number]} instead of {expected}");
        }

        Assert.Empty(outcome.CleanupFailures);
        Assert.DoesNotContain(harness.Journal.Of("cleanup"), c => c["outcome"]!.GetValue<string>() == "failed");
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task RunAsync_NothingThePlanDoesNotWrite_LeavesTheTool_NoRequestWithoutAStepASetupOrACleanup(string id)
    {
        var plan = PlanOf(id);

        var (harness, _) = await RunAsync(id);

        var known = plan.Steps.Select(s => s.Number).Concat(["setup", "cleanup"]).ToHashSet();
        Assert.All(harness.Transport.Requests, request => Assert.Contains(request.Step, known));
    }

    // --- UR-001 -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("2.b", 403, 50001, "access refused like the other sub-resources (current fake, before PAR-ERR-02A)")]
    [InlineData("2.c", 403, 50001, "access refused like the other sub-resources (current fake, before PAR-ERR-02A)")]
    [InlineData("2.f", 403, 50001, "access refused like the other sub-resources (current fake, before PAR-ERR-02A)")]
    [InlineData("4.b", 404, 10004, "the unknown guild is 404 (current fake, before PAR-ERR-02A)")]
    [InlineData("9.c", 403, 50001, "the access is judged before the form")]
    [InlineData("2.g", 404, 10004, "the guild is hidden")]
    [InlineData("2.h", 404, 10004, "the guild is hidden")]
    [InlineData("2.i", 404, 10004, "the guild is hidden")]
    [InlineData("2.j", 404, 10004, "the guild is hidden")]
    public async Task Ur001_TheObservedAnswerIsTheExpectation_AndTheOtherOneIsNamed(string step, int status, int code, string label)
    {
        var (harness, _) = await RunAsync("UR-001", replica => replica.Overrides[step] = Error(status, code, "replica"));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    [Theory]
    [InlineData("9.a")]
    [InlineData("9.b")]
    public async Task Ur001_TheFormOfTheBodyBeforeTheGuild_IsTheCurrentFake_AndTheAccessFirstIsTheExpectation(string step)
    {
        var (harness, _) = await RunAsync("UR-001", replica =>
            replica.Overrides[step] = Replies.FormError("name", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.")
        );

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal("structure checked first (current fake, before PAR-ERR-03D)", harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Ur001_ThePreviewOfAPublicGuild_IsANamedAlternative_NotAMatch()
    {
        var (harness, _) = await RunAsync("UR-001", replica => replica.Overrides["1.c"] = Replies.Json(200, $$"""{"id":"{{Ids.G2}}"}"""));

        Assert.Equal("mismatch", harness.Verdicts()["1.c"]);
        Assert.Equal("the preview of a guild that is public (discovery)", harness.AlternativeOf("1.c"));
    }

    [Fact]
    public async Task Ur001_TheGuildTheBotIsNotIn_IsNamedOnlyThroughTheConfiguredIds_AndTheSentinelForTheGuildThatDoesNotExist()
    {
        var (harness, _) = await RunAsync("UR-001");

        Assert.Equal($"/guilds/{Ids.G2}", harness.Request("1.a").Path);
        Assert.Equal("/guilds/1", harness.Request("1.d").Path);
        Assert.Equal($"/applications/{Ids.App}/guilds/1/commands", harness.Request("4.b").Path);
        Assert.Equal($"/users/@me/guilds/{Ids.G2}", harness.Request("5").Path);
        Assert.Equal($"/channels/{Ids.CH2}/messages", harness.Request("3.b").Path);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "7");
    }

    [Fact]
    public async Task Ur001_Step10_SendsTheSevenCasesOfUr132_AsThePointWritesThem()
    {
        var (harness, _) = await RunAsync("UR-001");

        Assert.Equal("""{"color":"x"}""", harness.Request("10.1").Body);
        Assert.Equal("{}", harness.Request("10.2").Body);
        Assert.Equal("""[{"id":"x"}]""", harness.Request("10.3").Body);
        Assert.Equal($"/guilds/{Ids.G2}/roles/1", harness.Request("10.4").Path);
        Assert.Equal($"/guilds/{Ids.G2}/bans/{Ids.Second}", harness.Request("11").Path);
        Assert.Equal([new KeyValuePair<string, string>("limit", "abc")], harness.Request("10.6a").Query);
        Assert.Equal([new KeyValuePair<string, string>("with_counts", "x")], harness.Request("10.6b").Query);
        Assert.Equal($"/guilds/{Ids.G1}/roles/abc", harness.Request("10.7").Path);
    }

    [Fact]
    public async Task Ur001_Case7_TheBodyErrorsGatheredWithThePath_IsTheCurrentFake()
    {
        var (harness, _) = await RunAsync("UR-001", replica =>
            replica.Overrides["10.7"] = Replies.Json(
                400,
                """{"code":50035,"message":"Invalid Form Body","errors":{"role_id":{"_errors":[{"code":"NUMBER_TYPE_COERCE","message":"x"}]},"color":{"_errors":[{"code":"NUMBER_TYPE_COERCE","message":"x"}]}}}"""
            )
        );

        Assert.Equal("mismatch", harness.Verdicts()["10.7"]);
        Assert.Equal(
            "the errors of the body are gathered with those of the path (current fake, before PAR-ERR-03D)",
            harness.AlternativeOf("10.7")
        );
    }

    [Fact]
    public async Task Ur001_Case5_WithoutTheSecondAccount_IsInconclusive_AndTheOtherStepsRun()
    {
        var configuration = ProbeConfiguration.FromPairs(
            Ids.Configuration().Pairs.Where(p => p.Key != "Users:Second").Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))
        );
        var replica = new PlanReplica(PlanOf("UR-001"), configuration);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        await harness.Runner.RunAsync(PlanOf("UR-001"), ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("inconclusive", harness.Verdicts()["11"]);
        Assert.Equal("match", harness.Verdicts()["10.6a"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains("/bans/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur001_Case5_IsNotSentWhenTheBotIsAMember_SoNoEarlierBanIsOverwrittenOrLifted()
    {
        var (harness, _) = await RunAsync("UR-001", replica => replica.Overrides["11.0"] = Replies.Json(200, "{}"));

        Assert.Equal("inconclusive", harness.Verdicts()["11"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains("/bans/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur001_Case5_TheBanIsLiftedOnlyWhenDiscordAcceptsIt()
    {
        var (refused, _) = await RunAsync("UR-001", steps: ["11"]);
        var (accepted, _) = await RunAsync("UR-001", replica => replica.Overrides["11"] = Replies.Empty(204), ["11"]);

        Assert.Equal([HttpMethod.Get, HttpMethod.Put], refused.Transport.Requests.Select(r => r.Method));
        Assert.Equal([HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete], accepted.Transport.Requests.Select(r => r.Method));
    }

    // --- UR-003 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur003_TheDmOfTheBotItself_GoesUnderTheException_AndNoOtherDmGoesToAnAccountThatIsNotConfigured()
    {
        var (harness, _) = await RunAsync("UR-003");

        var recipients = harness
            .Transport.Requests.Where(r => r.Path == "/users/@me/channels" && r.Body is not null)
            .Select(r => (r.Step, Recipient: JsonNode.Parse(r.Body!)!["recipient_id"]?.GetValue<string>()))
            .Where(r => r.Recipient is not null)
            .ToList();
        Assert.Equal([("2.a", "1"), ("2.b", Ids.Bot), ("2.c", Ids.OtherBot)], recipients);
        Assert.Equal(["2.b"], harness.Transport.Requests.Where(r => r.Exemption is not null).Select(r => r.Step));
    }

    [Theory]
    [InlineData(400, 50007, "refused like another bot, the form observed in 2.c")]
    [InlineData(400, 50033, "an invalid recipient, like 2.a")]
    public async Task Ur003_TheOtherRefusalsOfTheDmOfTheBot_AreNamed(int status, int code, string label)
    {
        var (harness, _) = await RunAsync("UR-003", replica => replica.Overrides["2.b"] = Error(status, code, "replica"));

        Assert.Equal("mismatch", harness.Verdicts()["2.b"]);
        Assert.Equal(label, harness.AlternativeOf("2.b"));
    }

    [Fact]
    public async Task Ur003_ADmChannelWithTheBotItself_IsNamed_AndTheRunOnlyClosesIt()
    {
        var (harness, outcome) = await RunAsync("UR-003", replica =>
            replica.Overrides["2.b"] = Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1}""")
        );

        Assert.Equal("a DM channel with the bot itself is created", harness.AlternativeOf("2.b"));
        var onTheChannel = Assert.Single(harness.Transport.Requests, r => r.Path.Contains(Ids.Dm, StringComparison.Ordinal));
        Assert.Equal(HttpMethod.Delete, onTheChannel.Method);
        Assert.True(onTheChannel.IsCleanup);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public void Ur003_TheAvatarIsChangedLast_AndTheCurrentUserIsReadBeforeIt()
    {
        var plan = PlanOf("UR-003");

        Assert.Equal(["1", "2.a", "2.b", "2.c", "4", "3.0", "3"], plan.Steps.Select(s => s.Number));
        Assert.Contains(plan.AllCosts(), c => c.Describe().Contains("avatar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur003_ABotWithoutAnAvatar_GetsOne_AndTheCleanupRemovesIt()
    {
        var (harness, _) = await RunAsync("UR-003");

        var restore = Assert.Single(harness.Transport.Requests, r => r.IsCleanup && r.Method == HttpMethod.Patch);
        Assert.Equal("/users/@me", restore.Path);
        Assert.Equal("""{"avatar":null}""", restore.Body);
    }

    // `--steps 3` selects 3.0 too: the guard cannot be left out.
    [Theory]
    [InlineData(null)]
    [InlineData("3")]
    public async Task Ur003_ABotThatHasAnAvatar_KeepsIt(string? selection)
    {
        var (harness, _) = await RunAsync(
            "UR-003",
            replica => replica.Overrides["3.0"] = Replies.Json(200, """{"avatar":"0123456789abcdef0123456789abcdef"}"""),
            selection is null ? null : [selection]
        );

        Assert.Equal("inconclusive", harness.Verdicts()["3"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Ur003_TheAvatarIsASmallWebp_SentAsADataUri()
    {
        var (harness, _) = await RunAsync("UR-003");

        var body = JsonNode.Parse(harness.Request("3").Body!)!;
        var avatar = body["avatar"]!.GetValue<string>();
        Assert.StartsWith("data:image/webp;base64,", avatar, StringComparison.Ordinal);
        Assert.True(Convert.FromBase64String(avatar["data:image/webp;base64,".Length..]).AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.Equal("PATCH", harness.Request("3").Method.Method);
        Assert.Equal("/users/@me", harness.Request("3").Path);
    }

    [Fact]
    public async Task Ur003_ADmChannelWithABot_IsANamedAlternative_AndTheRunClosesIt()
    {
        var (harness, outcome) = await RunAsync("UR-003", replica =>
            replica.Overrides["2.c"] = Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1}""")
        );

        Assert.Equal("mismatch", harness.Verdicts()["2.c"]);
        Assert.Equal("a DM channel with a bot is created (current fake, before PAR-REST-01A)", harness.AlternativeOf("2.c"));
        Assert.Equal($"/channels/{Ids.Dm}", harness.Transport.Requests[^1].Path);
        Assert.Equal(HttpMethod.Delete, harness.Transport.Requests[^1].Method);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Theory]
    [InlineData("1", 403, 50025, "the grant is refused as a permission (current fake, before PAR-REST-01A)")]
    [InlineData("2.a", 404, 10013, "the user is unknown (current fake, before PAR-REST-01A)")]
    public async Task Ur003_TheObservedRefusalIsTheExpectation_AndTheAnswerOfTheFakeIsNamed(string step, int status, int code, string label)
    {
        var (harness, _) = await RunAsync("UR-003", replica => replica.Overrides[step] = Error(status, code, "replica"));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    // --- UR-009 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ur009_TheFiveChannelsAreCreatedByTheRun_AndEachOneIsDeleted()
    {
        var plan = PlanOf("UR-009");

        Assert.Equal(["1.a", "1.b", "1.c", "1.d", "1.e"], plan.Steps.Where(s => s.Cleanup is not null).Select(s => s.Number));
        Assert.All(plan.Steps.Where(s => s.Cleanup is not null), s => Assert.Equal(HttpMethod.Delete, s.Cleanup!.Method));
        Assert.All(plan.Steps.Where(s => s.Number.StartsWith("1.", StringComparison.Ordinal)), s =>
            Assert.DoesNotContain("position", s.Request!.Body!.RenderForPlan(), StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Ur009_TheBatchesAreSentAsTheArraysOfThePoint_WithNullForTheCategoryLeft()
    {
        var (harness, _) = await RunAsync("UR-009");

        var parentChange = JsonNode.Parse(harness.Request("5.b").Body!)!.AsArray();
        Assert.Equal(2, parentChange.Count);
        Assert.Null(parentChange[1]!["parent_id"]);
        Assert.True(parentChange[1]!.AsObject().ContainsKey("parent_id"));
        Assert.Equal("[]", harness.Request("6.c").Body);
        Assert.Null(JsonNode.Parse(harness.Request("6.a").Body!)!.AsArray()[0]!["id"]);
        var sameChannel = JsonNode.Parse(harness.Request("6.b").Body!)!.AsArray();
        Assert.Equal(sameChannel[0]!["id"]!.GetValue<string>(), sameChannel[1]!["id"]!.GetValue<string>());
        Assert.NotEqual(sameChannel[0]!["parent_id"]?.GetValue<string>(), sameChannel[1]!["parent_id"]?.GetValue<string>());
    }

    [Theory]
    [InlineData("5.a", 204, "accepted: the entry that keeps its parent does not count (the fake before PAR-REST-02B)")]
    [InlineData("6.b", 204, "the channel cited twice counts once (the fake before PAR-REST-02B)")]
    public async Task Ur009_TheObserved40009IsTheExpectation_AndTheAcceptanceOfTheFormerFakeIsNamed(string step, int status, string label)
    {
        var (observed, _) = await RunAsync("UR-009");
        var (accepted, _) = await RunAsync("UR-009", replica => replica.Overrides[step] = Replies.Empty(status));

        Assert.Equal("match", observed.Verdicts()[step]);
        Assert.Equal("mismatch", accepted.Verdicts()[step]);
        Assert.Equal(label, accepted.AlternativeOf(step));
    }

    [Fact]
    public async Task Ur009_AnUnknownChannelIsIgnored_AndThe404OfTheFormerFakeIsNamed()
    {
        var (harness, _) = await RunAsync("UR-009", replica => replica.Overrides["5.c"] = Error(404, 10003, "Unknown Channel"));

        Assert.Equal("mismatch", harness.Verdicts()["5.c"]);
        Assert.Equal("the unknown channel is refused (the fake before PAR-REST-02B)", harness.AlternativeOf("5.c"));
    }

    [Fact]
    public async Task Ur009_TheEntryWithoutAnId_ExpectsThe500OfDiscord_AndTheRefusalOfTheFakeIsNamed()
    {
        var (observed, _) = await RunAsync("UR-009");
        var (refused, _) = await RunAsync("UR-009", replica =>
            replica.Overrides["6.a"] = Replies.Json(
                400,
                """{"code":50035,"message":"Invalid Form Body","errors":{"0":{"id":{"_errors":[{"code":"BASE_TYPE_REQUIRED","message":"x"}]}}}}"""
            )
        );

        Assert.Equal("match", observed.Verdicts()["4"]);
        Assert.Equal("match", observed.Verdicts()["6.a"]);
        Assert.Equal("refused as a required field (the fake, on purpose: PAR-REST-02B)", refused.AlternativeOf("6.a"));
    }

    [Fact]
    public void Ur009_TheMoveUnderACategoryExpectsTheChannelThenTheCategory_AndOneUpdateIsTheCurrentFake()
    {
        var window = PlanOf("UR-009").Steps.Single(s => s.Number == "4").Dispatches!.Expectation;

        Assert.Equal(["CHANNEL_UPDATE", "CHANNEL_UPDATE"], window.Ordered.Select(m => m.Name));
        Assert.Equal("only the moved channel is published (current fake, before M3-03C)", Assert.Single(window.Alternatives).Label);
    }

    [Fact]
    public async Task Ur009_ThePartialRerunTheCostAdvises_HasTheChannelsItNeeds()
    {
        var (harness, _) = await RunAsync("UR-009", steps: ["0", "1", "3"]);

        Assert.Contains("--steps 0,1,3", Assert.Single(PlanOf("UR-009").AllCosts().OfType<DestructiveCost>()).Describe());
        Assert.All(new[] { "3.a", "3.b", "3.c" }, step => Assert.Equal("match", harness.Verdicts()[step]));
    }

    [Fact]
    public void Ur009_TheListingIsReadAgainAfterTheMove_WhenPositionAndIdOrderDiffer()
    {
        var steps = PlanOf("UR-009").Steps.ToList();
        var listing = steps.FindIndex(s => s.Number == "3.c");

        Assert.True(listing > steps.FindIndex(s => s.Number == "3.a"));
        Assert.True(listing < steps.FindIndex(s => s.Number == "4"));
        Assert.Contains(steps[listing].Observes, o => o.Path == "$");
    }

    [Fact]
    public void Ur009_ThePositionsAreObserved_NotCompared_BecauseTheGuildIsNotNew()
    {
        var plan = PlanOf("UR-009");

        foreach (var number in new[] { "1.a", "1.b", "1.c", "1.d" })
        {
            var step = plan.Steps.Single(s => s.Number == number);
            Assert.Contains(step.Observes, o => o.Path == "position");
            Assert.DoesNotContain(step.Expectation!.Body, b => b.Path == "position" && b.Value is JsonExpectation.Number);
        }

        Assert.Contains(plan.Deviations, d => d.Contains("new guild", StringComparison.Ordinal));
    }

    [Fact]
    public void Ur009_TheMoveToPositionZeroReadsOneChannelUpdate_AndNoRenumberingOfTheOthers()
    {
        var window = PlanOf("UR-009").Steps.Single(s => s.Number == "3.a").Dispatches!.Expectation;

        Assert.Equal(["CHANNEL_UPDATE"], window.Ordered.Select(m => m.Name));
        Assert.Equal(4, window.Forbidden.Count);
        Assert.All(window.Forbidden, m => Assert.Equal("CHANNEL_UPDATE", m.Name));
        Assert.Equal("the first text channel is renumbered", Assert.Single(window.Alternatives).Label);
    }

    // --- UR-010 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur010_AGuildWithoutCommunity_LeavesTheForumAndMediaStepsInconclusive_AndNothingToDeleteForThem()
    {
        var (harness, outcome) = await RunAsync("UR-010", replica =>
        {
            replica.Overrides["0.d"] = Error(400, 50035, "Invalid Form Body");
            replica.Overrides["0.e"] = Error(400, 50035, "Invalid Form Body");
        });

        var verdicts = harness.Verdicts();
        Assert.Equal("mismatch", verdicts["0.d"]);
        Assert.Equal("guild without the Community feature", harness.AlternativeOf("0.d"));
        Assert.All(new[] { "2.b", "7.f", "7.g", "7.h", "7.i", "7.j", "7.m" }, step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.Equal("match", verdicts["2.a"]);
        Assert.Equal("match", verdicts["7.a"]);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur010_AGuildWithoutNews_LeavesTheAnnouncementChannelStepsInconclusive()
    {
        var (harness, _) = await RunAsync("UR-010", replica => replica.Overrides["0.a"] = Error(400, 50035, "Invalid Form Body"));

        var verdicts = harness.Verdicts();
        Assert.Equal("guild without the NEWS feature", harness.AlternativeOf("0.a"));
        Assert.All(new[] { "5.a", "5.b", "6.a", "9.c", "9.d", "9.e" }, step => Assert.Equal("inconclusive", verdicts[step]));
    }

    [Fact]
    public async Task Ur010_TheTopicIs1025Characters_AndTheOtherFieldsOfTheBodyAreTheOnesOfThePoint()
    {
        var (harness, _) = await RunAsync("UR-010");

        Assert.Equal(1025, JsonNode.Parse(harness.Request("2.a").Body!)!["topic"]!.GetValue<string>().Length);
        var both = JsonNode.Parse(harness.Request("8.a").Body!)!;
        Assert.Equal(1025, both["topic"]!.GetValue<string>().Length);
        Assert.Equal(-1, both["rate_limit_per_user"]!.GetValue<int>());
        Assert.Equal("""{"user_limit":100}""", harness.Request("3.a").Body);
        Assert.Equal("""{"bitrate":500000}""", harness.Request("3.b").Body);
        Assert.Equal("""{"bitrate":null}""", harness.Request("7.a").Body);
    }

    [Fact]
    public void Ur010_WhatUr004AlreadySettles_IsNotAskedAgain()
    {
        var plan = PlanOf("UR-010");
        var bodies = plan.Steps.Where(s => s.Request?.Body is not null).Select(s => s.Request!.Body!.RenderForPlan()).ToList();

        Assert.DoesNotContain(bodies, body => body.Contains("\"name\": \"\"", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Steps, s => s.Number is "8.b" or "8.c" or "9.f");
        Assert.Contains(plan.Deviations, d => d.Contains("UR-004 12.a", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("1.b", """{"type":5,"rate_limit_per_user":0}""", "converted, the slowmode dropped")]
    [InlineData("6.a", """{"rate_limit_per_user":0}""", "the field is ignored")]
    [InlineData("6.b", "{}", "the topic is ignored")]
    [InlineData("7.l", """{"default_thread_rate_limit_per_user":0}""", "the field is present")]
    public async Task Ur010_WhatTheFakeAnsweredBefore_IsANamedAlternative_NotAMatch(string step, string body, string label)
    {
        var (harness, _) = await RunAsync("UR-010", replica => replica.Overrides[step] = Replies.Json(200, body));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal($"{label} (the fake before PAR-REST-02C)", harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Ur010_Group10_ExpectsWhatTheFakeExtrapolates_AndCleansUpItsTwoChannels()
    {
        var (harness, outcome) = await RunAsync("UR-010");

        Assert.All(new[] { "10.a", "10.b", "10.c", "10.d", "10.e" }, step => Assert.Equal("match", harness.Verdicts()[step]));
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal("""{"topic":"weekly meeting"}""", harness.Request("10.a").Body);
        Assert.Equal("""{"bitrate":64001}""", harness.Request("10.d").Body);
        var creations = harness.Transport.Requests.Count(r =>
            r.Method == HttpMethod.Post && r.Path.EndsWith("/channels", StringComparison.Ordinal)
        );
        Assert.Equal(9, creations);
        Assert.Equal(9, CostAnalyzer.Analyze(PlanOf("UR-010")).Declared.OfType<QuotaCost>().Single().Amount);
    }

    [Theory]
    [InlineData("""{"channels":[{"id":"1","nsfw":true},{"id":"700"}]}""", true, false)]
    [InlineData("""{"channels":[{"id":"700","nsfw":false}]}""", false, true)]
    [InlineData("""{"channels":[{"id":"1"}]}""", false, false)]
    [InlineData("""{}""", false, false)]
    public void Ur010_TheCategoryOfGuildCreateIsFoundById(string data, bool withoutNsfw, bool nsfwFalse)
    {
        var window = PlanOf("UR-010").Steps.Single(s => s.Number == "10.f").Dispatches!.Expectation;
        var channels = Assert.Single(window.Ordered).Conditions.Single(c => c.Path == "channels");
        var former = Assert.Single(window.Alternatives, a => a.Label.Contains("PAR-REST-02D", StringComparison.Ordinal));
        var json = JsonNode.Parse(data);

        Assert.Equal(withoutNsfw, ExpectationEvaluator.CheckBody(channels, json, _ => "700") is null);
        Assert.Equal(
            nsfwFalse,
            ExpectationEvaluator.CheckBody(former.Expectation.Ordered.Single().Conditions.Single(c => c.Path == "channels"), json, _ =>
                "700"
            )
                is null
        );
    }

    [Theory]
    [InlineData("1.b")]
    [InlineData("9.e")]
    public async Task Ur010_AGuildWithoutNewsRefusingTheConversion_IsANamedAlternative(string step)
    {
        var (harness, _) = await RunAsync("UR-010", replica =>
            replica.Overrides[step] = Replies.Json(
                400,
                """{"code":50035,"message":"Invalid Form Body","errors":{"type":{"_errors":[{"code":"BASE_TYPE_CHOICES","message":"Value must be one of (0,)."}]}}}"""
            )
        );

        Assert.Equal("guild without NEWS (the fake has no other)", harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Ur010_WithoutChannelsMedia_Step4IsInconclusive_AndTheRestRuns()
    {
        var configuration = Ids.Configuration();
        var replica = new PlanReplica(PlanOf("UR-010"), configuration);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        await harness.Runner.RunAsync(PlanOf("UR-010"), ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("match", harness.Verdicts()["0.e"]);
        Assert.Equal("inconclusive", harness.Verdicts()["4"]);
        Assert.Equal("match", harness.Verdicts()["5.a"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "4" or "4.0");
        Assert.DoesNotContain("Channels:Media", PlanOf("UR-010").Requires);
    }

    [Fact]
    public async Task Ur010_AForumConfiguredAsMedia_IsSaidBy40_EvenWhen4Matches()
    {
        var (harness, _) = await RunAsync("UR-010", replica => replica.Overrides["4.0"] = Replies.Json(200, """{"type":15}"""));

        Assert.Equal("$Media is not a media channel", harness.AlternativeOf("4.0"));
        Assert.Equal("match", harness.Verdicts()["4"]);
    }

    [Fact]
    public async Task Ur010_AMessageAcceptedInTheMediaChannel_IsDeleted_AndTheChannelIsNot()
    {
        var (harness, _) = await RunAsync("UR-010", replica => replica.Overrides["4"] = Replies.Json(200, $$"""{"id":"{{Ids.Dm}}"}"""));

        Assert.Equal("accepted", harness.AlternativeOf("4"));
        var deletes = harness.Transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path).ToList();
        Assert.Contains($"/channels/{MediaChannel}/messages/{Ids.Dm}", deletes);
        Assert.DoesNotContain($"/channels/{MediaChannel}", deletes);
    }

    // --- UR-016 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur016_TheTwoSettingsAreRestoredFromTheValuesTheRunRead_AndTheJournalSaysRestored()
    {
        var (harness, outcome) = await RunAsync("UR-016");

        var restores = harness.Transport.Requests.Where(r => r.IsCleanup && r.Method == HttpMethod.Patch).ToList();
        Assert.Equal(2, restores.Count);
        Assert.All(restores, r => Assert.Equal($"/guilds/{Ids.G1}", r.Path));
        var system = JsonNode.Parse(restores.Single(r => r.Body!.Contains("system_channel_id", StringComparison.Ordinal)).Body!)!;
        var afk = JsonNode.Parse(restores.Single(r => r.Body!.Contains("afk_channel_id", StringComparison.Ordinal)).Body!)!;
        Assert.Matches("^[0-9]{18}$", system["system_channel_id"]!.GetValue<string>());
        Assert.Matches("^[0-9]{18}$", afk["afk_channel_id"]!.GetValue<string>());
        Assert.Equal(2, harness.Journal.Of("cleanup").Count(c => c["outcome"]!.GetValue<string>() == "restored"));
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur016_ASettingThatWasUnset_CannotBeCaptured_SoItsStepIsInconclusiveAndNothingIsRestoredForIt()
    {
        var (harness, _) = await RunAsync("UR-016", replica =>
            replica.Overrides["0.a"] = Replies.Json(200, $$"""{"id":"{{Ids.G1}}","system_channel_id":null}""")
        );

        Assert.Contains(harness.Journal.Of("observation"), o => o["name"]!.GetValue<string>() == "capture failed");
        var restores = harness.Transport.Requests.Where(r => r.IsCleanup && r.Method == HttpMethod.Patch).ToList();
        Assert.Single(restores);
        Assert.Contains("afk_channel_id", restores[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ur016_TheRestoreRunsBeforeTheTemporaryChannelIsDeleted_AndAfterTheVoiceChannel()
    {
        var (harness, _) = await RunAsync("UR-016");

        var cleanup = harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Method.Method + " " + r.Path).ToList();
        Assert.Equal(4, cleanup.Count);
        Assert.StartsWith("DELETE /channels/", cleanup[0], StringComparison.Ordinal);
        Assert.Equal($"PATCH /guilds/{Ids.G1}", cleanup[1]);
        Assert.Equal($"PATCH /guilds/{Ids.G1}", cleanup[2]);
        Assert.StartsWith("DELETE /channels/", cleanup[3], StringComparison.Ordinal);
    }

    [Fact]
    public void Ur016_TheOrderOfTheDispatchesOfTheDeletion_IsTheExpectation_AndTheOtherOrdersAreNamed()
    {
        var window = PlanOf("UR-016").Steps.Single(s => s.Number == "2.b").Dispatches!.Expectation;

        Assert.Equal(["GUILD_UPDATE", "CHANNEL_DELETE"], window.Ordered.Select(m => m.Name));
        Assert.Equal(
            ["CHANNEL_DELETE comes first (the fake before PAR-REST-04A)", "no GUILD_UPDATE"],
            window.Alternatives.Select(a => a.Label)
        );
    }

    [Theory]
    [InlineData("1.a", "afk_channel_id")]
    [InlineData("1.b", "system_channel_id")]
    [InlineData("1.c", "afk_channel_id")]
    public async Task Ur016_TheInventedCodeOfTheFormerFake_IsNamed(string step, string field)
    {
        var error = new JsonObject { ["code"] = "GUILD_CHANNEL_INVALID", ["message"] = "replica" };
        var errors = new JsonObject { [field] = new JsonObject { ["_errors"] = new JsonArray(error) } };
        var body = new JsonObject
        {
            ["code"] = 50035,
            ["message"] = "replica",
            ["errors"] = errors,
        }.ToJsonString();

        var (harness, _) = await RunAsync("UR-016", replica => replica.Overrides[step] = Replies.Json(400, body));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal("GUILD_CHANNEL_INVALID (the fake before PAR-REST-04A)", harness.AlternativeOf(step));
    }

    [Theory]
    [InlineData("us-east", 500000, "max_members is 500000 (current fake, before PAR-REST-04B)")]
    [InlineData("deprecated", 500000, "region deprecated (the fake before PAR-REST-04A)")]
    public async Task Ur016_TheSyntheticFields_ExpectWhatWasObserved_AndNameTheFake(string region, int maxMembers, string label)
    {
        var body = new JsonObject
        {
            ["region"] = region,
            ["max_members"] = maxMembers,
            ["approximate_member_count"] = 3,
            ["approximate_presence_count"] = 1,
        }.ToJsonString();

        var (harness, _) = await RunAsync("UR-016", replica => replica.Overrides["3"] = Replies.Json(200, body));

        Assert.Equal("mismatch", harness.Verdicts()["3"]);
        Assert.Equal(label, harness.AlternativeOf("3"));
    }

    // --- UR-003 and UR-001, the plans ---------------------------------------------------------------------------------

    [Fact]
    public void Ur003_NoProfileFieldOfTheBotIsObservedByName_TheyAreCheckedForPresence()
    {
        var plan = PlanOf("UR-003");

        Assert.DoesNotContain(plan.Steps.SelectMany(s => s.Observes), o => o.Path is "avatar" or "banner");
        var current = plan.Steps.Single(s => s.Number == "4").Expectation!;
        Assert.DoesNotContain(current.Body, b => b.Path is "avatar" or "discriminator" or "mfa_enabled");
        Assert.Contains(current.Body, b => b.Path == "banner" && b.Value is JsonExpectation.AbsentOrNullValue);
    }

    [Fact]
    public async Task Ur001_TheStep10OfThePoint_ReadsTheSubResourcesNotObservedYet_AndWritesNothing()
    {
        var (harness, _) = await RunAsync("UR-001", steps: ["2.d", "2.e", "2.g", "2.h", "2.i", "2.j"]);

        var sent = harness.Transport.Requests;
        Assert.All(sent, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Equal(
            [
                $"/guilds/{Ids.G2}/members",
                $"/guilds/{Ids.G2}/bans",
                $"/guilds/{Ids.G2}/roles/{Ids.G2}",
                $"/guilds/{Ids.G2}/invites",
                $"/guilds/{Ids.G2}/emojis",
                $"/guilds/{Ids.G2}/stickers",
            ],
            sent.Select(request => request.Path)
        );
    }

    [Fact]
    public void Ur001_TheCostSaysWhatTheRunWritesIfTheBotIsInTheGuild()
    {
        var cost = Assert.Single(PlanOf("UR-001").AllCosts()).Describe();

        Assert.Contains("renames $G2", cost, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing else is written", cost, StringComparison.Ordinal);
    }

    // --- UR-023 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur023_TheThreadStarterIsFoundByReadingTheThread_AndTheBulkDeleteNamesTheOrdinaryAndTheStarterMessage()
    {
        var (harness, _) = await RunAsync("UR-023");

        var thread = harness.Request("1.a");
        Assert.EndsWith("/threads", thread.Path, StringComparison.Ordinal);
        var bulk = JsonNode.Parse(harness.Request("3.b").Body!)!["messages"]!.AsArray();
        Assert.Equal(2, bulk.Count);
        Assert.NotEqual(bulk[0]!.GetValue<string>(), bulk[1]!.GetValue<string>());
        Assert.EndsWith("/messages/bulk-delete", harness.Request("3.b").Path, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Delete, harness.Request("1.c").Method);
        Assert.Contains("/messages/", harness.Request("1.c").Path, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ur023_AThreadThatListsNoStarterMessage_LeavesTheDeletionInconclusive_AndSendsNoDelete()
    {
        var (harness, _) = await RunAsync("UR-023", replica => replica.Overrides["1.b"] = Replies.Json(200, "[]"));

        var verdicts = harness.Verdicts();
        Assert.Equal("mismatch", verdicts["1.b"]);
        Assert.Equal("the thread lists no starter message", harness.AlternativeOf("1.b"));
        Assert.Equal("inconclusive", verdicts["1.c"]);
        Assert.Equal("inconclusive", verdicts["3.b"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "1.c" or "3.b");
    }

    [Theory]
    [InlineData("1.c", 400, "50021 as a 400 (the fake before PAR-REST-08A)")]
    [InlineData("3.b", 403, "the system message is refused (50021)")]
    [InlineData("4.c", 403, "refused like the types that are not deletable")]
    [InlineData("5.c", 403, "the system messages are refused (50021)")]
    public async Task Ur023_ARefusalOfASystemMessage_IsANamedAlternative(string step, int status, string label)
    {
        var (harness, _) = await RunAsync("UR-023", replica =>
            replica.Overrides[step] = Error(status, 50021, "Cannot execute action on a system message")
        );

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Ur023_ABulkDeleteThatDeletesTheStarterMessageToo_IsTheFormerFake()
    {
        var (harness, _) = await RunAsync("UR-023", replica => replica.Overrides["3.c"] = Replies.Json(200, "[]"));

        Assert.Equal("both messages are deleted (the fake before PAR-REST-08A)", harness.AlternativeOf("3.c"));
    }

    [Fact]
    public async Task Ur023_TheBulkDeleteOfStep5_NamesTheTwoSystemMessagesAlone()
    {
        var (harness, _) = await RunAsync("UR-023");

        var mixed = JsonNode.Parse(harness.Request("3.b").Body!)!["messages"]!.AsArray();
        var system = JsonNode.Parse(harness.Request("5.c").Body!)!["messages"]!.AsArray();
        Assert.Equal(2, system.Count);
        Assert.Equal(mixed[1]!.GetValue<string>(), system[0]!.GetValue<string>()); // the starter message
        Assert.DoesNotContain(mixed[0]!.GetValue<string>(), system.Select(id => id!.GetValue<string>())); // not the ordinary one
        Assert.Equal(harness.Request("5.a").Path, $"/channels/{harness.Request("3.b").Path.Split('/')[2]}");
    }

    [Fact]
    public async Task Ur023_ARenamingThatCreatesNoMessage_LeavesStep5Inconclusive_AndSendsNoSecondBulkDelete()
    {
        var (harness, _) = await RunAsync("UR-023", replica =>
            replica.Overrides["5.b"] = Replies.Json(200, """[{"id":"600000000000000001","type":21}]""")
        );

        Assert.Equal("the renaming created no message", harness.AlternativeOf("5.b"));
        Assert.Equal("inconclusive", harness.Verdicts()["5.c"]);
        Assert.Equal("inconclusive", harness.Verdicts()["5.d"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "5.c" or "5.d");
    }

    [Theory]
    [InlineData(true, "only the starter message (type 21) is deleted")]
    [InlineData(false, "only the message of the renaming (type 4) is deleted")]
    public async Task Ur023_ADeletionOfOneOfTheTwoSystemMessages_NamesTheOneThatStays(bool renamingStays, string label)
    {
        // What a complete run reads tells the two IDs apart: the second bulk delete names the starter message, then the other one.
        var (complete, _) = await RunAsync("UR-023");
        var system = JsonNode.Parse(complete.Request("5.c").Body!)!["messages"]!.AsArray();
        var left = system[renamingStays ? 1 : 0]!.GetValue<string>();

        var (harness, _) = await RunAsync("UR-023", replica =>
            replica.Overrides["5.d"] = Replies.Json(200, $$"""[{"id":"{{left}}","type":0}]""")
        );

        Assert.Equal("mismatch", harness.Verdicts()["5.d"]);
        Assert.Equal(label, harness.AlternativeOf("5.d"));
    }

    [Fact]
    public async Task Ur023_ThePinMessageIsInASecondChannel_SoTheNewestMessageThereIsTheSystemMessage()
    {
        var (harness, _) = await RunAsync("UR-023");

        Assert.Equal(harness.Request("4.a").Path.Split('/')[2], harness.Request("4.b").Path.Split('/')[2]);
        Assert.NotEqual(harness.Request("4.a").Path.Split('/')[2], harness.Request("1.a").Path.Split('/')[2]);
        Assert.Equal([new KeyValuePair<string, string>("limit", "1")], harness.Request("4.b").Query);
    }

    // --- Optional keys ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OptionalKey_IsNotRequired_AndItsStepIsInconclusiveWithoutIt_WhileTheRestRuns()
    {
        var plan = ScenarioPlans.Build(
            new Inline(s =>
            {
                s.Step("1", "send to the optional channel")
                    .Rest(HttpMethod.Get, $"/channels/{s.OptionalChannel("Media")}")
                    .Expect(Expect.Status(200));
                s.Step("2", "read").Rest(HttpMethod.Get, $"/guilds/{s.Guild("G1")}").Expect(Expect.Status(200));
            })
        );
        var harness = ScenarioHarness.Create(_ => Replies.Json(200, "{}"));

        await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal(["Guilds:G1"], plan.Requires);
        Assert.Equal("inconclusive", harness.Verdicts()["1"]);
        Assert.Equal("match", harness.Verdicts()["2"]);
        Assert.Equal("2", Assert.Single(harness.Transport.Requests).Step);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OptionalKey_AlsoAskedAsRequired_IsAPlanError(bool optionalFirst)
    {
        var channel = new Inline(s =>
            _ = optionalFirst ? (s.OptionalChannel("Media"), s.Channel("Media")) : (s.Channel("Media"), s.OptionalChannel("Media"))
        );
        var user = new Inline(s =>
            _ = optionalFirst ? (s.OptionalUser("Second"), s.User("Second")) : (s.User("Second"), s.OptionalUser("Second"))
        );

        Assert.Throws<ScenarioException>(() => ScenarioPlans.Build(channel));
        Assert.Throws<ScenarioException>(() => ScenarioPlans.Build(user));
    }

    [Fact]
    public void OptionalKey_OfTheAccountAskedForAGesture_IsAPlanError()
    {
        static void Describe(ScenarioBuilder s)
        {
            _ = s.OptionalUser("Second");
            var bot = s.Gateway("bot", global::NetCord.Gateway.GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a message").Human($"Write", HumanCompletion.Event(Dispatch.Named("MESSAGE_CREATE")).By(HumanActor.Second));
        }

        var error = Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(Describe));

        Assert.Contains("Users:Second", error.Message, StringComparison.Ordinal);
    }

    // --- The cleanup of a value ---------------------------------------------------------------------------------------

    [Fact]
    public void Cleanup_WithABody_IsShownByThePlan_AndRefusesAReferenceCapturedByALaterStep()
    {
        var plan = ScenarioPlans.Build(
            new Inline(s =>
            {
                s.Step("1", "read")
                    .Rest(HttpMethod.Get, $"/guilds/{s.Guild("G1")}")
                    .Capture("system_channel_id", out var original)
                    .Cleanup(HttpMethod.Patch, $"/guilds/{s.Guild("G1")}", $$"""{"system_channel_id": {{original}} }""");
            })
        );

        Assert.Contains(
            "cleanup   PATCH /guilds/$G1  {\"system_channel_id\":\"{original}\"}  (once 1 succeeded)",
            PlanRenderer.Render(plan),
            StringComparison.Ordinal
        );
        var late = Assert.Throws<ScenarioException>(() =>
            ScenarioPlans.Build(
                new Inline(s =>
                {
                    s.Step("1", "restore")
                        .Rest(HttpMethod.Get, $"/guilds/{s.Guild("G1")}")
                        .Cleanup(HttpMethod.Patch, $"/guilds/{s.Guild("G1")}", $$"""{"system_channel_id": {{LaterCapture(s)}} }""");
                })
            )
        );
        Assert.Contains("before the step that captures it", late.Message, StringComparison.Ordinal);
    }

    private static Ref LaterCapture(ScenarioBuilder scenario)
    {
        scenario.Step("2", "capture").Rest(HttpMethod.Get, $"/guilds/{scenario.Guild("G1")}").Capture("id", out var later);
        return later;
    }

    [Fact]
    public async Task Cleanup_ARestoreThatSucceeds_IsReportedAsRestored_AndOneThatFailsGivesTheManualGesture()
    {
        var scenario = new Inline(s =>
        {
            s.Step("1", "read")
                .Rest(HttpMethod.Get, $"/guilds/{s.Guild("G1")}")
                .Capture("system_channel_id", out var original)
                .Cleanup(HttpMethod.Patch, $"/guilds/{s.Guild("G1")}", $$"""{"system_channel_id": {{original}} }""")
                .Expect(Expect.Status(200));
        });
        var ok = ScenarioHarness.Create(request =>
            request.IsCleanup ? Replies.Json(200, "{}") : Replies.Json(200, $$"""{"system_channel_id":"{{Ids.CH1}}"}""")
        );
        var broken = ScenarioHarness.Create(request =>
            request.IsCleanup ? Error(500, 0, "boom") : Replies.Json(200, $$"""{"system_channel_id":"{{Ids.CH1}}"}""")
        );

        await ok.Runner.RunAsync(ScenarioPlans.Build(scenario), ScenarioHarness.Settings(), TestContext.Current.CancellationToken);
        var outcome = await broken.Runner.RunAsync(
            ScenarioPlans.Build(scenario),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("restored", ok.Journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
        Assert.Equal("failed", broken.Journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
        var gesture = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("put back what it changed", gesture, StringComparison.Ordinal);
        Assert.Contains($$"""with {"system_channel_id":"{{Ids.CH1}}"}""", gesture, StringComparison.Ordinal);
        Assert.DoesNotContain("delete the resource", gesture, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongNumber();
}
