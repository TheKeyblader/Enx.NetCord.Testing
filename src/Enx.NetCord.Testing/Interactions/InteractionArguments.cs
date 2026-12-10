using System.Globalization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Interactions;

/// <summary>
/// Checks the arguments of the interaction requests, without reading the state (ADR 0007, § 1, "Validation"): a fault here is an
/// <see cref="ArgumentException"/> at the fluent call.
/// </summary>
internal static class InteractionArguments
{
    /// <summary>The longest string value of an option (<c>max_length</c> is at most 6000, <c>application-commands.mdx</c>).</summary>
    internal const int MaxStringLength = 6000;

    /// <summary>The largest magnitude of an integer option: any integer between -2^53+1 and 2^53-1.</summary>
    internal const long MaxSafeInteger = (1L << 53) - 1;

    /// <summary>The largest magnitude of a number option: any double between -2^53 and 2^53.</summary>
    internal const double MaxNumber = 9007199254740992d;

    /// <summary>The default locale of an invoking user.</summary>
    internal const string DefaultLocale = "en-US";

    /// <summary>The locales Discord accepts (<c>reference.mdx</c>, "Locales").</summary>
    private static readonly HashSet<string> Locales = new(StringComparer.Ordinal)
    {
        "id", "da", "de", "en-GB", "en-US", "es-ES", "es-419", "fr", "hr", "it", "lt", "hu", "nl", "no", "pl", "pt-BR", "ro", "fi",
        "sv-SE", "vi", "tr", "cs", "el", "bg", "ru", "uk", "hi", "th", "zh-CN", "ja", "zh-TW", "ko",
    };

    /// <summary>Splits a slash command path into command, group and subcommand, each checked against Discord's name rule.</summary>
    /// <param name="path">One to three names separated by one space.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The command name, the group or <see langword="null"/>, the subcommand or <see langword="null"/>.</returns>
    internal static (string Command, string? Group, string? Subcommand) ParseCommandPath(string path, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(path, parameterName);

        var segments = path.Split(' ');
        if (segments.Length > 3)
        {
            throw new ArgumentException(
                $"A slash command path has one to three names (command, group, subcommand); '{path}' has {segments.Length}.", parameterName);
        }

        foreach (var segment in segments)
        {
            ValidateName(segment, parameterName);
        }

        return segments.Length switch
        {
            1 => (segments[0], null, null),
            2 => (segments[0], null, segments[1]),
            _ => (segments[0], segments[1], segments[2]),
        };
    }

    /// <summary>
    /// Checks a <c>CHAT_INPUT</c> command or option name: 1 to 32 characters among <c>-</c>, <c>_</c>, letters, numbers and the
    /// Devanagari and Thai scripts, in lowercase when a letter has a lowercase variant (<c>application-commands.mdx</c>, naming).
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The name.</returns>
    internal static string ValidateName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);

        if (name.Length is < 1 or > 32)
        {
            throw new ArgumentException($"A command or option name has 1 to 32 characters; '{name}' has {name.Length}.", parameterName);
        }

        foreach (var c in name)
        {
            if (!IsNameCharacter(c))
            {
                throw new ArgumentException(
                    $"'{name}' is not a valid command or option name: '{c}' is not allowed (letters, numbers, '-' and '_').", parameterName);
            }

            if (char.ToLowerInvariant(c) != c)
            {
                throw new ArgumentException($"'{name}' is not a valid command or option name: Discord requires lowercase letters.", parameterName);
            }
        }

        return name;
    }

    /// <summary>
    /// Checks a <c>USER</c> or <c>MESSAGE</c> command name: 1 to 32 characters, mixed case and spaces allowed (<c>application-commands.mdx</c>,
    /// naming), not only white space.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The name.</returns>
    internal static string ValidateContextMenuName(string name, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(name, parameterName);

        if (name.Length is < 1 or > 32)
        {
            throw new ArgumentException($"A user or message command name has 1 to 32 characters; '{name}' has {name.Length}.", parameterName);
        }

        return !string.IsNullOrWhiteSpace(name)
            ? name
            : throw new ArgumentException("A user or message command name is not only white space.", parameterName);
    }

    /// <summary>
    /// Checks the partial input of an autocompletion against its option type (<c>application-commands.mdx</c>, "Autocomplete": partial strings,
    /// never invalid numbers; the client validates before sending): a string of at most 6000 characters; for an integer, empty or an integer
    /// in invariant notation; for a number, empty or a finite number in invariant notation.
    /// </summary>
    /// <param name="input">The partial input.</param>
    /// <param name="type">The option type: <see cref="InteractionOptionType.String"/>, <see cref="InteractionOptionType.Integer"/> or <see cref="InteractionOptionType.Number"/>.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The input.</returns>
    internal static string ValidateAutocompleteInput(string input, int type, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(input, parameterName);

        var valid = type switch
        {
            InteractionOptionType.String => input.Length <= MaxStringLength,
            InteractionOptionType.Integer => input.Length == 0
                || (long.TryParse(input, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                    && integer is <= MaxSafeInteger and >= -MaxSafeInteger),
            _ => input.Length == 0
                || (double.TryParse(input, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                    && Math.Abs(number) <= MaxNumber),
        };

        return valid
            ? input
            : throw new ArgumentException(type == InteractionOptionType.String
                ? $"The partial input of a string option has at most {MaxStringLength} characters."
                : $"'{input}' is not a partial input Discord sends for this option type: the client only sends valid numbers.", parameterName);
    }

    /// <summary>Checks a locale against the list Discord accepts.</summary>
    /// <param name="locale">The locale.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The locale.</returns>
    internal static string ValidateLocale(string locale, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(locale, parameterName);
        return Locales.Contains(locale)
            ? locale
            : throw new ArgumentException($"'{locale}' is not a Discord locale (such as en-US, fr or pt-BR).", parameterName);
    }

    /// <summary>Checks that an ID names something: a snowflake is never zero.</summary>
    /// <param name="id">The ID.</param>
    /// <param name="parameterName">The parameter name for exceptions.</param>
    /// <returns>The ID.</returns>
    internal static ulong ValidateId(ulong id, string parameterName)
        => id != 0 ? id : throw new ArgumentOutOfRangeException(parameterName, id, "A snowflake is never zero.");

    private static bool IsNameCharacter(char c)
    {
        if (c is '-' or '_' || char.IsLetterOrDigit(c))
        {
            return true;
        }

        // \p{N} also holds letter numbers and other numbers; the combining marks of the Devanagari (U+0900-U+097F) and Thai
        // (U+0E00-U+0E7F) scripts are not letters.
        return c is (>= 'ऀ' and <= 'ॿ') or (>= '฀' and <= '๿')
            || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;
    }
}
