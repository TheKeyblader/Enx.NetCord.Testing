using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// UR-176 and UR-192 to UR-194: what keeps a run able to clean up after itself (the plans are data), and the expectations these
/// scenarios add (a list of words, the exact permissions of a role).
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
    [InlineData("2")]
    [InlineData("7")]
    [InlineData("8.b")]
    [InlineData("8.c")]
    [InlineData("8.d")]
    public void Ur192_AStepThatSupposesARemovedPermission_IsHeldUntilTheRolesShowIt(string number) =>
        Assert.NotEmpty(Step(PlanOf("UR-192"), number).Needs ?? []);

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
    public void RolePermissions_AreThoseOfTheNamedRole(string role, string permissions, bool matches)
    {
        var reference = new ScenarioBuilder().Unknown;
        var roles = new JsonArray(new JsonObject { ["id"] = "700", ["permissions"] = permissions });
        var expected = new BodyExpectation("$", Json.RolePermissions(reference, 8));

        Assert.Equal(matches, ExpectationEvaluator.CheckBody(expected, roles, _ => role) is null);
    }
}
