using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur081ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur081ExpressionEvents());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static GatewayEvaluation Evaluate(string step, params (string Type, string Data)[] dispatches)
    {
        var expectation = Step(step).Dispatches!.Expectation;
        var frames = dispatches
            .Select((d, i) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(d.Type, i + 1, d.Data)), i + 1, Dropped: false))
            .ToList();
        return DispatchEvaluator.Evaluate(expectation, frames, DispatchEvaluator.ScopeIds(expectation, _ => "10"), _ => "10");
    }

    [Fact]
    public async Task RunAsync_Ur081WithoutGateway_DeletesTheRoleAndTheEmojiItCreated()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var cleaned = harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Path).ToList();
        Assert.Equal(2, cleaned.Count);
        Assert.Contains(cleaned, path => path.Contains("/roles/", StringComparison.Ordinal));
        Assert.Contains(cleaned, path => path.Contains("/emojis/", StringComparison.Ordinal));
        // Without the human upload, the reads of the sticker are not sent.
        Assert.Equal("inconclusive", harness.Verdicts()["7.b"]);
    }

    [Theory]
    [InlineData("""{"guild_id":"10","emojis":[{"id":"11"}]}""", "Match", null)]
    [InlineData("""{"guild_id":"10","emojis":[{"id":"11","user":{"id":"12"}}]}""", "Mismatch", "emojis with their user")]
    public void Evaluate_GuildEmojisUpdate_TellsWhetherTheUserIsThere(string payload, string verdict, string? alternative)
    {
        var evaluation = Evaluate("2", ("GUILD_EMOJIS_UPDATE", payload));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("8")]
    public void Evaluate_NoEmojisUpdate_IsWhatTheFakeDidBeforeItPublishedIt(string step) =>
        Assert.Equal("no event (the fake before M3-03E)", Evaluate(step).Alternative);

    [Fact]
    public void Evaluate_AfterTheRoleIsDeleted_AnEmojiUpdateIsNamed()
    {
        var deleted = ("GUILD_ROLE_DELETE", """{"guild_id":"10","role_id":"11"}""");

        Assert.Equal("Match", Evaluate("4", deleted).Verdict.ToString());
        Assert.Equal("Mismatch", Evaluate("4").Verdict.ToString());
        Assert.Equal(
            "GUILD_EMOJIS_UPDATE follows",
            Evaluate("4", deleted, ("GUILD_EMOJIS_UPDATE", """{"guild_id":"10","emojis":[]}""")).Alternative
        );
    }

    [Fact]
    public void Plan_Ur081_UsesTheSameImageAsTheOtherPoints_AndRequiresTheOperator()
    {
        Assert.Contains(EmojiImages.Png, Step("2").Request!.Body!.RenderForPlan(), StringComparison.Ordinal);
        Assert.Equal(["Guilds:G1", "Users:Operator"], Scenario.Requires);
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(Scenario));
    }
}
