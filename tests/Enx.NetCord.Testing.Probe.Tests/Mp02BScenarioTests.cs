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
/// The scenarios of MP-02B (UR-024, UR-025, UR-027, UR-028, UR-030, UR-048, UR-051): the plan of each, the run against a replica of a
/// Discord that behaves like the fake (<see cref="PlanReplica"/>), and the guards of the destructive ones.
/// </summary>
public sealed partial class Mp02BScenarioTests
{
    public static TheoryData<string> Scenarios => ["UR-024", "UR-025", "UR-027", "UR-028", "UR-030", "UR-048", "UR-051"];

    // The guild UR-025 makes the bot leave.
    private const string G3 = "100000000000000003";

    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    // The replica does not answer a series (a request repeated): the tests answer the ones of MP-02B themselves.
    private static Func<ProbeRestRequest, ProbeRestResponse> Script(string id, PlanReplica replica)
    {
        var created = 0;
        return request =>
        {
            if (id == "UR-024" && request.Step == "3.a" && !request.IsCleanup)
            {
                created++;
                return created < 250
                    ? Replies.Json(200, new JsonObject { ["id"] = (800000000000000000L + created).ToString() }.ToJsonString())
                    : Error(400, 30005, "Maximum number of server roles reached (250)");
            }

            // $Second has no display name to capture unless the test gives one.
            if (id == "UR-028" && request.Step == "0.b" && !replica.Overrides.ContainsKey("0.b"))
            {
                return Replies.Json(200, $$$"""{"user":{"id":"{{{Ids.Second}}}","username":"second","global_name":"Second"}}""");
            }

            // The replica does not give a captured secret (the invite code): the test answers the creation of the invite.
            if (((id == "UR-030" && request.Step == "0.b") || (id == "UR-028" && request.Step == "4.invite")) && !request.IsCleanup)
            {
                return Replies.Json(200, """{"code":"probeInvite","expires_at":"2030-01-01T00:05:00+00:00"}""");
            }

            return replica.Answer(request);
        };
    }

    private static async Task<(ScenarioHarness Harness, RunOutcome Outcome)> RunAsync(
        string id,
        Action<PlanReplica>? configure = null,
        IReadOnlyList<string>? steps = null
    )
    {
        var configuration = ProbeConfiguration.FromPairs([
            .. Ids.ConfigurationWithOtherBot().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Guilds:G3", G3),
        ]);
        var replica = new PlanReplica(PlanOf(id), configuration);
        configure?.Invoke(replica);
        var harness = ScenarioHarness.Create(Script(id, replica), configuration);
        var outcome = await harness.Runner.RunAsync(PlanOf(id), ScenarioHarness.Settings(steps), TestContext.Current.CancellationToken);
        return (harness, outcome);
    }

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

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task RunAsync_AgainstADiscordThatRepliesWithTheMainExpectation_EveryRestStepMatchesAndEverythingIsCleanedUp(string id)
    {
        var plan = PlanOf(id);

        var (harness, outcome) = await RunAsync(id);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        var run = plan.Selection(null).Steps;
        Assert.Equal(run.Count, verdicts.Count);
        foreach (var step in run)
        {
            var expected = step.Trigger == StepTrigger.Rest ? "match" : "inconclusive";
            Assert.True(verdicts[step.Number] == expected, $"{id} step {step.Number}: {verdicts[step.Number]} instead of {expected}");
        }

        Assert.Empty(outcome.CleanupFailures);
        Assert.DoesNotContain(harness.Journal.Of("cleanup"), c => c["outcome"]!.GetValue<string>() == "failed");
    }

    // --- UR-024 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ur024_TheGatewayHandle_HasTheMemberIntent_AndTheFullGuildIsOnRequest()
    {
        var plan = PlanOf("UR-024");

        Assert.True(Assert.Single(plan.Gateways).Intents.HasFlag(GatewayIntents.GuildUsers));
        Assert.Equal(["3.a", "3.b"], plan.Steps.Where(s => s.OnRequest).Select(s => s.Number));
        Assert.DoesNotContain(plan.Selection(null).Steps, s => s.OnRequest);
        Assert.Contains(plan.Steps.Single(s => s.Number == "3.a").Costs, c => c is QuotaCost { Amount: 250 });
        var byDefault = Probe.Plan.CostAnalyzer.Analyze(plan).Declared;
        Assert.DoesNotContain(byDefault, c => c is QuotaCost { Amount: >= 250 });
        Assert.Contains(byDefault, c => c is DestructiveCost);
    }

