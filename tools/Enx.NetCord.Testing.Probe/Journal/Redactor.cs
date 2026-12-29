using System.Buffers.Text;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>The three families of tokens the fuse recognizes by shape.</summary>
internal enum TokenFamily
{
    /// <summary>Three base64url segments separated by dots.</summary>
    Bot,

    /// <summary>The prefix <c>aW50ZXJhY3Rpb246</c>, the base64 of <c>interaction:</c>.</summary>
    Interaction,

    /// <summary><c>webhooks/&lt;id&gt;/&lt;token&gt;</c> in a URL or a path.</summary>
    Webhook,
}

/// <summary>
/// The masking of secrets, in three layers (ADR 0015 section 5): a registry of known values, a literal sweep of every
/// line with them, and a fuse that tests the shape of the three families of tokens on what is left.
/// </summary>
internal sealed partial class Redactor
{
    /// <summary>A shorter value cannot be replaced safely wherever it shows: <see cref="PathMasks"/> covers what may be shorter.</summary>
    public const int MinimumSecretLength = 8;

    private const int MinFirstSegmentLength = 23;
    private const int MaxFirstSegmentLength = 27;

    private readonly object _lock = new();
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private List<KeyValuePair<string, string>> _byLength = [];

    /// <summary>
    /// Registers a secret value and returns its alias (<c>&lt;redacted:interaction-token#2&gt;</c>). Registering the same
    /// value again returns the same alias. Must be called <b>before</b> the entry that contains the value is written.
    /// </summary>
    public string Register(string value, string kind)
    {
        CheckValue(value);
        lock (_lock)
        {
            if (_aliases.TryGetValue(value, out var existing))
            {
                return existing;
            }

            var number = _counters.GetValueOrDefault(kind) + 1;
            _counters[kind] = number;
            return Add(value, $"<redacted:{kind}#{number}>");
        }
    }

    /// <summary>
    /// Registers a value derived from a registered one (<see cref="Model.SecretRef.Altered"/>) under the alias of its
    /// origin, suffixed <c>~altered</c>.
    /// </summary>
    public string RegisterAltered(string value, string originAlias)
    {
        CheckValue(value);
        lock (_lock)
        {
            if (_aliases.TryGetValue(value, out var existing))
            {
                return existing;
            }

            return Add(value, originAlias.TrimEnd('>') + "~altered>");
        }
    }

    /// <summary>Replaces every registered value, wherever it is in the text, by its alias.</summary>
    public string Sweep(string text)
    {
        List<KeyValuePair<string, string>> snapshot;
        lock (_lock)
        {
            snapshot = _byLength;
        }

        foreach (var (value, alias) in snapshot)
        {
            if (text.Contains(value, StringComparison.Ordinal))
            {
                text = text.Replace(value, alias, StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>
    /// The fuse: true when the text, which has already been swept, still holds something shaped like a token. A bot-token
    /// shape needs a first segment that decodes to a decimal number (what a real token always has) or a segment with a
    /// character outside letters, so that a stack-trace name made of three long identifiers is not mistaken for one.
    /// </summary>
    public static bool TryFindLeak(string text, out TokenFamily family)
    {
        if (text.Contains("aW50ZXJhY3Rpb246", StringComparison.Ordinal))
        {
            family = TokenFamily.Interaction;
            return true;
        }

        foreach (Match match in WebhookShape().Matches(text))
        {
            if (!match.Groups["token"].Value.StartsWith("<redacted:", StringComparison.Ordinal))
            {
                family = TokenFamily.Webhook;
                return true;
            }
        }

        foreach (Match match in BotShape().Matches(text))
        {
            if (LooksLikeBotToken(match))
            {
                family = TokenFamily.Bot;
                return true;
            }
        }

        family = default;
        return false;
    }

    private static bool LooksLikeBotToken(Match match)
    {
        var first = match.Groups["a"].Value;
        var second = match.Groups["b"].Value;
        var third = match.Groups["c"].Value;
        if (AnySuffixDecodesToDigits(first))
        {
            return true;
        }

        return HasNonLetter(first) || HasNonLetter(second) || HasNonLetter(third);
    }

    /// <summary>
    /// The real first segment may be preceded by letters that the pattern swallowed (<c>"x" + token</c>) or by letters that
    /// shift the base64 alignment, so every suffix of at least 23 characters is read, each from its own start.
    /// </summary>
    internal static bool AnySuffixDecodesToDigits(string segment)
    {
        // An ID has 17 to 20 digits, so its base64url form has 23 to 27 characters: only those suffix lengths can be a real first
        // segment, which keeps the cost constant however long the run of letters is.
        for (var length = Math.Min(segment.Length, MaxFirstSegmentLength); length >= MinFirstSegmentLength; length--)
        {
            if (DecodesToDigits(segment[^length..]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasNonLetter(string segment) => segment.Any(c => !char.IsAsciiLetter(c));

    /// <summary>True when the base64url text, read in whole groups of four characters, decodes to ASCII digits only.</summary>
    internal static bool DecodesToDigits(string segment)
    {
        var whole = segment[..(segment.Length / 4 * 4)];
        if (whole.Length == 0)
        {
            return false;
        }

        try
        {
            var bytes = Base64Url.DecodeFromChars(whole);
            return bytes.Length > 0 && bytes.All(b => b is >= (byte)'0' and <= (byte)'9');
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private string Add(string value, string alias)
    {
        _aliases[value] = alias;
        _byLength = [.. _aliases.OrderByDescending(p => p.Key.Length)];
        return alias;
    }

    private static void CheckValue(string value)
    {
        if (value.Length < MinimumSecretLength)
        {
            throw new ArgumentException(
                $"A secret shorter than {MinimumSecretLength} characters cannot be masked reliably.",
                nameof(value)
            );
        }
    }

    [GeneratedRegex(@"(?<a>[A-Za-z0-9_-]{23,})\.(?<b>[A-Za-z0-9_-]{6,})\.(?<c>[A-Za-z0-9_-]{27,})")]
    private static partial Regex BotShape();

    [GeneratedRegex(@"webhooks/\d+/(?<token>[^/\s""'?{}]{8,})")]
    private static partial Regex WebhookShape();
}
