using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The rules about command and option names that both the structural validators (a name sent whole) and the state (a name patched on a
/// command whose type only the state knows) apply. Pure functions: nothing here reads the state.
/// </summary>
internal static partial class CommandRules
{
    /// <summary>The shortest name of a command or an option.</summary>
    internal const int NameMinLength = 1;

    /// <summary>The longest name of a command or an option.</summary>
    internal const int NameMaxLength = 32;

    /// <summary>The longest description of a command or an option.</summary>
    internal const int DescriptionMaxLength = 100;

    /// <summary>The most characters a command may count in all: <c>application-commands.mdx</c>, "Slash Commands".</summary>
    internal const int MaxSize = 8000;

    /// <summary>The most application command creates one scope (global, or one guild) takes per day: <c>application-commands.mdx</c>, "Registering a Command".</summary>
    internal const int MaxDailyCreates = 200;

    /// <summary>
    /// Counts the characters of a command the way <c>application-commands.mdx</c> states the size limit: "the combined name, description, and value
    /// properties for each command, its options (including subcommands and groups), and choices", where, with localizations, "only the longest
    /// localization for each field (including the default value) is counted". Characters are Unicode code points. A choice's <c>value</c> counts
    /// only when it is a string (a number is not characters: hypothesis, docs/parity/rest.md).
    /// </summary>
    /// <param name="definition">The command.</param>
    /// <returns>The size.</returns>
    internal static int SizeOf(CommandDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return Longest(definition.Name, definition.NameLocalizations)
            + Longest(definition.Description, definition.DescriptionLocalizations)
            + definition.Options.Sum(SizeOf);
    }

    private static int SizeOf(CommandOptionValue option)
        => Longest(option.Name, option.NameLocalizations)
            + Longest(option.Description, option.DescriptionLocalizations)
            + option.Choices.Sum(choice => Longest(choice.Name, choice.NameLocalizations) + (choice.Text?.EnumerateRunes().Count() ?? 0))
            + option.Options.Sum(SizeOf);

    private static int Longest(string value, EquatableArray<LocalizedText>? localizations)
    {
        var longest = value.EnumerateRunes().Count();
        if (localizations is { } entries)
        {
            foreach (var entry in entries)
            {
                longest = Math.Max(longest, entry.Text.EnumerateRunes().Count());
            }
        }

        return longest;
    }

    // application-commands.mdx, "Application Command Naming": ^[-_ʼ\p{L}\p{N}\p{sc=Deva}\p{sc=Thai}]{1,32}$ with the Unicode flag. .NET
    // has no script property, so the two scripts are approximated by their blocks (their combining marks are in them).
    [GeneratedRegex(@"^[-_ʼ\p{L}\p{N}\p{IsDevanagari}\p{IsThai}]{1,32}$")]
    private static partial Regex ChatInputNamePattern();

    /// <summary>
    /// Returns whether a name is one a <c>CHAT_INPUT</c> command, or any option, may have: the documented pattern, and no capital letter
    /// (the docs: where a lowercase variant exists it must be used).
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> when the name is acceptable.</returns>
    internal static bool IsValidSlashName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ChatInputNamePattern().IsMatch(name) && string.Equals(name, name.ToLowerInvariant(), StringComparison.Ordinal);
    }

    /// <summary>Returns whether a name is valid for a command of a type: the slash pattern for <c>CHAT_INPUT</c>, 1-32 characters of any kind for the others.</summary>
    /// <param name="type">The command type.</param>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> when the name is acceptable.</returns>
    internal static bool IsValidCommandName(int type, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (type == CommandType.ChatInput)
        {
            return IsValidSlashName(name);
        }

        var length = name.EnumerateRunes().Count();
        return length >= NameMinLength && length <= NameMaxLength;
    }

    /// <summary>Returns whether a command of this type has a description: <c>CHAT_INPUT</c> and <c>PRIMARY_ENTRY_POINT</c> do, user and message commands do not.</summary>
    /// <param name="type">The command type.</param>
    /// <returns><see langword="true"/> when the description is required and kept.</returns>
    internal static bool HasDescription(int type) => type is CommandType.ChatInput or CommandType.PrimaryEntryPoint;
}
