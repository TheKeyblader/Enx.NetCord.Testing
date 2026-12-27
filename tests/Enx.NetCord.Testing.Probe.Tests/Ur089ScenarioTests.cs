using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur089ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur089OwnGestures());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    [Fact]
    public void Catalog_HoldsUr089()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-089"));
    }

    [Fact]
    public void Plan_TheTypingIsLeftToUr017()
    {
        Assert.Equal(StepTrigger.NotAutomated, Step("1").Trigger);
        Assert.Contains("UR-017 --steps 0,4", PlanRenderer.Render(Scenario));
        Assert.Contains(ScenarioPlans.Build(new Ur017Pins()).Steps, s => s.Number == "4.0");
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur089AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var rest = harness.Journal.Of("expectation").Where(e => e["subject"]!.GetValue<string>() == "rest").ToList();
        Assert.Equal(3, rest.Count);
        Assert.All(rest, e => Assert.Equal("match", e["verdict"]!.GetValue<string>()));
        Assert.EndsWith("/reactions/%F0%9F%91%8D/@me", harness.Request("2").Path);
    }

    [Theory]
    [InlineData(""","member":{"user":{"id":"99"}}""", "Match", null)]
    [InlineData("", "Mismatch", "received without member")]
    [InlineData(""","member":{"user":{"id":"99"}},"burst_colors":[]""", "Mismatch", "burst_colors is sent (the fake before PAR-GW-09)")]
    public void Evaluate_OwnReaction_TellsWhetherMemberIsThere(string member, string verdict, string? alternative)
    {
        var evaluation = Evaluate("2", "MESSAGE_REACTION_ADD", Reaction(member));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData("2", "no MESSAGE_REACTION_ADD for the bot's own reaction")]
    [InlineData("3", "no MESSAGE_REACTION_REMOVE for the bot's own reaction")]
    public void Evaluate_NoDispatch_NamesTheSilence(string step, string alternative)
    {
        Assert.Equal(alternative, Evaluate(step).Alternative);
    }

    [Fact]
    public void Evaluate_OwnReactionRemoved_Matches()
    {
        Assert.Equal(Verdict.Match, Evaluate("3", "MESSAGE_REACTION_REMOVE", Reaction(string.Empty)).Verdict);
    }

    private static string Reaction(string extra) =>
        $$"""{"channel_id":"10","message_id":"21","user_id":"99","emoji":{"id":null,"name":"👍"}{{extra}}}""";

    private static GatewayEvaluation Evaluate(string step, string? type = null, string? data = null)
    {
        var message = Step("0.a").Captures[0].Reference!;
        string? Resolve(Ref reference) =>
            reference == message ? "21"
            : reference.Kind == RefKind.Bot ? "99"
            : "10";

        var expectation = Step(step).Dispatches!.Expectation;
        List<CapturedFrame> frames = type is null
            ? []
            : [new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(type, 1, data!)), 1, Dropped: false)];
        return DispatchEvaluator.Evaluate(expectation, frames, DispatchEvaluator.ScopeIds(expectation, r => Resolve(r)!), Resolve);
    }
}
