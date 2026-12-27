using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The costs a plan declares, wherever it declares them.</summary>
internal static class PlanCosts
{
    /// <summary>What is declared for a run of every step of the plan, the steps sent on request included.</summary>
    public static IReadOnlyList<Cost> AllCosts(this ProbePlan plan) => CostAnalyzer.Analyze(plan, plan.Steps).Declared;
}
