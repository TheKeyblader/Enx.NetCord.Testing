using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur080ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur080GuildStickers());

    [Fact]
    public async Task RunAsync_Ur080_OnlyReadsAndLeavesTheCreationsInconclusive()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.All(harness.Transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Equal(["1", "2", "3"], harness.Verdicts().Where(v => v.Value == "match").Select(v => v.Key).Order());
        Assert.Equal(
            ["4.a", "4.b", "4.c", "4.d", "5", "6"],
            harness.Verdicts().Where(v => v.Value == "inconclusive").Select(v => v.Key).Order()
        );
    }
}
