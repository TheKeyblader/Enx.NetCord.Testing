namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>Labels shared by the scenarios, so that the analysis finds the same words everywhere.</summary>
internal static class ScenarioLabels
{
    /// <summary>
    /// Names the alternative that is what the fake answers today where the main expectation is the target of amendment 05C of
    /// ADR 0005 (the routes have no route scope yet, so the fake validates the body before it looks for the channel). A result
    /// equal to the main expectation means the fake must change (PAR-ERR-03C/D); a result equal to this alternative means the
    /// extrapolation (E1, E4, E7) is wrong and the current fake is right.
    /// </summary>
    public static string CurrentFake(string label) => $"{label} (current fake, before PAR-ERR-03C)";

    /// <summary>
    /// The same for the routes under <c>/guilds/{guild_id}</c> (E2): their route scope is PAR-ERR-03D, not PAR-ERR-03C. A result
    /// equal to the main expectation means the fake must change (PAR-ERR-03D); a result equal to this alternative means E2 is
    /// wrong for that route.
    /// </summary>
    public static string CurrentFakeGuild(string label) => $"{label} (current fake, before PAR-ERR-03D)";
}
