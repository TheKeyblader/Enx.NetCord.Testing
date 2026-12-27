namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>Labels shared by the scenarios, so that the analysis finds the same words everywhere.</summary>
internal static class ScenarioLabels
{
    /// <summary>
    /// Names the alternative that is what the fake answered before <paramref name="task"/> changed it. A result equal to it
    /// means that the observation the fake was aligned on does not hold any more.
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

    /// <summary>
    /// Names the alternative that is what the fake answers today on a route under <c>/guilds/{guild_id}</c> (E2 of amendment 05C
    /// of ADR 0005), whose route scope is PAR-ERR-03D. A result equal to the main expectation means the fake must change; a
    /// result equal to this alternative means E2 is wrong for that route.
    /// </summary>
    public static string CurrentFakeGuild(string label) => CurrentFakeUntil(label, "PAR-ERR-03D");
}
