using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// What the console shows a user for a reference of an instruction: the alias of a configured resource, or the name of a
/// resource of the setup. Anything else is shown as a label (<c>{thread2218a}</c>), which the user cannot find.
/// </summary>
public sealed class InstructionTests
{
    [Fact]
    public void Instructions_OfTheCatalog_OnlyHoleWhatTheUserCanFind()
    {
        var unnamed = ScenarioCatalog
            .Default.All.Select(ScenarioPlans.Build)
            .SelectMany(plan =>
                plan.Steps.Where(step => step.Human is not null)
                    .SelectMany(step => step.Human!.Instruction.References.Where(reference => !Named(plan, reference)))
                    .Select(reference => $"{plan.Id} {reference.Label}")
            )
            .Distinct();

        Assert.Empty(unnamed);
    }

    private static bool Named(ProbePlan plan, Ref reference) =>
        reference.Kind == RefKind.Configured || plan.Setup.Any(setup => setup.Reference == reference && setup.Display is not null);
}
