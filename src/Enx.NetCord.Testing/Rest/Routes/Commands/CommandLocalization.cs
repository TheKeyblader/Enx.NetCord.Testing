using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Commands;

/// <summary>
/// What a read writes of the localizations of a command (<c>application-commands.mdx</c>, "Retrieving localized commands"): either the full
/// <c>*_localizations</c> dictionaries, or, on the list routes without <c>with_localizations</c>, only the <c>*_localized</c> text of the
/// requester's locale and no dictionary.
/// </summary>
internal readonly record struct CommandLocalization
{
    /// <summary>Gets the choice of every route but the list ones, and of a list asked <c>with_localizations</c>: the dictionaries, no <c>*_localized</c>.</summary>
    public static CommandLocalization Full { get; } = new() { WithDictionaries = true };

    /// <summary>Gets whether the full dictionaries are written.</summary>
    public bool WithDictionaries { get; init; }

    /// <summary>Gets the locale of the requester, or <see langword="null"/>; only read when the dictionaries are not written.</summary>
    public string? Locale { get; init; }

    /// <summary>Returns the dictionary to write for a field, or <see langword="null"/> when none is written.</summary>
    /// <param name="localizations">The stored localizations of the field.</param>
    /// <returns>The dictionary.</returns>
    public Dictionary<string, string>? DictionaryOf(EquatableArray<LocalizedText>? localizations)
        => WithDictionaries && localizations is { } entries
            ? entries.ToDictionary(entry => entry.Locale, entry => entry.Text, StringComparer.Ordinal)
            : null;

    /// <summary>
    /// Returns the text of a field in the requester's locale (a case-insensitive match on the locale code), or <see langword="null"/> when the
    /// dictionaries are written, no locale was asked, or the field has no entry for it: the docs then write no <c>*_localized</c>.
    /// </summary>
    /// <param name="localizations">The stored localizations of the field.</param>
    /// <returns>The text.</returns>
    public string? Localized(EquatableArray<LocalizedText>? localizations)
    {
        if (WithDictionaries || Locale is not { } locale || localizations is not { } entries)
        {
            return null;
        }

        foreach (var entry in entries)
        {
            if (string.Equals(entry.Locale, locale, StringComparison.OrdinalIgnoreCase))
            {
                return entry.Text;
            }
        }

        return null;
    }
}
