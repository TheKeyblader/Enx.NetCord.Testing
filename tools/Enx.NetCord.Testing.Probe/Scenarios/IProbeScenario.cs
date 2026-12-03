using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>One user-review point as a declarative plan.</summary>
internal interface IProbeScenario
{
    /// <summary>The user-review identifier, for example <c>UR-004</c>.</summary>
    string Id { get; }

    /// <summary>A short title shown by <c>list</c>.</summary>
    string Title { get; }

    /// <summary>Declares fixtures, costs and steps. Never reads the configuration or the network.</summary>
    void Describe(ScenarioBuilder scenario);
}

/// <summary>Builds the plan of a scenario.</summary>
internal static class ScenarioPlans
{
    /// <summary>Runs <see cref="IProbeScenario.Describe"/> and returns the plan; throws <see cref="ScenarioException"/> on a plan error.</summary>
    public static ProbePlan Build(IProbeScenario scenario)
    {
        var builder = new ScenarioBuilder();
        scenario.Describe(builder);
        return builder.Build(scenario.Id, scenario.Title);
    }
}
