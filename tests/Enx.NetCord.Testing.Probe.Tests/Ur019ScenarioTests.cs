using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// UR-019 (with the automatable cases of UR-146 and the cases 8 and 9 of UR-132): the requests sent, what the run gives back at the
/// end, and what it never does to an account it did not set up. The run against the replica of a Discord that behaves like the fake
/// is in <see cref="Mp02AScenarioTests"/>.
/// </summary>
public sealed class Ur019ScenarioTests
{
    private static ProbePlan Plan => ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-019")!);

    private static async Task<(ScenarioHarness Harness, RunOutcome Outcome)> RunAsync(
        Action<PlanReplica>? configure = null,
        IReadOnlyList<string>? steps = null
    )
    {
        var configuration = Ids.ConfigurationWithOtherBot();
        var replica = new PlanReplica(Plan, configuration);
        configure?.Invoke(replica);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);
        var outcome = await harness.Runner.RunAsync(Plan, ScenarioHarness.Settings(steps), TestContext.Current.CancellationToken);
        return (harness, outcome);
    }

    private static List<ProbeRestRequest> Cleanups(ScenarioHarness harness) => [.. harness.Transport.Requests.Where(r => r.IsCleanup)];

    private static ProbeRestResponse MemberWithoutSuchRole() => Replies.Json(200, $$"""{"user":{"id":"{{Ids.Second}}"},"roles":[]}""");

    [Fact]
    public async Task Run_GivesBackTheRolesItReadAndDeletesItsTemporaryRole()
    {
        var (harness, outcome) = await RunAsync();

        var cleanups = Cleanups(harness);
        var restored = cleanups.Where(r => r.Method == HttpMethod.Put && r.Path.Contains("/roles/", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, restored.Count);
        Assert.All(restored, r => Assert.StartsWith($"/guilds/{Ids.G1}/members/{Ids.Second}/roles/", r.Path, StringComparison.Ordinal));
        var deleted = Assert.Single(cleanups, r => r.Path.StartsWith($"/guilds/{Ids.G1}/roles/", StringComparison.Ordinal));
        Assert.Equal(HttpMethod.Delete, deleted.Method);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Run_AMemberWithOneRole_GivesBackThatRoleOnly_AndTheOtherSlotsAreInconclusive()
    {
        var (harness, outcome) = await RunAsync(replica =>
        {
            foreach (var slot in new[] { "0.r2", "0.r3", "0.r4", "0.r5" })
            {
                replica.Overrides[slot] = MemberWithoutSuchRole();
            }
        });

        Assert.Single(Cleanups(harness), r => r.Method == HttpMethod.Put && r.Path.Contains("/roles/", StringComparison.Ordinal));
        Assert.Equal("match", harness.Verdicts()["0.r1"]);
        Assert.Equal("inconclusive", harness.Verdicts()["0.r2"]);
        Assert.Equal("match", harness.Verdicts()["2.a"]);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Run_TheSteps0And3And8_AreEnoughToGiveTheMemberARoleAndTwoNicknames()
    {
        var (harness, outcome) = await RunAsync(steps: ["0", "3", "8"]);

        var verdicts = harness.Verdicts();
        Assert.All(verdicts, pair => Assert.True(pair.Value == "match", $"{pair.Key}: {pair.Value}"));
        Assert.Contains("3.r", verdicts.Keys);
        Assert.Contains("8.c", verdicts.Keys);
        Assert.DoesNotContain("2.a", verdicts.Keys);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Run_GivesTheTemporaryRoleBeforeStep3bRemovesIt()
    {
        var (harness, _) = await RunAsync();

        var given = harness.Request("3.r").Path;
        var requests = harness.Transport.Requests.ToList();
        Assert.StartsWith($"/guilds/{Ids.G1}/members/{Ids.Second}/roles/", given, StringComparison.Ordinal);
        Assert.True(requests.IndexOf(harness.Request("3.r")) < requests.IndexOf(harness.Request("3.b")));
        Assert.Equal(given.Split('/')[^1], harness.Request("2.d").Path.Split('/')[^1]);
        Assert.Contains("\"name\":\"probe-ur019-101500\"", harness.Request("0.c").Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_TheBodiesAreTheOnesOfThePoints()
    {
        var (harness, _) = await RunAsync();

        Assert.Equal("""{"roles":["1"]}""", harness.Request("2.a").Body);
        Assert.Equal($$"""{"roles":["{{Ids.G1}}"]}""", harness.Request("3.b").Body);
        Assert.Equal("""{"communication_disabled_until":"2099-01-01T00:00:00+00:00"}""", harness.Request("6.a").Body);
        Assert.Equal("""{"communication_disabled_until":"tomorrow"}""", harness.Request("6.b").Body);
        Assert.Equal("""{"communication_disabled_until":"12/25/2026"}""", harness.Request("6.c").Body);
        Assert.Equal("""{"nick":123}""", harness.Request("9").Body);
        Assert.Equal($$"""{"roles":["{{Ids.G2}}"]}""", harness.Request("13").Body);
        Assert.Equal("""{"nick":5}""", harness.Request("18").Body);
        Assert.Equal("{}", harness.Request("14.b").Body);
        Assert.Equal($"/guilds/{Ids.G2}/members/1", harness.Request("19.a").Path);
        Assert.Equal([new("query", "probe-ur019-"), new("limit", "10")], harness.Request("8.c").Query);
    }

    [Fact]
    public async Task Run_NoKickAndNoRefusedBanOfTheGuardIsSent()
    {
        var (harness, _) = await RunAsync();

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "4" or "15");
        Assert.DoesNotContain(harness.Transport.Requests, r =>
            r.Method == HttpMethod.Delete && r.Path == $"/guilds/{Ids.G1}/members/{Ids.OtherBot}"
        );
    }

    [Fact]
    public async Task Run_Steps19bAnd19c_OnlyNameTheSentinelInTheGuildWithoutTheBot()
    {
        var (harness, _) = await RunAsync();

        Assert.Equal((HttpMethod.Delete, $"/guilds/{Ids.G2}/members/1"), (harness.Request("19.b").Method, harness.Request("19.b").Path));
        Assert.Equal((HttpMethod.Put, $"/guilds/{Ids.G2}/bans/1"), (harness.Request("19.c").Method, harness.Request("19.c").Path));
        Assert.Equal("{}", harness.Request("19.c").Body);
        Assert.DoesNotContain(Cleanups(harness), r => r.Path.StartsWith($"/guilds/{Ids.G2}/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_DiscordAcceptsTheBanOfTheSentinel_ItIsLifted()
    {
        var (harness, outcome) = await RunAsync(replica => replica.Overrides["19.c"] = Replies.Empty(204));

        var lift = Assert.Single(Cleanups(harness), r => r.Path == $"/guilds/{Ids.G2}/bans/1");
        Assert.Equal(HttpMethod.Delete, lift.Method);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Theory]
    [InlineData("19.b", 404, 10004, "the guild is hidden")]
    [InlineData("19.b", 404, 10013, "the user is looked up first")]
    [InlineData("19.c", 404, 10004, "the guild is hidden")]
    [InlineData("19.c", 404, 10013, "the user is looked up first")]
    public async Task Run_TheOtherRefusalsOfTheSteps19_AreNamed(string step, int status, int code, string label)
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides[step] = Replies.Json(status, $$"""{"code":{{code}},"message":"replica"}""")
        );

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Run_TheBanOfTheOtherBot_IsLifted()
    {
        var (harness, _) = await RunAsync();

        Assert.Equal($"/guilds/{Ids.G1}/bans/{Ids.OtherBot}", harness.Request("14.b").Path);
        var lift = Assert.Single(Cleanups(harness), r => r.Path == $"/guilds/{Ids.G1}/bans/{Ids.OtherBot}");
        Assert.Equal(HttpMethod.Delete, lift.Method);
    }

    [Fact]
    public async Task Run_TheOtherBotBecameAMember_IsNeverBanned()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["14.a"] = Replies.Json(200, $$"""{"user":{"id":"{{Ids.OtherBot}}"} }""")
        );

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.StartsWith($"/guilds/{Ids.G1}/bans/", StringComparison.Ordinal));
        Assert.Equal("inconclusive", harness.Verdicts()["14.c"]);
    }

    [Fact]
    public async Task Run_TheOtherBotWasAlreadyBanned_SendsNoBan_AndLiftsNothing()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["14.a2"] = Replies.Json(200, $$"""{"user":{"id":"{{Ids.OtherBot}}"} }""")
        );

        Assert.Equal("already banned", harness.AlternativeOf("14.a2"));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "14.b" or "14.c");
        Assert.DoesNotContain(Cleanups(harness), r => r.Path.Contains("/bans/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_APutOfABannedUser_IsANamedAlternative()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["5.b"] = Replies.Json(403, """{"code":40007,"message":"The user is banned from this guild"}""")
        );

        Assert.Equal("mismatch", harness.Verdicts()["5.b"]);
        Assert.Equal("the user is already banned", harness.AlternativeOf("5.b"));
    }

    [Fact]
    public void Plan_TheCostsShownAtTheConfirmationSayWhichSelectionsSkipAProtection()
    {
        var costs = string.Join('\n', Plan.AllCosts().Select(c => c.Describe()));

        Assert.Contains("ALWAYS select 0 together with 2, 3 or 13", costs, StringComparison.Ordinal);
        Assert.Contains("are added to a selection of 14.b", costs, StringComparison.Ordinal);
        Assert.Contains("`sweep` does not find it", costs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.n", new[] { "8.a", "8.c" }, "8.b")]
    [InlineData("0.d", new[] { "8.b", "8.c" }, "8.a")]
    public async Task Run_AnEarlierNickname_IsNeverOverwritten(string guard, string[] held, string sent)
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides[guard] = Replies.Json(200, $$"""{"user":{"id":"{{Ids.Second}}"},"nick":"kept"}""")
        );

        Assert.All(held, step => Assert.Equal("inconclusive", harness.Verdicts()[step]));
        Assert.DoesNotContain(harness.Transport.Requests, r => held.Contains(r.Step));
        Assert.Contains(harness.Transport.Requests, r => r.Step == sent);
    }

    [Fact]
    public async Task Run_ATimeoutDateBeforeTheRun_IsNeverOverwrittenNorLifted()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["15.0"] = Replies.Json(
                200,
                $$"""{"user":{"id":"{{Ids.Second}}"},"communication_disabled_until":"2026-01-01T00:00:00+00:00"}"""
            )
        );

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "15.a" or "15.b");
        Assert.Equal("inconclusive", harness.Verdicts()["15.a"]);
    }

    [Fact]
    public async Task Run_TheTimeoutsAreDatedFromTheInstantOfTheRun()
    {
        var (harness, _) = await RunAsync();

        static DateTimeOffset Until(ProbeRestRequest request) =>
            DateTimeOffset.Parse(
                JsonNode.Parse(request.Body!)!["communication_disabled_until"]!.GetValue<string>(),
                System.Globalization.CultureInfo.InvariantCulture
            );

        var near = Until(harness.Request("15.a"));
        var far = Until(harness.Request("15.b"));
        Assert.Equal(TimeSpan.FromMinutes(2), far - near);
        Assert.Equal(
            new Microsoft.Extensions.Time.Testing.FakeTimeProvider().GetUtcNow() + TimeSpan.FromDays(28) - TimeSpan.FromMinutes(1),
            near
        );
        Assert.Contains("now+27d23h59m", PlanRenderer.Render(Plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_Step14bAlone_IsSentBehindItsPreconditions()
    {
        var (harness, _) = await RunAsync(steps: ["14.b"]);

        Assert.Equal(["0.a", "0.b", "14.a", "14.a2", "14.b"], harness.Transport.Requests.Where(r => !r.IsCleanup).Select(r => r.Step));
        Assert.Equal(["0.a", "0.b", "14.a", "14.a2"], Plan.Selection(["14.b"]).Added.Select(s => s.Number));
    }

    [Fact]
    public async Task Run_ABanThatIsRefused_DoesNotTryToAddTheUser_AndLiftsNothing()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["14.b"] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "14.c");
        Assert.DoesNotContain(Cleanups(harness), r => r.Path.Contains("/bans/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_APutThatAddsTheMember_IsUndoneByKickingTheAccountDiscordAdded()
    {
        var (harness, outcome) = await RunAsync(replica =>
            replica.Overrides["5.b"] = Replies.Json(
                201,
                new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.OtherBot } }.ToJsonString()
            )
        );

        var kick = Assert.Single(harness.Transport.Requests, r => r.Path == $"/guilds/{Ids.G1}/members/{Ids.OtherBot}" && r.IsCleanup);
        Assert.Equal(HttpMethod.Delete, kick.Method);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task Run_APutThatAnswers204WithNoBody_MeansTheAccountWasAlreadyAMember_AndIsNeverKicked()
    {
        var (harness, _) = await RunAsync(replica => replica.Overrides["5.b"] = Replies.Empty(204));

        Assert.DoesNotContain(Cleanups(harness), r => r.Path == $"/guilds/{Ids.G1}/members/{Ids.OtherBot}");
        Assert.DoesNotContain(harness.Journal.Of("cleanup"), c =>
            c["resource"]!.GetValue<string>().Contains("{added}", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Run_ATimeoutOrAMuteThatDiscordAccepts_IsLifted()
    {
        var (harness, _) = await RunAsync(replica =>
        {
            replica.Overrides["6.a"] = Replies.Json(200, "{}");
            replica.Overrides["7"] = Replies.Json(200, """{"mute":true}""");
        });

        var lifts = Cleanups(harness)
            .Select(r => r.Body)
            .Where(body =>
                body is not null && (body.Contains("mute", StringComparison.Ordinal) || body.Contains("until", StringComparison.Ordinal))
            );
        // 15.a, which the replica accepts, is lifted first: the cleanup runs in reverse.
        Assert.Equal(
            ["""{"communication_disabled_until":null}""", """{"mute":false}""", """{"communication_disabled_until":null}"""],
            lifts
        );
        Assert.Equal("accepted", harness.AlternativeOf("6.a"));
        Assert.Equal("accepted (the fake before PAR-REST-07A)", harness.AlternativeOf("7"));
    }

    [Theory]
    [InlineData("9", 400, "nick", "the form of the body is judged first (the fake before PAR-REST-07B)")]
    [InlineData("19.a", 403, null, "missing access (the fake before PAR-ERR-02A)")]
    public async Task Run_WhatTheFakeAnsweredBefore_IsANamedAlternative(string step, int status, string? field, string label)
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides[step] = field is null
                ? Replies.Json(status, """{"code":50001,"message":"Missing Access"}""")
                : Replies.FormError(field, "BASE_TYPE_BAD_TYPE", "Value must be of type string.")
        );

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task Run_Step9b_SendsABodyThatIsNotJsonToTheUserOfStep9()
    {
        var (harness, _) = await RunAsync();

        Assert.Equal("{", harness.Request("9.b").Body);
        Assert.Equal((HttpMethod.Patch, harness.Request("9").Path), (harness.Request("9.b").Method, harness.Request("9.b").Path));
        Assert.Equal("match", harness.Verdicts()["9.b"]);
    }

    [Fact]
    public async Task Run_Step9b_TheBodyParsedFirst_IsTheFormerFake()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["9.b"] = Replies.Json(400, """{"code":50109,"message":"The request body contains invalid JSON."}""")
        );

        Assert.Equal("mismatch", harness.Verdicts()["9.b"]);
        Assert.Equal("the body is parsed first (the fake before PAR-REST-07B)", harness.AlternativeOf("9.b"));
    }

    [Fact]
    public async Task Run_TheMemberTheRunActsOn_IsReadFirst_SoAMissingMemberShowsUpAtStep0()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["0.a"] = Replies.Json(404, """{"code":10007,"message":"Unknown Member"}""")
        );

        Assert.Equal("mismatch", harness.Verdicts()["0.a"]);
        Assert.Null(harness.AlternativeOf("0.a"));
    }

    [Fact]
    public async Task Run_TheOtherBotIsAMember_SendsNothingAfterTheTwoPreconditions()
    {
        var (harness, _) = await RunAsync(replica =>
            replica.Overrides["0.b"] = Replies.Json(200, $$"""{"user":{"id":"{{Ids.OtherBot}}"} }""")
        );

        Assert.Equal(["0.a", "0.b"], harness.Transport.Requests.Select(r => r.Step));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "0.n");
        Assert.Equal("the user is a member of the guild", harness.AlternativeOf("0.b"));
    }

    [Fact]
    public void Plan_EveryStepThatReplacesTheRolesComesAfterTheyAreRead()
    {
        var numbers = Plan.Steps.Select(s => s.Number).ToList();

        var lastRead = numbers.IndexOf("0.r5");
        Assert.All(new[] { "2.a", "3.b", "13" }, step => Assert.True(numbers.IndexOf(step) > lastRead, step));
        Assert.Contains(Plan.Steps.Single(s => s.Number == "0.a").Observes, o => o.Path == "roles");
    }
}
