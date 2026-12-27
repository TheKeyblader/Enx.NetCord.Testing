using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// JSON whose strings hold a surrogate without its pair (<c>\ud800</c>) parses, but reading such a string throws: the evaluation and the
/// filter of the third parties would stop there, on the very answer UR-162 looks for. Each lone escape becomes the six characters it
/// is written with, which a journal shows as such, unlike a character Discord removed or replaced.
/// </summary>
internal static partial class LoneSurrogates
{
    /// <summary>The same JSON text, every string of which can be read.</summary>
    public static string Readable(string text) =>
        text.Contains(@"\u", StringComparison.Ordinal)
            ? Escape().Replace(text, match => match.Groups["lone"].Success ? @"\" + match.Value : match.Value)
            : text;

    // An escaped backslash and a pair are read whole, so that what follows them is not taken for an escape.
    [GeneratedRegex(@"\\\\|\\u[dD][89abAB][0-9a-fA-F]{2}\\u[dD][c-fC-F][0-9a-fA-F]{2}|(?<lone>\\u[dD][89a-fA-F][0-9a-fA-F]{2})")]
    private static partial Regex Escape();
}
