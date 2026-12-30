using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A run that cannot prove anything sends nothing (MP-UR019C): the bot must be in the guilds the plan requires, and a
/// precondition step that does not hold stops the steps after it.
/// </summary>
public sealed class PreconditionTests
{
    private static ProbeRestResponse Preflight(ProbeRestRequest request, params string[] guilds) =>
        request.Path switch
        {
            "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}"""),
            "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
            "/users/@me/guilds" => Replies.Json(200, "[" + string.Join(',', guilds.Select(g => $$"""{"id":"{{g}}"}""")) + "]"),
            _ => Replies.Json(200, "{}"),
        };

    private static (ProbeServices Services, ScriptedConsole Console, ScriptedTransport Transport) Create(
        string directory,
        params string[] guilds
    )
    {
        var console = new ScriptedConsole("y");
        var transport = new ScriptedTransport(request => Preflight(request, guilds));
        var services = TestServices.Create(
            console,
            open: (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport, Ids.ConfigurationWithOtherBot())),
            logDirectory: directory
        );
        return (services, console, transport);
    }

    [Fact]
    public async Task RunAsync_BotNotInARequiredGuild_IsRefusedBeforeAnythingIsAsked()
    {
        using var directory = new TempDirectory();
        var (services, console, transport) = Create(directory.Path);

        var code = await ProbeApp.RunAsync(["run", "UR-019"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("the bot is not a member of $G1", console.Text);
        Assert.Empty(console.Prompts);
        Assert.Equal(["/users/@me", "/applications/@me", "/users/@me/guilds"], transport.Requests.Select(r => r.Path));
    }

    [Theory]
    [InlineData("UR-001")]
    [InlineData("UR-002")]
    [InlineData("UR-019")]
    public async Task RunAsync_BotInTheGuildThePlanNeedsWithoutIt_IsRefused(string scenario)
    {
        using var directory = new TempDirectory();
        var (services, console, transport) = Create(directory.Path, Ids.G1, Ids.G2);

        var code = await ProbeApp.RunAsync(["run", scenario], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains($"the bot is a member of $G2, which {scenario} needs without the bot", console.Text);
        Assert.Empty(console.Prompts);
        Assert.All(transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Equal(3, transport.Requests.Count);
    }

    [Fact]
    public void GuildsWithoutBot_AreDeclaredByTheScenariosThatNeedG2WithoutTheBot()
    {
        var plans = ScenarioCatalog.Default.All.Select(ScenarioPlans.Build).ToList();

        Assert.Equal(
            ["UR-001", "UR-002", "UR-019", "UR-025", "UR-048", "UR-125", "UR-135", "UR-144"],
            plans.Where(p => p.GuildsWithoutBot.Count > 0).Select(p => p.Id).Order()
        );
        Assert.All(plans.Where(p => p.GuildsWithoutBot.Count > 0), p => Assert.Equal(["Guilds:G2"], p.GuildsWithoutBot));
        Assert.All(plans, p => Assert.DoesNotContain("Guilds:G2", p.GuildsWithBot));
    }

    [Theory]
    [InlineData(404, """{"code":10007,"message":"Unknown Member"}""")]
    [InlineData(200, """{"user":{"id":"999"},"roles":[]}""")]
    public async Task RunAsync_PreconditionThatDoesNotHold_SendsNoneOfTheStepsAfterIt(int status, string body)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-019")!);
        var configuration = Ids.ConfigurationWithOtherBot();
        var replica = new PlanReplica(plan, configuration);
        replica.Overrides["0.a"] = Replies.Json(status, body);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed);
        Assert.Equal("0.a", Assert.Single(harness.Transport.Requests).Step);
        Assert.Equal(1, outcome.Counts["mismatch"]);
        Assert.Equal(plan.Steps.Count - 1, outcome.Counts["inconclusive"]);
        var ends = harness.Journal.Of("step.end").ToDictionary(e => e["step"]!.GetValue<string>());
        Assert.Equal("not sent: the precondition step 0.a did not hold", ends["1.a"]["reason"]!.GetValue<string>());
        Assert.StartsWith("not automated:", ends["4"]["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_PreconditionThatIsInconclusive_SendsNoneOfTheStepsAfterIt()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-019")!);
        var configuration = Ids.ConfigurationWithOtherBot();
        var replica = new PlanReplica(plan, configuration);
        replica.Overrides["0.a"] = Replies.Json(500, """{"message":"Internal Server Error"}""");
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("0.a", Assert.Single(harness.Transport.Requests).Step);
        Assert.Equal(0, outcome.Counts["mismatch"]);
        Assert.Equal(plan.Steps.Count, outcome.Counts["inconclusive"]);
    }

    [Fact]
    public async Task DoctorAsync_PlanTheRunWouldRefuse_IsNotSaidRunnable()
    {
        using var directory = new TempDirectory();
        var (services, console, _) = Create(directory.Path, Ids.G1, Ids.G2);

        await ProbeApp.RunAsync(["doctor"], services, TestContext.Current.CancellationToken);

        Assert.Contains("warn  the bot is a member of $G2, which UR-001 needs without the bot", console.Text);
        Assert.DoesNotContain("ok    UR-001 can run", console.Text);
        Assert.Contains("ok    UR-009 can run", console.Text);
    }

    [Fact]
    public void Selection_DependencyThatIsNotSent_IsSaidWithWhy()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var guild = s.Guild("G1");
            s.Step("1", "create").Rest(HttpMethod.Post, $"/guilds/{guild}/roles").Capture("id", out var role);
            s.Step("2.0", "guard").Rest(HttpMethod.Get, $"/guilds/{guild}/roles/{role}").Expect(Expect.Status(200)).Precondition();
            s.Step("3", "use").Rest(HttpMethod.Get, $"/guilds/{guild}/roles").Needs(role);
        });

        var selection = plan.Selection(["3"]);

        Assert.Equal("left out: 1 (not a read), 2.0 (needs 1)", selection.LeftOutLine);
        Assert.Equal(["3"], selection.Steps.Select(step => step.Number));
        Assert.Contains(selection.LeftOutLine!, Enx.NetCord.Testing.Probe.Plan.PlanRenderer.Render(plan, ["3"]));
        Assert.Null(plan.Selection(["1", "3"]).LeftOutLine);
    }

    [Fact]
    public void Precondition_IsShownByPlanAndGuardsOnlyTheDeclaredSteps()
    {
        var marked = ScenarioCatalog
            .Default.All.Select(ScenarioPlans.Build)
            .SelectMany(p => p.Steps.Where(s => s.Precondition).Select(s => (p.Id, s.Number)));

        Assert.Equal(
            [
                ("UR-001", "11.0"),
                ("UR-003", "3.0"),
                ("UR-019", "0.a"),
                ("UR-019", "0.b"),
                ("UR-019", "14.a"),
                ("UR-019", "14.a2"),
                ("UR-019", "14.b"),
                ("UR-027", "0.a"),
                ("UR-027", "0.b"),
                ("UR-028", "0.a"),
                ("UR-030", "0.a"),
                ("UR-030", "3.a"),
                ("UR-033", "3.dm"),
                ("UR-033", "3.global"),
                ("UR-043", "4"),
                ("UR-044", "0.guild"),
                ("UR-048", "0.a"),
                ("UR-049", "0.global"),
                ("UR-051", "0.a"),
                ("UR-052", "4.0"),
                // The twenty reactions that fill the message: the last step of the plan needs them.
                .. Enumerable.Range(0, 20).Select(i => ("UR-077", "7." + (char)('a' + i))),
                ("UR-125", "0.app"),
                ("UR-125", "0.g2"),
                ("UR-125", "0.global"),
                ("UR-125", "0.dm"),
                // The state of MESSAGE_CONTENT in the portal: enabled for a to j and before k to m, then disabled.
                ("UR-128", "0.flags"),
                ("UR-128", "k.0"),
                ("UR-128", "k.off2"),
                ("UR-135", "0.app"),
                ("UR-135", "0.g2"),
                ("UR-135", "1.a"),
                ("UR-135", "0.global01"),
                ("UR-135", "0.global1"),
                ("UR-135", "0.g1cmd"),
                ("UR-144", "0.b"),
                ("UR-145", "0.g"),
                ("UR-145", "0.a"),
                ("UR-150", "0.g1"),
                ("UR-150", "0.g2"),
                ("UR-150", "0.a"),
                ("UR-153", "2.b"),
                ("UR-161", "1"),
                ("UR-163", "0.a"),
                ("UR-163", "0.b"),
                ("UR-163", "2.0"),
                ("UR-192", "0.b"),
                ("UR-193", "0.b"),
                ("UR-193", "3.0"),
                ("UR-193", "1.0"),
                ("UR-204", "7.w"),
                ("UR-205", "221.8w"),
                ("UR-206", "6.w"),
                ("UR-207", "5.c"),
                ("UR-209", "0.b"),
                ("UR-210", "0.b"),
                ("UR-212", "0.b"),
                ("UR-213", "0.b"),
                ("UR-214", "0.b"),
                ("UR-214", "0.c"),
                ("UR-215", "3"),
                ("UR-216", "0.b"),
                // UR-226: the witness; UR-228: the guards of the roles the run hides channels with, as UR-214.
                ("UR-226", "0.w"),
                ("UR-228", "0.b"),
                ("UR-228", "0.c"),
                ("UR-230", "0.m"),
            ],
            marked.OrderBy(m => m.Id, StringComparer.Ordinal)
        );
        Assert.Contains(
            "precondition: the steps after it are sent only if it matches",
            Enx.NetCord.Testing.Probe.Plan.PlanRenderer.Render(ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-019")!))
        );
    }
}
