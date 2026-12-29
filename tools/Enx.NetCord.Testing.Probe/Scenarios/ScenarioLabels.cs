namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>Labels shared by the scenarios, so that the analysis finds the same words everywhere.</summary>
internal static class ScenarioLabels
{
    /// <summary>
    /// Names the alternative that is what the fake answered before <paramref name="task"/> changed it. A result equal to it
    /// means that what the fake was aligned on, an observation or an ADR, does not hold.
    /// </summary>
    public static string FormerFake(string label, string task) => $"{label} (the fake before {task})";

    /// <summary>
    /// Names the alternative that is what the fake answers today where the main expectation is an observation the fake does not
    /// follow yet (<paramref name="task"/> is the pending correction).
    /// </summary>
    public static string CurrentFakeUntil(string label, string task) => $"{label} (current fake, before {task})";

    /// <summary>
    /// Names the alternative that is what a point supposed before the run of <paramref name="date"/> observed otherwise, on a route
    /// the fake did not implement then: no answer of a former fake to name.
    /// </summary>
    public static string FormerHypothesis(string label, string date) => $"{label} (the hypothesis before the run of {date})";
}
