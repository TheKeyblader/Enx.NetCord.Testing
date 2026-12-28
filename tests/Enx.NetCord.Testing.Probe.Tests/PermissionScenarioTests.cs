using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// UR-176 and UR-192 to UR-194: what keeps a run able to clean up after itself (the plans are data), what keeps a step from matching
/// without its hypothesis being shown, and the expectations these scenarios add (a list of words, exact permissions, a role above
/// another).
/// </summary>
public sealed class PermissionScenarioTests
{
    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

    private static IEnumerable<(ProbeStep Step, ProbeRequestSpec Spec)> Requests(ProbePlan plan) =>
        plan.Steps.SelectMany(step => new[] { step.Request, step.Cleanup }.Where(spec => spec is not null).Select(spec => (step, spec!)));

    private static ProbeStep Step(ProbePlan plan, string number) => plan.Steps.Single(step => step.Number == number);

    [Fact]
    public void Ur192_TheRoleThatDeniesIsTakenBackBeforeAnyChannelOrWebhookIsDeleted()
    {
        var plan = PlanOf("UR-192");
        var steps = plan.Steps.ToList();
        var takenBack = steps.FindIndex(step => step.Cleanup?.Route.Render() == "/guilds/$G1/members/$BOT/roles/{role}");

        // Cleanups run in reverse order of the steps: the one that gives the bot its channels back must be the last registered.
        var lastDeletion = steps.FindLastIndex(step =>
            step.Cleanup?.Route.Render() is { } route
            && (
                route.StartsWith("/channels/{channel", StringComparison.Ordinal)
                    && !route.Contains("/permissions/", StringComparison.Ordinal)
                || route.StartsWith("/webhooks/", StringComparison.Ordinal)
            )
        );

        Assert.True(takenBack > lastDeletion, $"taken back by step {takenBack}, last deletion registered by step {lastDeletion}");
    }

    [Theory]
    [InlineData("UR-192")]
    [InlineData("UR-193")]
    [InlineData("UR-194")]
    public void NoRequest_TakesFromTheBotItsOwnRole_OrDeletesIt(string id) =>
        Assert.DoesNotContain(Requests(PlanOf(id)), r =>
            r.Spec.Method == HttpMethod.Delete && r.Spec.Route.Render().Contains("{botRole}", StringComparison.Ordinal)
        );

    [Fact]
    public void Ur192_TheOnlyKickNamesTheMemberThatDoesNotExist()
    {
        var kicks = Requests(PlanOf("UR-192"))
            .Where(r => r.Spec.Method == HttpMethod.Delete && r.Spec.Route.Template == "/guilds/{}/members/{}")
            .Select(r => r.Spec.Route.Render());

        Assert.Equal(["/guilds/$G1/members/1"], kicks);
    }

    [Theory]
    [InlineData("2", "{noRoles}", "A.2")]
    [InlineData("7", "{noRoles}", "A.2")]
    [InlineData("8.b", "{noChannels}", "B.2")]
    [InlineData("8.c", "{noRoles}", "A.2")]
    [InlineData("8.d", "{noRoles}", "A.2")]
    public void Ur192_AStepThatSupposesARemovedPermission_IsHeldUntilTheRolesShowIt(string number, string capture, string read)
    {
        var plan = PlanOf("UR-192");

        var needed = Assert.Single(Step(plan, number).Needs!, reference => reference.Label == capture);

        Assert.Equal(read, plan.Steps[needed.DefinedAt].Number);
        Assert.True(Assert.Single(plan.Steps[needed.DefinedAt].Captures).OnlyIfMatched);
    }

    [Theory]
    [InlineData("4.a")]
    [InlineData("4.b")]
    [InlineData("4.c")]
    [InlineData("6.a")]
    [InlineData("6.b")]
    [InlineData("6.c")]
    public void Ur192_AHierarchyStep_IsHeldUntilTheRoleIsAboveAndTheBotStillManagesRoles(string number)
    {
        var plan = PlanOf("UR-192");

        var producers = Step(plan, number)
            .Needs!.Where(reference => reference.Label is "{higher}" or "{manages}")
            .Select(reference => plan.Steps[reference.DefinedAt])
            .ToList();

        Assert.Equal(["D.2", "D.3"], producers.Select(step => step.Number));
        Assert.All(producers, step => Assert.True(Assert.Single(step.Captures).OnlyIfMatched));
        var above = Assert.IsType<JsonExpectation.RoleAbove>(Assert.Single(producers[0].Expectation!.Body).Value);
        Assert.Equal(("{role3}", "{botRole}"), (above.Higher.Label, above.Lower.Label));
        Assert.Equal((HttpMethod.Patch, "/guilds/$G1/roles/{role2}"), (producers[1].Request!.Method, producers[1].Request!.Route.Render()));
        Assert.Contains("D.3", plan.Selection(["0", "D", "6", "4", "E"]).Steps.Select(step => step.Number));
    }

