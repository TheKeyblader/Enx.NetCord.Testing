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
