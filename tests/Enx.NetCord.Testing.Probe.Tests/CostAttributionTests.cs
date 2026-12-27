using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A quota or an effect is counted in a run only with the steps that cause it.</summary>
public sealed class CostAttributionTests
{
    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

    private static IReadOnlyList<Cost> Costs(ProbePlan plan, params string[] selection) =>
        CostAnalyzer.Analyze(plan, plan.Select(selection)).Declared;

    private static int Quota(IEnumerable<Cost> costs, string name) =>
        costs.OfType<QuotaCost>().Where(q => q.Name == name).Sum(q => q.Amount);

    [Fact]
    public void Merge_AddsTheQuotasOfOneLimit_WritesAnEffectOnce_AndPutsTheNotesLast()
    {
        var merged = Cost.Merge([
            Cost.Note("n"),
            Cost.Quota("a", 1, "x"),
            Cost.Destructive("d"),
            Cost.Quota("a", 2, "x"),
            Cost.Destructive("d"),
            Cost.Quota("a", 5, "y"),
        ]);

        Assert.Equal([Cost.Quota("a", 3, "x"), Cost.Destructive("d"), Cost.Quota("a", 5, "y"), Cost.Note("n")], merged);
    }

    // The example of MP-01X: two role creations, not the four of the whole plan.
    [Fact]
    public void Ur024_APartialRerunCountsItsOwnRoleCreations()
    {
        var plan = PlanOf("UR-024");

        Assert.Equal(2, Quota(Costs(plan, "0", "2", "4"), "guild role creations"));
        Assert.Equal(4, Quota(CostAnalyzer.Analyze(plan).Declared, "guild role creations"));
    }

    // The quota totals of a whole run are those the scenarios declared before they were attributed to steps.
    [Theory]
    [InlineData("UR-004", "channels-create", 19)]
    [InlineData("UR-008", "channels-create", 61)]
    [InlineData("UR-010", "channels-create", 9)]
    [InlineData("UR-078", "guild emoji creates", 5)]
    [InlineData("UR-009", "channels-create", 5)]
    [InlineData("UR-017", "messages-create", 259)]
    [InlineData("UR-033", "global application-command creates", 1)]
    [InlineData("UR-039", "identify", 28)]
    [InlineData("UR-048", "guild command creations of $G1", 24)]
    [InlineData("UR-049", "global application-command creates", 1)]
    [InlineData("UR-051", "guild command creations of $G1", 4)]
    [InlineData("UR-077", "guild emoji creates", 2)]
    [InlineData("UR-077", "application emoji creates", 1)]
    [InlineData("UR-079", "application emoji creates", 2)]
    [InlineData("UR-081", "role creates", 1)]
    [InlineData("UR-081", "guild emoji creates", 1)]
    [InlineData("UR-125", "global application-command creates", 1)]
    [InlineData("UR-135", "global application-command creates", 2)]
    [InlineData("UR-144", "identify", 16)]
    public void WholeRun_KeepsTheTotalOfTheQuota(string id, string name, int total)
    {
        var plan = PlanOf(id);

        Assert.Equal(total, Quota(CostAnalyzer.Analyze(plan).Declared, name));
    }

    [Fact]
    public void Ur039_EachStepCountsItsOwnIdentify()
    {
        var plan = PlanOf("UR-039");

        Assert.All(plan.Steps, step =>
            Assert.Equal((step.Number, step.Exchange?.IdentifyCount ?? 0), (step.Number, Quota(step.Costs, "identify")))
        );
    }

    [Fact]
    public void Ur144_EachStepCountsTheIdentifyItSends()
    {
        var plan = PlanOf("UR-144");

        Assert.All(plan.Steps, step =>
            Assert.Equal((step.Number, CostAnalyzer.Analyze(plan, [step]).Identify), (step.Number, Quota(step.Costs, "identify")))
        );
    }

    [Fact]
    public void Ur017_TheWaitsOfStep3AreOnlyAnnouncedWithIt()
    {
        var plan = PlanOf("UR-017");

        Assert.DoesNotContain("251", Text(plan, "1", "2"), StringComparison.Ordinal);
        Assert.Contains("the 251 messages of step 3", Text(plan, "3"), StringComparison.Ordinal);
    }

    private static string Text(ProbePlan plan, params string[] selection) => CostAnalyzer.Analyze(plan, plan.Select(selection)).Describe();

    [Theory]
    [InlineData("UR-025", "0,1", "0,5")]
    [InlineData("UR-048", "0.b,4", "7")]
    [InlineData("UR-051", "1,2", "5")]
    [InlineData("UR-019", "0,9", "0,2")]
    [InlineData("UR-027", "0,8", "0,3")]
    [InlineData("UR-150", "0,1", "0,151")]
    [InlineData("UR-008", "0,1", "0,2")]
    [InlineData("UR-010", "0.connect,1", "0")]
    public void ADestructiveEffect_IsAnnouncedOnlyWithTheStepsThatCauseIt(string id, string without, string with)
    {
        var plan = PlanOf(id);

        Assert.DoesNotContain(Costs(plan, without.Split(',')), c => c is DestructiveCost);
        Assert.Contains(Costs(plan, with.Split(',')), c => c is DestructiveCost);
    }

    [Fact]
    public void CostsOf_AStepThatIsNotDeclared_IsAPlanError() =>
        Assert.Throws<ScenarioException>(() => ScenarioPlans.Build(new UnknownStep()));

    private sealed class UnknownStep : IProbeScenario
    {
        public string Id => "UR-900";

        public string Title => "a cost on a step that does not exist";

        public void Describe(ScenarioBuilder scenario)
        {
            scenario.CostsOf(Cost.Destructive("x"), "2");
            scenario.Step("1", "wait").Wait(TimeSpan.FromSeconds(1), "nothing");
        }
    }
}