    [Theory]
    [InlineData(3, 2, true)]
    [InlineData(2, 2, false)]
    [InlineData(1, 2, false)]
    public void RoleAbove_ComparesThePositions(int higher, int lower, bool matches)
    {
        var builder = new ScenarioBuilder();
        var (first, second) = (builder.User("Operator"), builder.User("Second"));
        var roles = JsonNode.Parse($$"""[{"id": "700", "position": {{higher}} }, {"id": "701", "position": {{lower}} }]""");
        var expected = new BodyExpectation("$", Json.RoleAbove(first, second));
        string? Resolve(Ref reference) => reference == first ? "700" : "701";

        Assert.Equal(matches, ExpectationEvaluator.CheckBody(expected, roles, Resolve) is null);
        // A role that is not listed proves nothing.
        Assert.NotNull(ExpectationEvaluator.CheckBody(expected, new JsonArray(), Resolve));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(false, "match")]
    [InlineData(true, "inconclusive")]
    public async Task Ur193_TheNonMemberOverwrite_IsOnlySentWhenTheOtherBotIsNoMember(bool member, string verdict)
    {
        var plan = PlanOf("UR-193");
        var configuration = Ids.ConfigurationWithOtherBot();
        var replica = new PlanReplica(plan, configuration);
        if (member)
        {
            replica.Overrides["3.0"] = Replies.Json(200, """{"roles":[]}""");
        }

        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(["3.c"]), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal(verdict, harness.Verdicts()["3.c"]);
        Assert.Equal(!member, harness.Transport.Requests.Any(r => !r.IsCleanup && r.Step == "3.c"));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ur194_TheCommandOnTheMember_IsOnlyAskedOnceTheTimeoutIsSet(bool timeoutSet)
    {
        var plan = PlanOf("UR-194");
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient(null, Ids.G1);
        var replica = new PlanReplica(plan, fixture.Configuration);
        if (!timeoutSet)
        {
            replica.Overrides["1.a"] = Replies.Json(403, """{"code":50013}""");
        }

        // The user skips every gesture asked: what counts is whether it is asked at all.
        var lines = System.Threading.Channels.Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var asked = new List<string>();
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                asked.Add(fixture.Runtime.CurrentStep!);
                lines.Writer.TryWrite("skip");
            }
        };

        var running = fixture
            .Runner(replica.Answer)
            .RunAsync(plan, GatewayFixture.Settings(["0", "1"]), TestContext.Current.CancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal(timeoutSet ? ["1.b"] : [], asked);
        Assert.Equal("inconclusive", fixture.Verdicts()["1.b"]);
    }

    [Fact(Timeout = 30_000)]
    public async Task AWaitThatNeedsAMissingCapture_IsNotWaited()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            s.Step("1", "read").Rest(HttpMethod.Get, $"/users/@me").CaptureIfMatched("id", out var me).Expect(Expect.Status(200));
            s.Step("2", "wait").Wait(TimeSpan.FromSeconds(70), "a timeout").Needs(me);
        });
        var harness = ScenarioHarness.Create(_ => Replies.Json(404, "{}"));

        // The clock of the harness never moves: a wait that started would not end.
        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal("inconclusive", harness.Verdicts()["2"]);
    }

    [Theory]
    [InlineData("5.a", """{"unicode_emoji":null}""")]
    [InlineData("5.b", """{"icon":null}""")]
    [InlineData("5.c", """{"colors":{"primary_color":16711680,"secondary_color":null}}""")]
    [InlineData("5.d", """{"colors":{"primary_color":11127295,"secondary_color":null,"tertiary_color":null}}""")]
    public void Ur176_ARoleFieldDiscordDrops_IsNotAMatch(string number, string body)
    {
        var expectation = Step(PlanOf("UR-176"), number).Expectation!;

        var result = ExpectationEvaluator.Evaluate(expectation, Replies.Json(200, body), _ => null);

        Assert.Equal((Verdict.Mismatch, "accepted, the field is ignored"), (result.Verdict, result.Alternative));
    }

    [Fact]
    public void Ur176_TheFeaturesAreOnlyWrittenBehindTheGuard_AndPutBackEmpty()
    {
        var plan = PlanOf("UR-176");
        var writes = Requests(plan).Where(r => r.Spec.Method == HttpMethod.Patch && r.Spec.Route.Render() == "/guilds/$G5").ToList();

        Assert.NotEmpty(writes);
        Assert.All(writes, r => Assert.NotEmpty(r.Step.Needs ?? []));
        Assert.All(plan.Steps.Where(s => s.Cleanup?.Route.Render() == "/guilds/$G5"), s =>
            Assert.Equal("""{"features": []}""", s.Cleanup!.Body!.RenderForPlan())
        );
    }

    [Theory]
    [InlineData("""["NEWS","COMMUNITY"]""", true, "NEWS", true)]
    [InlineData("""["NEWS"]""", true, "NEWS,COMMUNITY", false)]
    [InlineData("""["VERIFIED"]""", false, "NEWS,COMMUNITY", true)]
    [InlineData("""["NEWS"]""", false, "NEWS,COMMUNITY", false)]
    [InlineData("\"NEWS\"", false, "COMMUNITY", false)]
    public void Words_AreReadInAListOfStrings(string features, bool held, string words, bool matches)
    {
        var expected = held ? Json.Includes(words.Split(',')) : Json.Lacks(words.Split(','));
        var body = new JsonObject { ["features"] = JsonNode.Parse(features) };

        Assert.Equal(matches, ExpectationEvaluator.CheckBody(new BodyExpectation("features", expected), body, _ => null) is null);
    }

    [Theory]
    [InlineData("700", "8", true)]
    [InlineData("700", "9", false)]
    [InlineData("701", "8", false)]
    public void ExactPermissions_AreThoseOfTheNamedElement(string role, string permissions, bool matches)
    {
        var reference = new ScenarioBuilder().Unknown;
        var roles = new JsonArray(new JsonObject { ["id"] = "700", ["permissions"] = permissions });
        var expected = new BodyExpectation("$", Json.ExactPermissions(reference, 8));

        Assert.Equal(matches, ExpectationEvaluator.CheckBody(expected, roles, _ => role) is null);
    }
}
