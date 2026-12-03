using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// A choice of a string, integer or number option (the Discord <c>ApplicationCommandOption*ChoiceResponse</c>). <c>value</c> is a string for
/// a string option and a number for the others, so it is a JSON node built by the projection.
/// </summary>
internal sealed class ApplicationCommandChoiceResponse
{
    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the name in the requester's locale, written by the list routes when that locale has one.</summary>
    [JsonPropertyName("name_localized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameLocalized { get; init; }

    /// <summary>Gets the localizations of the name, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("name_localizations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? NameLocalizations { get; init; }

    /// <summary>Gets the value: a JSON string or number.</summary>
    [JsonPropertyName("value")]
    public required JsonNode Value { get; init; }
}

/// <summary>
/// An option of a command (the union of the Discord <c>ApplicationCommand*OptionResponse</c> schemas): the projection sets only the
/// properties the option's type has, because the contract rejects the others.
/// </summary>
internal sealed class ApplicationCommandOptionResponse
{
    /// <summary>Gets the option type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the name in the requester's locale, written by the list routes when that locale has one.</summary>
    [JsonPropertyName("name_localized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameLocalized { get; init; }

    /// <summary>Gets the localizations of the name, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("name_localizations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? NameLocalizations { get; init; }

    /// <summary>Gets the description.</summary>
    [JsonPropertyName("description")]
    public required string Description { get; init; }

    /// <summary>Gets the description in the requester's locale, written by the list routes when that locale has one.</summary>
    [JsonPropertyName("description_localized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DescriptionLocalized { get; init; }

    /// <summary>Gets the localizations of the description, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("description_localizations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? DescriptionLocalizations { get; init; }

    /// <summary>Gets whether the option is required; written only when it is.</summary>
    [JsonPropertyName("required")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Required { get; init; }

    /// <summary>Gets the choices of a string, integer or number option.</summary>
    [JsonPropertyName("choices")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ApplicationCommandChoiceResponse>? Choices { get; init; }

    /// <summary>Gets the nested options of a subcommand or a group.</summary>
    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ApplicationCommandOptionResponse>? Options { get; init; }

    /// <summary>Gets the channel types a channel option is restricted to.</summary>
    [JsonPropertyName("channel_types")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? ChannelTypes { get; init; }

    /// <summary>Gets the smallest value of an integer (a JSON integer) or number (a JSON number) option.</summary>
    [JsonPropertyName("min_value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode? MinValue { get; init; }

    /// <summary>Gets the largest value of an integer or number option.</summary>
    [JsonPropertyName("max_value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode? MaxValue { get; init; }

    /// <summary>Gets the shortest value of a string option.</summary>
    [JsonPropertyName("min_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinLength { get; init; }

    /// <summary>Gets the longest value of a string option.</summary>
    [JsonPropertyName("max_length")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxLength { get; init; }

    /// <summary>Gets whether autocomplete is enabled; written only when it is.</summary>
    [JsonPropertyName("autocomplete")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Autocomplete { get; init; }

    /// <summary>Gets the file types an attachment option is restricted to.</summary>
    [JsonPropertyName("file_types")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? FileTypes { get; init; }
}

/// <summary>
/// The Discord <c>ApplicationCommandResponse</c>. The <c>*_localized</c> fields exist only on the list routes, for the locale the requester asked
/// for; every other route, and a list asked with <c>with_localizations</c>, writes the full dictionaries instead.
/// </summary>
internal sealed class ApplicationCommandResponse
{
    /// <summary>Gets the command ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the application ID, a snowflake string.</summary>
    [JsonPropertyName("application_id")]
    public required string ApplicationId { get; init; }

    /// <summary>Gets the version, a snowflake string.</summary>
    [JsonPropertyName("version")]
    public required string Version { get; init; }

    /// <summary>Gets the permissions a member needs, a stringified bitfield, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("default_member_permissions")]
    public string? DefaultMemberPermissions { get; init; }

    /// <summary>Gets the command type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the name in the requester's locale, written by the list routes when that locale has one.</summary>
    [JsonPropertyName("name_localized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NameLocalized { get; init; }

    /// <summary>Gets the localizations of the name, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("name_localizations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? NameLocalizations { get; init; }

    /// <summary>Gets the description; empty for a user or message command.</summary>
    [JsonPropertyName("description")]
    public required string Description { get; init; }

    /// <summary>Gets the description in the requester's locale, written by the list routes when that locale has one.</summary>
    [JsonPropertyName("description_localized")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DescriptionLocalized { get; init; }

    /// <summary>Gets the localizations of the description, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("description_localizations")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? DescriptionLocalizations { get; init; }

    /// <summary>Gets the guild ID of a guild command, a snowflake string; absent for a global one.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the deprecated <c>dm_permission</c>.</summary>
    [JsonPropertyName("dm_permission")]
    public required bool DmPermission { get; init; }

    /// <summary>Gets the interaction contexts.</summary>
    [JsonPropertyName("contexts")]
    public required List<int> Contexts { get; init; }

    /// <summary>Gets the installation contexts.</summary>
    [JsonPropertyName("integration_types")]
    public required List<int> IntegrationTypes { get; init; }

    /// <summary>Gets the options; absent when the command has none.</summary>
    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ApplicationCommandOptionResponse>? Options { get; init; }

    /// <summary>Gets whether the command is age-restricted.</summary>
    [JsonPropertyName("nsfw")]
    public required bool Nsfw { get; init; }

    /// <summary>Gets the handler of an entry point command; absent for any other type.</summary>
    [JsonPropertyName("handler")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Handler { get; init; }
}

/// <summary>One permission overwrite (the Discord <c>CommandPermissionResponse</c>).</summary>
internal sealed class CommandPermissionResponse
{
    /// <summary>Gets the role, user or channel ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the kind of <c>id</c>: role <c>1</c>, user <c>2</c>, channel <c>3</c>.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets whether the command is allowed.</summary>
    [JsonPropertyName("permission")]
    public required bool Permission { get; init; }
}

/// <summary>The Discord <c>CommandPermissionsResponse</c>: the overwrites of a command in a guild.</summary>
internal sealed class CommandPermissionsResponse
{
    /// <summary>Gets the command ID (or the application ID), a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the application ID, a snowflake string.</summary>
    [JsonPropertyName("application_id")]
    public required string ApplicationId { get; init; }

    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the overwrites.</summary>
    [JsonPropertyName("permissions")]
    public required List<CommandPermissionResponse> Permissions { get; init; }
}
