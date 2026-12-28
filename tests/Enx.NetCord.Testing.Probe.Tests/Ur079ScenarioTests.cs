using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur079ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur079ApplicationEmojis());

    [Fact]
    public async Task RunAsync_Ur079AgainstTheHypothesis_MatchesAndDeletesWhatItCreatedOnly()
    {
        var configuration = Ids.ConfigurationWithOtherBot();
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, configuration).Answer, configuration);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.All(harness.Verdicts().Where(v => v.Key != "5"), v => Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal($"/applications/{Ids.OtherBot}/emojis", harness.Request("3.b").Path);
        var cleaned = harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Path).ToList();
        Assert.Equal(2, cleaned.Count);
        Assert.All(cleaned, path => Assert.StartsWith($"/applications/{Ids.App}/emojis/", path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_Ur079_ARenameThatSendsTheUserIsNamed()
    {
        var configuration = Ids.ConfigurationWithOtherBot();
        var replica = new PlanReplica(Scenario, configuration);
        replica.Overrides["4.a2"] = Replies.Json(200, $$"""{"id":"600000000000000050","user":{"id":"{{Ids.Bot}}"} }""");
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("mismatch", harness.Verdicts()["4.a2"]);
        Assert.Equal("user is sent", harness.AlternativeOf("4.a2"));
    }

    [Fact]
    public async Task RunAsync_Ur079WithoutTheOtherBot_LeavesStep3bInconclusive()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal(["3.b", "5"], harness.Verdicts().Where(v => v.Value == "inconclusive").Select(v => v.Key).Order());
    }

    [Fact]
    public void Plan_Ur079_RequiresTheApplicationOnly_AndNamesEveryEmojiForSweep()
    {
        Assert.Equal(["ApplicationId"], Scenario.Requires);
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(Scenario));
        var names = Scenario
            .Steps.Where(s => s.Request?.Body is not null)
            .Select(s => System.Text.Json.Nodes.JsonNode.Parse(s.Request!.Body!.RenderForPlan())!["name"]!.GetValue<string>());
        Assert.All(names, name => Assert.StartsWith("probe_", name, StringComparison.Ordinal));
    }
}
