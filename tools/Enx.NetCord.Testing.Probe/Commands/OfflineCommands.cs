using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Commands;

/// <summary><c>list</c>, <c>plan</c> and <c>report</c>: no network, no configuration, no token.</summary>
internal static class OfflineCommands
{
    /// <summary><c>list</c>: every scenario, its prerequisites and its costs.</summary>
    public static int List(ProbeServices services)
    {
        services.Console.WriteLine("scenario  title / requires / costs");
        foreach (var scenario in services.Catalog.All)
        {
            var plan = ScenarioPlans.Build(scenario);
            services.Console.WriteLine($"{plan.Id}   {plan.Title}");
            services.Console.WriteLine($"          requires  {(plan.Requires.Count == 0 ? "nothing" : string.Join("  ", plan.Requires))}");
            services.Console.WriteLine($"          costs     {CostAnalyzer.Analyze(plan).Describe()}");
        }

        return ExitCodes.Completed;
    }

    /// <summary><c>plan</c>: the dry run of one scenario.</summary>
    public static int Plan(PlanArgs args, ProbeServices services) => RenderPlan(args.ScenarioId, args.Steps, services);

    /// <summary>The plan of a scenario with an optional step selection (shared with <c>run --dry-run</c>).</summary>
    public static int RenderPlan(string scenarioId, IReadOnlyList<string>? steps, ProbeServices services)
    {
        if (services.Catalog.Find(scenarioId) is not { } scenario)
        {
            throw new ProbeRefusalException($"unknown scenario '{scenarioId}'; `list` shows the known ones");
        }

        ProbePlan plan;
        try
        {
            plan = ScenarioPlans.Build(scenario);
        }
        catch (ScenarioException exception)
        {
            throw new ProbeRefusalException($"plan error in {scenarioId}: {exception.Message}");
        }

        if (plan.UnknownSteps(steps) is { Count: > 0 } unknown)
        {
            throw new ProbeRefusalException($"{scenarioId} has no step {string.Join(", ", unknown)}");
        }

        services.Console.WriteLine(PlanRenderer.Render(plan, steps).TrimEnd('\n'));
        return ExitCodes.Completed;
    }

    /// <summary><c>report</c>: regenerates the Markdown summary next to the journal.</summary>
    public static int Report(ReportArgs args, ProbeServices services)
    {
        if (!File.Exists(args.JournalPath) || !args.JournalPath.EndsWith(".jsonl", StringComparison.Ordinal))
        {
            throw new ProbeRefusalException($"'{args.JournalPath}' is not a .jsonl journal that exists");
        }

        var summary = SummaryWriter.Build(File.ReadLines(args.JournalPath));
        var target = Path.ChangeExtension(args.JournalPath, ".md");
        File.WriteAllText(target, summary);
        services.Console.WriteLine($"summary written to {target}");
        foreach (var line in UndoList.Lines(UndoList.Read(SummaryWriter.Parse(File.ReadLines(args.JournalPath)))))
        {
            services.Console.WriteLine(line);
        }

        return ExitCodes.Completed;
    }
}
