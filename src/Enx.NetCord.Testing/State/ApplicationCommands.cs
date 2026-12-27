using System.Globalization;

namespace Enx.NetCord.Testing.State;

// The application commands of M2-07: the registry's entity, its detached values, the facts and the inputs. The operations are in
// FakeDiscordState.Commands.cs. Everything a request states is read once by the REST validators into these immutable values (no JSON
// reaches the state), and equality is by value so that an overwrite which changes nothing is recognised as such.

/// <summary>The <c>type</c> of an application command (<c>application-commands.mdx</c>).</summary>
internal static class CommandType
{
    internal const int ChatInput = 1;
    internal const int User = 2;
    internal const int Message = 3;
    internal const int PrimaryEntryPoint = 4;

    /// <summary>Gets the most commands of this type a scope (global or one guild) holds, or 0 for a type that scope cannot have.</summary>
    /// <param name="type">The command type.</param>
    /// <param name="isGuildScope">Whether the scope is a guild.</param>
    /// <returns>The limit.</returns>
    internal static int LimitOf(int type, bool isGuildScope) =>
        type switch
        {
            ChatInput => 100,
            User or Message => 15,
            PrimaryEntryPoint => isGuildScope ? 0 : 1,
            _ => 0,
        };
}

/// <summary>The <c>type</c> of an application command option (<c>ApplicationCommandOptionType</c>); reuses <see cref="InteractionOptionType"/> values.</summary>
internal static class CommandOptionType
{
    internal const int SubCommand = 1;
    internal const int SubCommandGroup = 2;
    internal const int String = 3;
    internal const int Integer = 4;
    internal const int Boolean = 5;
    internal const int User = 6;
    internal const int Channel = 7;
    internal const int Role = 8;
    internal const int Mentionable = 9;
    internal const int Number = 10;
    internal const int Attachment = 11;
}

/// <summary>A localized text: a locale (<c>fr</c>, <c>en-GB</c>…) and its value.</summary>
/// <param name="Locale">The locale.</param>
/// <param name="Text">The text.</param>
internal readonly record struct LocalizedText(string Locale, string Text);

