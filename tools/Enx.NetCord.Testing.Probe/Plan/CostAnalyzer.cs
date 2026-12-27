using System.Globalization;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Plan;

/// <summary>What a plan costs: derived from the steps, plus what the scenario declares.</summary>
/// <param name="Requests">REST requests, setup and cleanup included.</param>
/// <param name="Waits">Total of the announced waits.</param>
/// <param name="Identify"><c>IDENTIFY</c> frames the plan sends (none before the Gateway steps exist).</param>
/// <param name="Gestures">Human gestures the plan asks for.</param>
/// <param name="ApplicationEffects">Effects at the application scope (global commands, the bot profile).</param>
/// <param name="Declared">Quotas, destructive effects and notes the scenario declares.</param>
internal sealed record CostSummary(
    int Requests,
    TimeSpan Waits,
    int Identify,
    int Gestures,
    IReadOnlyList<string> ApplicationEffects,
    IReadOnlyList<Cost> Declared
)
{
    /// <summary>The messages sent with real mentions and who they mention, or <see langword="null"/>.</summary>
    public string? RealMentions { get; init; }

    /// <summary>What the run may leave for the user to undo, in the order of the list.</summary>
    public IReadOnlyList<ManualUndo> Undos { get; init; } = [];

    /// <summary>The estimated duration: half a second per request (pacing and latency), plus the waits.</summary>
    public TimeSpan EstimatedDuration => TimeSpan.FromSeconds(Requests * 0.5) + Waits;

    /// <summary>True when the confirmation must be the typed scenario identifier (ADR 0015 section 7.7).</summary>
    public bool RequiresTypedConfirmation =>
        Declared.Any(cost => cost is not NoteCost) || ApplicationEffects.Count > 0 || Waits > TimeSpan.FromMinutes(2);

    /// <summary>The cost line of <c>plan</c>, <c>list</c> and the confirmation.</summary>
    public string Describe()
    {
        var seconds = Math.Ceiling(EstimatedDuration.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        var counts = $"{Requests} requests, about {seconds} s, {Identify} IDENTIFY";
        var notable = new List<string>();
        notable.AddRange(Declared.Select(c => c.Describe()));
        notable.AddRange(ApplicationEffects.Select(e => "application effect: " + e));
        if (RealMentions is { } mentions)
        {
            notable.Add(mentions);
        }

        if (Undos.Count > 0)
        {
            var listed = Undos.Select((undo, index) => $"({(index + 1).ToString(CultureInfo.InvariantCulture)}) {undo.Gesture}");
            notable.Add($"TO UNDO BY HAND, listed again when the run stops: {string.Join(", ", listed)}");
        }

        if (Gestures > 0)
        {
            notable.Add($"{Gestures} human gesture(s)");
        }

        if (Waits > TimeSpan.Zero)
        {
            notable.Add($"waits {Math.Ceiling(Waits.TotalSeconds).ToString(CultureInfo.InvariantCulture)} s");
        }

        return notable.Count == 0 ? $"none ({counts})" : $"{string.Join("; ", notable)} ({counts})";
    }
}

/// <summary>Derives the cost of a plan.</summary>
internal static class CostAnalyzer
{
    /// <summary>The cost of a run of the whole plan, the steps sent on request left out.</summary>
    public static CostSummary Analyze(ProbePlan plan) => Analyze(plan, plan.Select(null));

    /// <summary>
    /// Counts what a run of these steps does and collects what is declared for it: what the scenario declares, which stands whatever
    /// the steps, and what these steps declare. The setup of the plan always runs.
    /// </summary>
    public static CostSummary Analyze(ProbePlan plan, IReadOnlyList<ProbeStep> steps)
    {
        var requests = plan.Setup.Count * 2;
        var waits = TimeSpan.Zero;
        var effects = new List<string>();

        var identify = 0;
        var gestures = 0;
        foreach (var step in steps)
        {
            // How long a gesture takes is the user's: it is counted, never added to the estimated duration.
            gestures += step.Trigger == StepTrigger.Human ? 1 : 0;

            if (step.Trigger == StepTrigger.Wait)
            {
                waits += step.WaitDuration;
            }

            if (step.Trigger == StepTrigger.Connect)
            {
                identify += step.Handle!.Shards;
            }

            identify += step.Exchange?.IdentifyCount ?? 0;

            // A window of dispatches lasts at least its silence; an exchange waits for what it provokes.
            if (step.Trigger != StepTrigger.NotAutomated)
            {
                waits += step.Dispatches?.Expectation.Quiet ?? TimeSpan.Zero;
            }

            waits += step.Exchange is { } exchange
                ? exchange.Actions.OfType<RawAction.Collect>().Aggregate(TimeSpan.Zero, (sum, c) => sum + c.Duration)
                    + exchange
                        .Actions.OfType<RawAction.Expect>()
                        .Where(e => e.Expectation.Kind == FrameKind.Quiet)
                        .Aggregate(TimeSpan.Zero, (sum, e) => sum + e.Expectation.Duration)
                : TimeSpan.Zero;

            if (step.Cleanup is not null)
            {
                requests++;
            }

            if (step.Series is { } series)
            {
                requests += series.Count - 1 + series.CleanupEach.Count;
            }

            if (step.Request is { } request)
            {
                requests++;
                if (ApplicationEffect(request) is { } effect)
                {
                    effects.Add($"step {step.Number}: {effect}");
                }
            }
        }

        // Two IDENTIFY are 5.5 s apart: the wait is part of the announced waits.
        var spacing = identify > 1 ? GatewaySettings.DefaultSpacing * (identify - 1) : TimeSpan.Zero;
        return new CostSummary(
            requests,
            waits + spacing,
            identify,
            gestures,
            effects,
            Cost.Merge([.. plan.DeclaredCosts, .. steps.SelectMany(s => s.Costs)])
        )
        {
            RealMentions = RealMentions(steps),
            Undos = [.. plan.Undos.Where(undo => undo.Prepared || steps.Any(s => s.Undos?.Leaves.Contains(undo) == true))],
        };
    }

    // Announced before the confirmation (ADR 0015, amendment 15F); on its own it does not ask for the typed identifier.
    private static string? RealMentions(IReadOnlyList<ProbeStep> steps)
    {
        var requests = steps
            .Select(step => step.Request)
            .Where(request => request?.Exemption?.Kind == GuardExceptionKind.RealMentions)
            .ToList();
        if (requests.Count == 0)
        {
            return null;
        }

        var messages = requests.Count(request => request!.Method == HttpMethod.Post);
        var accounts = requests.SelectMany(request => request!.Exemption!.Accounts.Select(a => a.Label)).Distinct().Order();
        return $"real mentions: {messages.ToString(CultureInfo.InvariantCulture)} messages, {string.Join(", ", accounts)}";
    }

    private static string? ApplicationEffect(ProbeRequestSpec request)
    {
        if (request.Method == HttpMethod.Get)
        {
            return null;
        }

        var template = request.Route.Template;
        if (template.StartsWith("/applications/", StringComparison.Ordinal) && template.Contains("/commands", StringComparison.Ordinal))
        {
            return $"{request.Method} {template}";
        }

        return template is "/users/@me" or "/applications/@me" ? $"{request.Method} {template}" : null;
    }
}