    [Fact]
    public async Task Ur024_ByDefault_CreatesThreeRolesOrFour_AndDeletesThem()
    {
        var (harness, outcome) = await RunAsync("UR-024");

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "3.a" or "3.b" && !r.IsCleanup);
        var deleted = harness.Transport.Requests.Where(r => r.IsCleanup && r.Method == HttpMethod.Delete).Select(r => r.Path).ToHashSet();
        Assert.Equal(3, deleted.Count);
        Assert.All(deleted, path => Assert.StartsWith($"/guilds/{Ids.G1}/roles/", path, StringComparison.Ordinal));
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur024_Step3OnRequest_StopsAtTheFirstRefusal_AndDeletesEveryRole()
    {
        var (harness, outcome) = await RunAsync("UR-024", steps: ["3"]);

        // 249 creations and the refusal: the 250 of the series are not all sent once Discord refused one.
        Assert.Equal(250, harness.Transport.Requests.Count(r => r.Step == "3.a" && !r.IsCleanup));
        Assert.Equal("match", harness.Verdicts()["3.a"]);
        var deleted = harness.Transport.Requests.Where(r => r.IsCleanup && r.Method == HttpMethod.Delete).Select(r => r.Path).ToHashSet();
        Assert.Equal(249, deleted.Count);
        Assert.DoesNotContain($"/guilds/{Ids.G1}/roles/{Ids.G1}", deleted);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur024_ARefusalEndsTheSeries_WhateverItsCode()
    {
        var sent = 0;
        var harness = ScenarioHarness.Create(
            request =>
                request.Step == "3.a" && !request.IsCleanup
                    ? ++sent == 1
                        ? Replies.Json(200, """{"id":"800000000000000001"}""")
                        : Error(400, 50013, "Missing Permissions")
                    : Replies.Json(200, "[]"),
            Ids.ConfigurationWithOtherBot()
        );

        await harness.Runner.RunAsync(PlanOf("UR-024"), ScenarioHarness.Settings(["3.a"]), TestContext.Current.CancellationToken);

        Assert.Equal(2, sent);
        Assert.Equal("mismatch", harness.Verdicts()["3.a"]);
    }

    // The positions of the roles below the bot's, without @everyone, are put back after the roles of the run are deleted.
    [Fact]
    public async Task Ur024_ThePositionsReadBeforeTheMove_ArePutBackByTheCleanup()
    {
        var roles = new JsonArray(
            new JsonObject { ["id"] = Ids.G1, ["position"] = 0 },
            new JsonObject { ["id"] = "700000000000000001", ["position"] = 1 },
            new JsonObject { ["id"] = "700000000000000002", ["position"] = 1 },
            new JsonObject
            {
                ["id"] = "700000000000000003",
                ["position"] = 5,
                ["tags"] = new JsonObject { ["bot_id"] = Ids.Bot },
            },
            new JsonObject { ["id"] = "700000000000000004", ["position"] = 6 }
        ).ToJsonString();

        var (harness, _) = await RunAsync("UR-024", replica => replica.Overrides["0.b"] = Replies.Json(200, roles));

        var cleanups = harness.Transport.Requests.Where(r => r.IsCleanup).ToList();
        var restores = cleanups.Where(r => r.Method == HttpMethod.Patch && r.Path == $"/guilds/{Ids.G1}/roles").ToList();
        // One after 7.b, and one after 1.b, which runs once every role of the run is deleted.
        Assert.Equal(2, restores.Count);
        Assert.All(restores, r =>
            Assert.Equal("""[{"id":"700000000000000001","position":1},{"id":"700000000000000002","position":1}]""", r.Body)
        );
        Assert.Equal(restores[^1], cleanups[^1]);
    }

    [Fact]
    public async Task Ur024_ABotRoleTooLow_HoldsBackTheMovesOfRoles()
    {
        var roles = new JsonArray(
            new JsonObject { ["id"] = Ids.G1, ["position"] = 0 },
            new JsonObject
            {
                ["id"] = "700000000000000003",
                ["position"] = 2,
                ["tags"] = new JsonObject { ["bot_id"] = Ids.Bot },
            }
        ).ToJsonString();

        var (harness, _) = await RunAsync("UR-024", replica => replica.Overrides["0.b"] = Replies.Json(200, roles));

        Assert.Equal("mismatch", harness.Verdicts()["0.b"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Method == HttpMethod.Patch && r.Path == $"/guilds/{Ids.G1}/roles");
        foreach (var step in new[] { "1.b", "4.b", "4.c", "7.b", "7.c" })
        {
            Assert.Equal("inconclusive", harness.Verdicts()[step]);
        }

        Assert.Equal("match", harness.Verdicts()["5.a"]);
    }

    [Fact]
    public async Task Ur024_ARoleLookedUpBeforeTheBody_IsANamedAlternative()
    {
        var (harness, _) = await RunAsync("UR-024", replica => replica.Overrides["6.b"] = Error(404, 10011, "Unknown Role"));

        Assert.Equal("mismatch", harness.Verdicts()["6.b"]);
        Assert.Equal("the role is looked up first", harness.AlternativeOf("6.b"));
    }

    // --- UR-025 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ur025_LeavingG3IsTheLastRequestOfThePlan_AndG1IsNeverLeft()
    {
        var plan = PlanOf("UR-025");
        var rest = plan.Steps.Where(s => s.Trigger == StepTrigger.Rest).Select(s => s.Number).ToList();

        Assert.Equal(["5.a", "5.b", "5.c"], rest.TakeLast(3));
        Assert.Contains(plan.AllCosts(), c => c.Describe().Contains("LEAVE $G3", StringComparison.Ordinal));
        Assert.Equal(["Guilds:G1", "Guilds:G2", "Guilds:G3"], plan.Requires);
        Assert.Equal(["Guilds:G2"], plan.GuildsWithoutBot);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task Ur025_OnlyStep5LeavesAGuild_AndItIsG3(bool withoutStep5, int leaves)
    {
        var steps = PlanOf("UR-025").Steps.Select(s => s.Number).Where(n => !n.StartsWith("5.", StringComparison.Ordinal)).ToList();

        var (harness, _) = await RunAsync("UR-025", steps: withoutStep5 ? steps : null);

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/users/@me/guilds/{Ids.G1}");
        Assert.Equal(leaves, harness.Transport.Requests.Count(r => r.Method == HttpMethod.Delete && r.Path == $"/users/@me/guilds/{G3}"));
    }

    [Fact]
    public async Task Ur025_PagesInAscendingOrder_AreANamedAlternative()
    {
        const string First = "100000000000000011";
        const string Second = "100000000000000012";
        const string Third = "100000000000000013";
        static ProbeRestResponse Page(params string[] guilds) =>
            Replies.Json(200, "[" + string.Join(',', guilds.Select(g => $$"""{"id":"{{g}}","name":"guild"}""")) + "]");

        var (harness, _) = await RunAsync("UR-025", replica =>
        {
            replica.Overrides["0.a"] = Page(First, Second, Third);
            replica.Overrides["1.a"] = Page(First, Second);
        });

        Assert.Equal("mismatch", harness.Verdicts()["1.a"]);
        Assert.Equal("ascending pages (NetCord's Before pagination would be wrong on this route)", harness.AlternativeOf("1.a"));
    }

    [Fact]
    public async Task Ur025_LeavingG2WhenTheBotIsInIt_IsNamed()
    {
        var (harness, _) = await RunAsync("UR-025", replica => replica.Overrides["4.a"] = Replies.Empty(204));

        Assert.Equal("the bot was in the guild and left it", harness.AlternativeOf("4.a"));
    }

    // --- UR-027 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur027_EveryBanAndBulkBanNamesAConfiguredTestAccount_AndEveryBanIsLifted()
    {
        var (harness, outcome) = await RunAsync("UR-027");

        var accounts = new[] { Ids.Second, Ids.OtherBot };
        var bans = harness.Transport.Requests.Where(r => r.Method == HttpMethod.Put && r.Path.Contains("/bans/")).ToList();
        Assert.All(bans, r => Assert.Contains(r.Path.Split('/')[^1], accounts));
        var bulk = harness.Transport.Requests.Where(r => r.Path.EndsWith("/bulk-ban", StringComparison.Ordinal)).ToList();
        var named = bulk.SelectMany(r => JsonNode.Parse(r.Body!)!["user_ids"]!.AsArray().Select(n => n!.GetValue<string>())).ToList();
        Assert.All(named, id => Assert.Contains(id, new[] { Ids.OtherBot, "1" }));
        var lifted = harness.Transport.Requests.Where(r => r.IsCleanup && r.Method == HttpMethod.Delete).Select(r => r.Path).ToList();
        Assert.Contains($"/guilds/{Ids.G1}/bans/{Ids.Second}", lifted);
        Assert.Contains($"/guilds/{Ids.G1}/bans/{Ids.OtherBot}", lifted);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur027_EveryBanCarriesABody()
    {
        var (harness, _) = await RunAsync("UR-027");

        var bans = harness.Transport.Requests.Where(r => r.Method == HttpMethod.Put && r.Path.Contains("/bans/")).ToList();
        Assert.Equal(3, bans.Count);
        Assert.All(bans, r => Assert.False(string.IsNullOrEmpty(r.Body), $"{r.Step} has no body"));
    }

    [Fact]
    public async Task Ur027_WithoutSteps1And6_NoMemberIsBanned()
    {
        var steps = PlanOf("UR-027")
            .Steps.Select(s => s.Number)
            .Where(n => !n.StartsWith("1.", StringComparison.Ordinal) && !n.StartsWith("6.", StringComparison.Ordinal))
            .ToList();

        var (harness, _) = await RunAsync("UR-027", steps: steps);

        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Method == HttpMethod.Put && r.Path == $"/guilds/{Ids.G1}/bans/{Ids.Second}"
        );
    }

    [Fact]
    public async Task Ur027_ABulkBanOfNobodyThatSucceeds_IsANamedAlternative()
    {
        var (harness, _) = await RunAsync("UR-027", replica => replica.Overrides["5.a"] = Replies.Json(200, """{"banned_users":[]}"""));

        Assert.Equal("an empty success", harness.AlternativeOf("5.a"));
    }

    // --- UR-028 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur028_TheCursorsAreMilliseconds_AndTheNicknameAndRoleOfTheRunAreUndone()
    {
        var (harness, outcome) = await RunAsync("UR-028");

        Assert.Equal(4102444800000, JsonNode.Parse(harness.Request("1.c").Body!)!["after"]!["guild_joined_at"]!.GetValue<long>());
        var restored = harness.Transport.Requests.Where(r => r.IsCleanup).ToList();
        Assert.Contains(restored, r => r.Method == HttpMethod.Patch && r.Body == """{"nick":null}""");
        Assert.Contains(restored, r => r.Method == HttpMethod.Patch && r.Body == """{"communication_disabled_until":null}""");
        Assert.Contains(restored, r =>
            r.Method == HttpMethod.Delete && r.Path.StartsWith($"/guilds/{Ids.G1}/roles/", StringComparison.Ordinal)
        );
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur028_AMemberWithoutADisplayName_LeavesOnlyItsStepsInconclusive()
    {
        var (harness, _) = await RunAsync("UR-028", replica =>
            replica.Overrides["0.b"] = Replies.Json(200, $$$"""{"user":{"id":"{{{Ids.Second}}}","username":"second","global_name":null}}""")
        );

        var verdicts = harness.Verdicts();
        Assert.Equal("inconclusive", verdicts["3.e"]);
        Assert.Equal("match", verdicts["3.a"]);
    }

    // --- UR-030 -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur030_TheEndOfTheTimeoutIsTheExpiryOfTheInvite_AndATimeoutThatIsAcceptedIsLifted()
    {
        var (harness, outcome) = await RunAsync("UR-030", replica => replica.Overrides["1"] = Replies.Json(200, "{}"));

        Assert.Equal("""{"communication_disabled_until":"2030-01-01T00:05:00+00:00"}""", harness.Request("1").Body);
        Assert.Equal("accepted", harness.AlternativeOf("1"));
        Assert.Contains(harness.Transport.Requests, r => r.IsCleanup && r.Body == """{"communication_disabled_until":null}""");
        Assert.Contains(harness.Transport.Requests, r => r.IsCleanup && r.Path.StartsWith("/invites/", StringComparison.Ordinal));
        Assert.Empty(outcome.CleanupFailures);
    }

    // --- UR-048 -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ur048_ThePutsOfTheListComeLast_AndTheCreationsAreDeclared()
    {
        var plan = PlanOf("UR-048");

        Assert.Equal(["7.a", "7.b", "7.c", "7.d"], plan.Steps.TakeLast(4).Select(s => s.Number));
        Assert.Contains(plan.AllCosts(), c => c is QuotaCost { Amount: 24 });
        Assert.Contains(plan.AllCosts(), c => c.Describe().Contains("REPLACES", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur048_WithoutStep7_TheListOfG1IsNeverReplaced()
    {
        var steps = PlanOf("UR-048").Steps.Select(s => s.Number).Where(n => !n.StartsWith("7.", StringComparison.Ordinal)).ToList();

        var (harness, outcome) = await RunAsync("UR-048", steps: steps);

        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Method == HttpMethod.Put && r.Path.EndsWith($"/guilds/{Ids.G1}/commands", StringComparison.Ordinal)
        );
        Assert.Empty(outcome.CleanupFailures);
    }

    // --- UR-051 -------------------------------------------------------------------------------------------------------

    // The characters Discord's documentation counts, without localizations: the replica knows nothing of the size limit.
    private static int CountedCharacters(JsonNode command)
    {
        var total = command["name"]!.GetValue<string>().Length + command["description"]!.GetValue<string>().Length;
        foreach (var option in command["options"]!.AsArray())
        {
            total += option!["name"]!.GetValue<string>().Length + option["description"]!.GetValue<string>().Length;
            foreach (var choice in option["choices"]!.AsArray())
            {
                total += choice!["name"]!.GetValue<string>().Length;
                if (choice["value"] is JsonValue value && value.TryGetValue<string>(out var text))
                {
                    total += text.Length;
                }
            }
        }

        return total;
    }

    [Theory]
    [InlineData("1.a", 8000)]
    [InlineData("1.b", 8001)]
    [InlineData("1.c", 8000)]
    [InlineData("1.d", 8000)]
    [InlineData("1.e", 8000)]
    public async Task Ur051_TheCommandsOfTheSizeSteps_HaveExactlyTheSizeTheySay(string step, int size)
    {
        var (harness, _) = await RunAsync("UR-051");

        var command = JsonNode.Parse(harness.Request(step).Body!)!;

        Assert.Equal(size, CountedCharacters(command));
        Assert.All(command["options"]!.AsArray(), option => Assert.InRange(option!["choices"]!.AsArray().Count, 1, 25));
    }

    [Fact]
    public async Task Ur051_WithoutStep5_NoListIsReplaced()
    {
        var steps = PlanOf("UR-051").Steps.Select(s => s.Number).Where(n => n != "5").ToList();

        var (harness, outcome) = await RunAsync("UR-051", steps: steps);

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Method == HttpMethod.Put);
        Assert.Empty(outcome.CleanupFailures);
    }

    // --- The guards ---------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> StatesFromBeforeTheRun =>
        new()
        {
            { "UR-027", "0.a", $$$"""{"user":{"id":"{{{Ids.OtherBot}}}"},"reason":null}""" },
            { "UR-027", "0.b", $$$"""{"user":{"id":"{{{Ids.Second}}}"},"reason":null}""" },
            { "UR-028", "0.a", $$$"""{"user":{"id":"{{{Ids.Second}}}"},"nick":"mine","roles":[]}""" },
            {
                "UR-028",
                "0.a",
                $$$"""{"user":{"id":"{{{Ids.Second}}}"},"communication_disabled_until":"2030-01-01T00:00:00+00:00","roles":[]}"""
            },
            { "UR-030", "0.a", """{"communication_disabled_until":"2000-01-01T00:00:00+00:00"}""" },
            { "UR-048", "0.a", """[{"id":"100000000000000021","name":"mine"}]""" },
            { "UR-051", "0.a", """[{"id":"100000000000000021","name":"mine"}]""" },
        };

    [Theory]
    [MemberData(nameof(StatesFromBeforeTheRun))]
    public async Task Guard_AStateFromBeforeTheRun_StopsTheRunBeforeAnythingChangesIt(string id, string step, string body)
    {
        var (harness, outcome) = await RunAsync(id, replica => replica.Overrides[step] = Replies.Json(200, body));

        var guard = harness.Transport.Requests.FindIndex(r => r.Step == step);
        Assert.True(guard >= 0);
        // After the guard, only the removal of what the setup of the run had already created.
        Assert.All(harness.Transport.Requests.Skip(guard + 1), r => Assert.True(r.IsCleanup, $"{r.Method} {r.Path} was sent"));
        Assert.DoesNotContain(harness.Transport.Requests.Where(r => r.IsCleanup), r =>
            r.Method == HttpMethod.Patch || r.Path.Contains("/bans/") || r.Path.Contains("/commands")
        );
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Ur030_ATimeoutOfSecondBeforeTheRun_KeepsOnlyTheWitnessFromRunning()
    {
        var (harness, _) = await RunAsync("UR-030", replica =>
            replica.Overrides["3.a"] = Replies.Json(
                200,
                $$$"""{"user":{"id":"{{{Ids.Second}}}"},"communication_disabled_until":"2030-01-01T00:00:00+00:00"}"""
            )
        );

        Assert.Contains(harness.Transport.Requests, r => r.Step == "1" && !r.IsCleanup);
        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Method == HttpMethod.Patch && r.Path == $"/guilds/{Ids.G1}/members/{Ids.Second}"
        );
    }

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongNumber();
}