/// <summary>A numeric value as the wire states it: the same number is an integer for an <c>INTEGER</c> option and a double for a <c>NUMBER</c> one.</summary>
/// <param name="Value">The value.</param>
/// <param name="IsInteger">Whether the wire wrote an integer.</param>
internal readonly record struct CommandNumber(double Value, bool IsInteger)
{
    /// <summary>Gets the integer value; only meaningful when <see cref="IsInteger"/>.</summary>
    internal long AsInteger => (long)Value;

    public override string ToString() => Value.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>A choice of a <c>STRING</c>, <c>INTEGER</c> or <c>NUMBER</c> option: exactly one of <see cref="Text"/> and <see cref="Number"/> is set.</summary>
/// <param name="Name">The name, 1-100 characters.</param>
/// <param name="NameLocalizations">The localizations of the name, or <see langword="null"/> for none.</param>
/// <param name="Text">The value of a string choice.</param>
/// <param name="Number">The value of an integer or number choice.</param>
internal sealed record CommandChoiceValue(
    string Name,
    EquatableArray<LocalizedText>? NameLocalizations,
    string? Text,
    CommandNumber? Number
);

/// <summary>An option of a command, a subcommand or a subcommand group. Only the fields its <see cref="Type"/> has are set.</summary>
/// <param name="Type">The option type, see <see cref="CommandOptionType"/>.</param>
/// <param name="Name">The name, 1-32 characters.</param>
/// <param name="NameLocalizations">The localizations of the name, or <see langword="null"/>.</param>
/// <param name="Description">The description, 1-100 characters.</param>
/// <param name="DescriptionLocalizations">The localizations of the description, or <see langword="null"/>.</param>
/// <param name="Required">Whether the option is required (never for a subcommand or a group).</param>
/// <param name="Choices">The choices of a string, integer or number option.</param>
/// <param name="Options">The nested options of a subcommand or a group.</param>
/// <param name="ChannelTypes">The channel types a channel option is restricted to.</param>
/// <param name="MinValue">The smallest value of an integer or number option.</param>
/// <param name="MaxValue">The largest value of an integer or number option.</param>
/// <param name="MinLength">The shortest value of a string option.</param>
/// <param name="MaxLength">The longest value of a string option.</param>
/// <param name="Autocomplete">Whether autocomplete is enabled (a string, integer or number option without choices).</param>
/// <param name="FileTypes">The file types an attachment option is restricted to.</param>
internal sealed record CommandOptionValue(
    int Type,
    string Name,
    EquatableArray<LocalizedText>? NameLocalizations,
    string Description,
    EquatableArray<LocalizedText>? DescriptionLocalizations,
    bool Required,
    EquatableArray<CommandChoiceValue> Choices,
    EquatableArray<CommandOptionValue> Options,
    EquatableArray<int> ChannelTypes,
    CommandNumber? MinValue,
    CommandNumber? MaxValue,
    int? MinLength,
    int? MaxLength,
    bool Autocomplete,
    EquatableArray<string> FileTypes
);

/// <summary>What a command is, without its identity: the definition the routes create, replace and read.</summary>
/// <param name="Type">The command type, see <see cref="CommandType"/>.</param>
/// <param name="Name">The name, 1-32 characters.</param>
/// <param name="NameLocalizations">The localizations of the name, or <see langword="null"/>.</param>
/// <param name="Description">The description; empty for a user or message command.</param>
/// <param name="DescriptionLocalizations">The localizations of the description, or <see langword="null"/>.</param>
/// <param name="Options">The options (a slash command only).</param>
/// <param name="DefaultMemberPermissions">The permissions a member needs, or <see langword="null"/> for none required.</param>
/// <param name="DmPermission">The deprecated <c>dm_permission</c>.</param>
/// <param name="Contexts">The interaction contexts (<c>0</c> guild, <c>1</c> bot DM, <c>2</c> private channel).</param>
/// <param name="IntegrationTypes">The installation contexts (<c>0</c> guild, <c>1</c> user).</param>
/// <param name="Nsfw">Whether the command is age-restricted.</param>
/// <param name="Handler">The handler of an entry point command (<c>1</c> app, <c>2</c> Discord), or <see langword="null"/> for any other type.</param>
internal sealed record CommandDefinition(
    int Type,
    string Name,
    EquatableArray<LocalizedText>? NameLocalizations,
    string Description,
    EquatableArray<LocalizedText>? DescriptionLocalizations,
    EquatableArray<CommandOptionValue> Options,
    ulong? DefaultMemberPermissions,
    bool DmPermission,
    EquatableArray<int> Contexts,
    EquatableArray<int> IntegrationTypes,
    bool Nsfw,
    int? Handler
);

/// <summary>A command of a bulk overwrite: its definition and, when the caller knows it, the ID of the command it replaces.</summary>
/// <param name="Definition">The definition.</param>
/// <param name="Id">The <c>id</c> of the entry, or <see langword="null"/>.</param>
internal sealed record CommandOverwrite(CommandDefinition Definition, ulong? Id);

/// <summary>
/// The partial update of <c>PATCH …/commands/{command_id}</c>: a field that was not sent is left, one sent as <c>null</c> is cleared when it can be.
/// What depends on the command's type (the name's pattern, the description, the options) is judged by the state, which knows the type.
/// </summary>
/// <param name="Name">The new name, or <see langword="null"/>.</param>
/// <param name="NameLocalizations">The new localizations of the name.</param>
/// <param name="Description">The new description, or <see langword="null"/>.</param>
/// <param name="DescriptionLocalizations">The new localizations of the description.</param>
/// <param name="Options">The new options; <see langword="null"/> clears them.</param>
/// <param name="DefaultMemberPermissions">The new permissions; <see langword="null"/> clears them.</param>
/// <param name="DmPermission">The new <c>dm_permission</c>, or <see langword="null"/> to leave it.</param>
/// <param name="Contexts">The new interaction contexts, or <see langword="null"/> to leave them.</param>
/// <param name="IntegrationTypes">The new installation contexts, or <see langword="null"/> to leave them.</param>
/// <param name="Nsfw">The new <c>nsfw</c>, or <see langword="null"/> to leave it.</param>
/// <param name="Handler">The new handler, or <see langword="null"/> to leave it.</param>
internal sealed record CommandPatch(
    string? Name,
    Change<EquatableArray<LocalizedText>?> NameLocalizations,
    string? Description,
    Change<EquatableArray<LocalizedText>?> DescriptionLocalizations,
    Change<EquatableArray<CommandOptionValue>?> Options,
    Change<ulong?> DefaultMemberPermissions,
    bool? DmPermission,
    EquatableArray<int>? Contexts,
    EquatableArray<int>? IntegrationTypes,
    bool? Nsfw,
    int? Handler
);

/// <summary>A command of the registry: its identity and its definition.</summary>
internal sealed class CommandEntity(
    ulong id,
    ulong applicationId,
    ulong? guildId,
    ulong version,
    CommandDefinition definition,
    long ordinal
)
{
    internal ulong Id { get; } = id;
    internal ulong ApplicationId { get; } = applicationId;

    // Null for a global command.
    internal ulong? GuildId { get; } = guildId;

    // A snowflake allocated at creation and again at every real change of the definition.
    internal ulong Version { get; set; } = version;
    internal CommandDefinition Definition { get; set; } = definition;

    // The order of its scope's list: creation order, or the order of the last bulk overwrite.
    internal long Ordinal { get; set; } = ordinal;

    internal CommandSnapshot ToSnapshot() => new(Id, ApplicationId, GuildId, Version, Definition, Ordinal);
}

/// <summary>A detached command.</summary>
/// <param name="Id">The command ID.</param>
/// <param name="ApplicationId">The ID of the application it belongs to.</param>
/// <param name="GuildId">The guild of a guild command, or <see langword="null"/> for a global one.</param>
/// <param name="Version">The version, a snowflake that changes with every real change.</param>
/// <param name="Definition">The definition.</param>
/// <param name="Ordinal">The position in the list of its scope.</param>
internal sealed record CommandSnapshot(
    ulong Id,
    ulong ApplicationId,
    ulong? GuildId,
    ulong Version,
    CommandDefinition Definition,
    long Ordinal
);

/// <summary>The outcome of creating a command through the upsert of <c>POST</c>.</summary>
/// <param name="Command">The command after the operation.</param>
/// <param name="Created">Whether the command is new (<c>201</c>) or replaced an existing one of the same name and type (<c>200</c>).</param>
internal sealed record CommandUpsertResult(CommandSnapshot Command, bool Created);

/// <summary>One permission overwrite of a command in a guild.</summary>
/// <param name="Id">The role, user or channel (or the guild ID for <c>@everyone</c>, the guild ID minus one for all channels).</param>
/// <param name="Type">The kind of <paramref name="Id"/>: role <c>1</c>, user <c>2</c>, channel <c>3</c>.</param>
/// <param name="Permission"><see langword="true"/> to allow, <see langword="false"/> to deny.</param>
internal readonly record struct CommandPermissionEntry(ulong Id, int Type, bool Permission);

/// <summary>The permission overwrites of one command in one guild (the Discord <c>CommandPermissionsResponse</c>).</summary>
/// <param name="CommandId">The command ID.</param>
/// <param name="ApplicationId">The application ID.</param>
/// <param name="GuildId">The guild ID.</param>
/// <param name="Permissions">The overwrites, in the order they were set.</param>
internal sealed record CommandPermissionsSnapshot(
    ulong CommandId,
    ulong ApplicationId,
    ulong GuildId,
    EquatableArray<CommandPermissionEntry> Permissions
);

/// <summary>A command was created. Discord sends no event for it: the Gateway does not translate it.</summary>
/// <param name="Number">The change number.</param>
/// <param name="Command">The command.</param>
internal sealed record ApplicationCommandCreated(long Number, CommandSnapshot Command) : StateChange(Number);

/// <summary>A command's definition changed (<c>version</c> is new); Discord sends no event for it.</summary>
/// <param name="Number">The change number.</param>
/// <param name="Command">The command after the change.</param>
internal sealed record ApplicationCommandUpdated(long Number, CommandSnapshot Command) : StateChange(Number);

/// <summary>A command was deleted (or dropped by an overwrite); Discord sends no event for it. The permissions it had went with it.</summary>
/// <param name="Number">The change number.</param>
/// <param name="Command">The command as it was.</param>
internal sealed record ApplicationCommandDeleted(long Number, CommandSnapshot Command) : StateChange(Number);

/// <summary>
/// The permissions of a command in a guild were set (the Gateway turns it into <c>APPLICATION_COMMAND_PERMISSIONS_UPDATE</c>, M3-03). Only a
/// test can set them: the REST route needs a Bearer token the fake does not have (see <c>PUT …/permissions</c>).
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Permissions">The permissions after the change.</param>
internal sealed record CommandPermissionsUpdated(long Number, CommandPermissionsSnapshot Permissions) : StateChange(Number);
