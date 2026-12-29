using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

    // A name written in full, "…" standing for the run, is one the plan creates: a setup resource or the body of a step.
    [Fact]
    public void Instructions_OfTheCatalog_WriteOnlyNamesThePlanCreates()
    {
        var written = 0;
        var unknown = new List<string>();
        foreach (var plan in ScenarioCatalog.Default.All.Select(ScenarioPlans.Build))
        {
            var created = CreatedNames(plan);
            foreach (var step in plan.Steps.Where(step => step.Human is not null))
            {
                foreach (Match name in Regex.Matches(step.Human!.Instruction.RenderForPlan(), "(probe-ur[0-9a-z-]*-)…"))
                {
                    written++;
                    if (!created.Contains(name.Groups[1].Value + "<run>"))
                    {
                        unknown.Add($"{plan.Id} {step.Number}: {name.Value}");
                    }
                }
            }
        }

        Assert.Empty(unknown);
        Assert.True(written > 20, $"only {written} names were read");
    }

    private static HashSet<string> CreatedNames(ProbePlan plan)
    {
        var requests = plan
            .Setup.Select(setup => setup.Create)
            .Concat(plan.Steps.Select(step => step.Request).OfType<ProbeRequestSpec>())
            .Concat(plan.Steps.SelectMany(step => step.Series?.PerItem ?? []))
            .Where(request => request.Method == HttpMethod.Post || request.Method == HttpMethod.Patch);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in requests)
        {
            var body = request.Body?.ParseForPlan();
            foreach (var item in (body as JsonArray)?.ToArray() ?? [body])
            {
                if (item is JsonObject created && (created["name"] ?? created["thread_name"])?.ToString() is { } name)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    private static bool Named(ProbePlan plan, Ref reference) =>
        reference.Kind == RefKind.Configured || plan.Setup.Any(setup => setup.Reference == reference && setup.Display is not null);
}
