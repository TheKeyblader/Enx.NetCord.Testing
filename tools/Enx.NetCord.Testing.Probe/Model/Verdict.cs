namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>The outcome of one expectation, and (the worst of them) of one step.</summary>
internal enum Verdict
{
    /// <summary>The observed value equals the expected one.</summary>
    Match,

    /// <summary>The observed value contradicts the expected one.</summary>
    Mismatch,

    /// <summary>The step could not decide, for the reason that is written next to it.</summary>
    Inconclusive,

    /// <summary>A value was recorded without any expectation.</summary>
    Observed,
}

internal static class VerdictExtensions
{
    /// <summary>The name written in the journal.</summary>
    public static string ToJournal(this Verdict verdict) =>
        verdict switch
        {
            Verdict.Match => "match",
            Verdict.Mismatch => "mismatch",
            Verdict.Inconclusive => "inconclusive",
            _ => "observed",
        };

    /// <summary>Parses a journal name; unknown names are inconclusive.</summary>
    public static Verdict FromJournal(string? name) =>
        name switch
        {
            "match" => Verdict.Match,
            "mismatch" => Verdict.Mismatch,
            "observed" => Verdict.Observed,
            _ => Verdict.Inconclusive,
        };

    /// <summary>The worst of several verdicts: a mismatch, then inconclusive, then match, then observed.</summary>
    public static Verdict Worst(IEnumerable<Verdict> verdicts)
    {
        var worst = Verdict.Observed;
        foreach (var verdict in verdicts)
        {
            if (Rank(verdict) > Rank(worst))
            {
                worst = verdict;
            }
        }

        return worst;
    }

    private static int Rank(Verdict verdict) =>
        verdict switch
        {
            Verdict.Mismatch => 3,
            Verdict.Inconclusive => 2,
            Verdict.Match => 1,
            _ => 0,
        };
}
