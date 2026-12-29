using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

// The interaction object Discord sends to a bot (receiving-and-responding.mdx, "Interaction Structure"). The fake projects it once
// per interaction; the same bytes serve the three delivery paths (ADR 0007, § 2). Optional fields absent from a given context are
// omitted rather than written as null: the docs mark them optional ("?") and the objects partial.

/// <summary>The Discord interaction object, as an <c>INTERACTION_CREATE</c> dispatch or an HTTP interaction carries it.</summary>
internal sealed class InteractionCreatePayload
{
    /// <summary>Gets the interaction ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the ID of the application the interaction is for.</summary>
    [JsonPropertyName("application_id")]
    public required string ApplicationId { get; init; }

    /// <summary>Gets the interaction type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the interaction data.</summary>
    [JsonPropertyName("data")]
    public required InteractionDataPayload Data { get; init; }

    /// <summary>
    /// Gets the message of a component, or of the component that opened a submitted modal, as the interaction paths show it; omitted otherwise.
    /// </summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageResponse? Message { get; init; }

    /// <summary>Gets the partial guild the interaction was sent from, omitted outside a guild.</summary>
    [JsonPropertyName("guild")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionGuildPayload? Guild { get; init; }

    /// <summary>Gets the ID of the guild the interaction was sent from, omitted outside a guild.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the partial channel the interaction was sent from.</summary>
    [JsonPropertyName("channel")]
    public required InteractionChannelPayload Channel { get; init; }

    /// <summary>Gets the ID of the channel the interaction was sent from.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the invoking member, with their permissions, in a guild; omitted in a DM.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionMemberPayload? Member { get; init; }

    /// <summary>Gets the invoking user in a DM; omitted in a guild, where <see cref="Member"/> carries the user.</summary>
    [JsonPropertyName("user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? User { get; init; }

    /// <summary>Gets the continuation token.</summary>
    [JsonPropertyName("token")]
    public required string Token { get; init; }

    /// <summary>Gets the version; always <c>1</c>.</summary>
    [JsonPropertyName("version")]
    public required int Version { get; init; }

    /// <summary>Gets the permissions of the application in the source location, a decimal string.</summary>
    [JsonPropertyName("app_permissions")]
    public required string AppPermissions { get; init; }

    /// <summary>Gets the invoking user's locale.</summary>
    [JsonPropertyName("locale")]
    public required string Locale { get; init; }

    /// <summary>Gets the guild's preferred locale, omitted outside a guild.</summary>
    [JsonPropertyName("guild_locale")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildLocale { get; init; }

    /// <summary>Gets the invoking user's entitlements; always empty until entitlements are modeled.</summary>
    [JsonPropertyName("entitlements")]
    public required List<InteractionEntitlementPlaceholder> Entitlements { get; init; }

    /// <summary>
    /// Gets the installations the interaction was authorized for: key <c>"0"</c> (guild install) to the guild ID, or <c>"0"</c> in a DM with the
    /// bot; key <c>"1"</c> (user install) to the ID of the user whose installation authorizes it. A key is present only for such an installation.
    /// </summary>
    [JsonPropertyName("authorizing_integration_owners")]
    public required Dictionary<string, string> AuthorizingIntegrationOwners { get; init; }

    /// <summary>Gets the interaction context: <c>0</c> in a guild, <c>1</c> in the DM with the bot, <c>2</c> in any other private channel.</summary>
    [JsonPropertyName("context")]
    public required int Context { get; init; }

    /// <summary>Gets the attachment size limit in bytes.</summary>
    [JsonPropertyName("attachment_size_limit")]
    public required long AttachmentSizeLimit { get; init; }
}

/// <summary>
/// The interaction object of a <c>PING</c>, the check Discord makes of an HTTP endpoint. The docs show <c>type</c> alone
/// (<c>interactions/overview.mdx</c>); the other fields are a hypothesis (UR-220), <c>user</c> and <c>entitlements</c> being read by NetCord.
/// </summary>
internal sealed class InteractionPingPayload
{
    /// <summary>Gets the interaction ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the ID of the application whose endpoint is checked.</summary>
    [JsonPropertyName("application_id")]
    public required string ApplicationId { get; init; }

    /// <summary>Gets the interaction type; always <c>1</c>.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the system user of Discord.</summary>
    [JsonPropertyName("user")]
    public required SystemUserResponse User { get; init; }

    /// <summary>Gets the continuation token.</summary>
    [JsonPropertyName("token")]
    public required string Token { get; init; }

    /// <summary>Gets the version; always <c>1</c>.</summary>
    [JsonPropertyName("version")]
    public required int Version { get; init; }

    /// <summary>Gets the permissions of the application, a decimal string.</summary>
    [JsonPropertyName("app_permissions")]
    public required string AppPermissions { get; init; }

    /// <summary>Gets the entitlements; always empty.</summary>
    [JsonPropertyName("entitlements")]
    public required List<InteractionEntitlementPlaceholder> Entitlements { get; init; }

    /// <summary>Gets the installations that authorize the interaction; always empty.</summary>
    [JsonPropertyName("authorizing_integration_owners")]
    public required Dictionary<string, string> AuthorizingIntegrationOwners { get; init; }

    /// <summary>Gets the attachment size limit in bytes.</summary>
    [JsonPropertyName("attachment_size_limit")]
    public required long AttachmentSizeLimit { get; init; }
}

/// <summary>The system user of Discord: a user with <c>system</c> (<c>resources/user.mdx</c>).</summary>
internal sealed class SystemUserResponse : UserResponse
{
    /// <summary>Gets whether the user is an official system user of Discord; always <see langword="true"/>.</summary>
    [JsonPropertyName("system")]
    public required bool System { get; init; }
}

/// <summary>An element of <c>entitlements</c>; entitlements are not modeled yet (M4-REST-09), so the list is always empty and this shape never appears.</summary>
internal sealed class InteractionEntitlementPlaceholder
{
    /// <summary>Gets the entitlement ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

/// <summary>The partial guild of an interaction: its ID, features and preferred locale.</summary>
internal sealed class InteractionGuildPayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the features of the guild when the interaction is created.</summary>
    [JsonPropertyName("features")]
    public required List<string> Features { get; init; }

    /// <summary>Gets the preferred locale.</summary>
    [JsonPropertyName("locale")]
    public required string Locale { get; init; }
}

/// <summary>
/// A partial channel, for the channel of an interaction and for <c>resolved.channels</c>. A guild channel carries the fields the docs list
/// for a resolved channel and that apply to its type; a DM carries its recipients. Absent fields are omitted.
/// </summary>
internal sealed class InteractionChannelPayload
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the channel type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the channel name, omitted for a DM and an unnamed group DM.</summary>
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>Gets the guild ID, omitted for a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the sorting position, omitted for a DM and a thread, which have none.</summary>
    [JsonPropertyName("position")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Position { get; init; }

    /// <summary>Gets the invoking user's permissions in the channel, a decimal string; omitted for a DM.</summary>
    [JsonPropertyName("permissions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Permissions { get; init; }

    /// <summary>Gets the bot user's permissions in the channel, a decimal string; omitted for a DM and in a guild the bot user is not a member of.</summary>
    [JsonPropertyName("app_permissions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppPermissions { get; init; }

    /// <summary>Gets the channel flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets the parent category, or the parent channel of a thread; omitted when the channel has none.</summary>
    [JsonPropertyName("parent_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ParentId { get; init; }

    /// <summary>Gets whether the channel is age-restricted, omitted when the type has no such flag.</summary>
    [JsonPropertyName("nsfw")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Nsfw { get; init; }

    /// <summary>Gets the ID of the last message, omitted when the channel has none.</summary>
    [JsonPropertyName("last_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastMessageId { get; init; }

    /// <summary>Gets when a message was last pinned, omitted when none was.</summary>
    [JsonPropertyName("last_pin_timestamp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastPinTimestamp { get; init; }

    /// <summary>Gets the slowmode in seconds, omitted when the type has none.</summary>
    [JsonPropertyName("rate_limit_per_user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RateLimitPerUser { get; init; }

    /// <summary>Gets the topic, omitted when the channel has none.</summary>
    [JsonPropertyName("topic")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Topic { get; init; }

    /// <summary>
    /// Gets the metadata of a thread, omitted for every other channel (<c>receiving-and-responding.mdx</c>, resolved data, note **). The other
    /// fields of a thread (<c>owner_id</c>, <c>message_count</c>, <c>member_count</c>…) are not in the partial form.
    /// </summary>
    [JsonPropertyName("thread_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThreadMetadataResponse? ThreadMetadata { get; init; }

    /// <summary>
    /// Gets the tags of the post an interaction is invoked in; omitted for every other channel and for a resolved post, whose documented fields
    /// do not include it.
    /// </summary>
    [JsonPropertyName("applied_tags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AppliedTags { get; init; }

    /// <summary>
    /// Gets the recipients of the private channel an interaction is invoked in (every user of it, never the bot); omitted for a guild channel and for every
    /// resolved channel, whose partial form has no <c>recipients</c> (<c>receiving-and-responding.mdx</c>, resolved data, note **).
    /// </summary>
    [JsonPropertyName("recipients")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<UserResponse>? Recipients { get; init; }

    /// <summary>Gets the icon hash of a group DM, omitted when it has none and for every other channel.</summary>
    [JsonPropertyName("icon")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; init; }

    /// <summary>Gets the ID of the creator of a group DM, omitted for every other channel.</summary>
    [JsonPropertyName("owner_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OwnerId { get; init; }

    /// <summary>Gets the ID of the application that created a group DM, omitted when there is none and for every other channel.</summary>
    [JsonPropertyName("application_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApplicationId { get; init; }

    /// <summary>Gets whether a group DM is managed by an application, omitted for every other channel.</summary>
    [JsonPropertyName("managed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Managed { get; init; }
}

/// <summary>The invoking guild member of an interaction: a guild member with <c>permissions</c>.</summary>
internal sealed class InteractionMemberPayload
{
    /// <summary>Gets the user.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>Gets the guild nickname, or <see langword="null"/>.</summary>
    [JsonPropertyName("nick")]
    public string? Nick { get; init; }

    /// <summary>Gets the guild avatar hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    /// <summary>Gets the guild banner hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets the role IDs; <c>@everyone</c> is never listed.</summary>
    [JsonPropertyName("roles")]
    public required List<string> Roles { get; init; }

    /// <summary>Gets when the user joined, ISO 8601.</summary>
    [JsonPropertyName("joined_at")]
    public required string JoinedAt { get; init; }

    /// <summary>Gets when the user started boosting; always <see langword="null"/>.</summary>
    [JsonPropertyName("premium_since")]
    public string? PremiumSince { get; init; }

    /// <summary>Gets whether the user is deafened.</summary>
    [JsonPropertyName("deaf")]
    public required bool Deaf { get; init; }

    /// <summary>Gets whether the user is muted.</summary>
    [JsonPropertyName("mute")]
    public required bool Mute { get; init; }

    /// <summary>Gets the guild member flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets whether the member has not passed screening; always <see langword="false"/>.</summary>
    [JsonPropertyName("pending")]
    public required bool Pending { get; init; }

    /// <summary>Gets the member's permissions in the interaction's channel, a decimal string.</summary>
    [JsonPropertyName("permissions")]
    public required string Permissions { get; init; }

    /// <summary>Gets when the timeout ends, ISO 8601, or <see langword="null"/>.</summary>
    [JsonPropertyName("communication_disabled_until")]
    public string? CommunicationDisabledUntil { get; init; }
}

/// <summary>A partial member of <c>resolved.members</c>: a guild member without <c>user</c>, <c>deaf</c> and <c>mute</c>, with <c>permissions</c>.</summary>
internal sealed class InteractionResolvedMemberPayload
{
    /// <summary>Gets the guild nickname, or <see langword="null"/>.</summary>
    [JsonPropertyName("nick")]
    public string? Nick { get; init; }

    /// <summary>Gets the guild avatar hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    /// <summary>Gets the guild banner hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets the role IDs; <c>@everyone</c> is never listed.</summary>
    [JsonPropertyName("roles")]
    public required List<string> Roles { get; init; }

    /// <summary>Gets when the user joined, ISO 8601.</summary>
    [JsonPropertyName("joined_at")]
    public required string JoinedAt { get; init; }

    /// <summary>Gets when the user started boosting; always <see langword="null"/>.</summary>
    [JsonPropertyName("premium_since")]
    public string? PremiumSince { get; init; }

    /// <summary>Gets the guild member flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets whether the member has not passed screening; always <see langword="false"/>.</summary>
    [JsonPropertyName("pending")]
    public required bool Pending { get; init; }

    /// <summary>Gets the member's permissions in the interaction's channel, a decimal string.</summary>
    [JsonPropertyName("permissions")]
    public required string Permissions { get; init; }

    /// <summary>Gets when the timeout ends, ISO 8601, or <see langword="null"/>.</summary>
    [JsonPropertyName("communication_disabled_until")]
    public string? CommunicationDisabledUntil { get; init; }
}

/// <summary>
/// The <c>data</c> of an interaction: of an application command (<c>id</c>, <c>name</c>, <c>type</c>, <c>options</c>, <c>target_id</c>), of a
/// message component (<c>custom_id</c>, <c>component_type</c>, <c>id</c> of the component, <c>values</c>) or of a modal submission
/// (<c>custom_id</c>, <c>components</c>); <c>resolved</c> for all three. The fields of the other kinds are omitted.
/// </summary>
internal sealed class InteractionDataPayload
{
    /// <summary>Gets the ID of the invoked command (a snowflake string), or of the component in its message (an integer); omitted when unknown.</summary>
    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionOptionValue? Id { get; init; }

    /// <summary>Gets the name of the invoked command, omitted for a component or a modal.</summary>
    [JsonPropertyName("name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>Gets the type of the invoked command, omitted for a component or a modal.</summary>
    [JsonPropertyName("type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Type { get; init; }

    /// <summary>Gets the <c>custom_id</c> of the component or of the modal, omitted for a command.</summary>
    [JsonPropertyName("custom_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomId { get; init; }

    /// <summary>Gets the type of the component, omitted for a command or a modal.</summary>
    [JsonPropertyName("component_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ComponentType { get; init; }

    /// <summary>Gets the chosen values of a select menu (always present for one), omitted for a button, a command or a modal.</summary>
    [JsonPropertyName("values")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Values { get; init; }

    /// <summary>Gets the submitted components of a modal, omitted otherwise.</summary>
    [JsonPropertyName("components")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InteractionModalComponentPayload>? Components { get; init; }

    /// <summary>Gets the entities the options name, omitted when they name none.</summary>
    [JsonPropertyName("resolved")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionResolvedPayload? Resolved { get; init; }

    /// <summary>Gets the options, omitted when there are none.</summary>
    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InteractionDataOptionPayload>? Options { get; init; }

    /// <summary>Gets the guild the command is registered in, omitted for a global command.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the user or message a user or message command targets, omitted for a slash command.</summary>
    [JsonPropertyName("target_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetId { get; init; }
}

/// <summary>
/// A submitted component of a modal (<c>components/reference.mdx</c>, "Interaction Response Structure"): a label with its <c>component</c>, a
/// legacy action row with its <c>components</c>, a text display, or a field with its <c>value</c> (text input: string; radio group: string or
/// <c>null</c>; checkbox: boolean) or <c>values</c> (select menus, checkbox group, file upload).
/// </summary>
internal sealed class InteractionModalComponentPayload
{
    /// <summary>Gets the component type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the component ID.</summary>
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    /// <summary>Gets the <c>custom_id</c> of a field, omitted otherwise.</summary>
    [JsonPropertyName("custom_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomId { get; init; }

    /// <summary>Gets the value of a text input, radio group or checkbox, omitted otherwise.</summary>
    [JsonPropertyName("value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionOptionValue? Value { get; init; }

    /// <summary>Gets the values of a select menu, checkbox group or file upload, omitted otherwise.</summary>
    [JsonPropertyName("values")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Values { get; init; }

    /// <summary>Gets the child of a label, omitted otherwise.</summary>
    [JsonPropertyName("component")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionModalComponentPayload? Component { get; init; }

    /// <summary>Gets the children of a legacy action row, omitted otherwise.</summary>
    [JsonPropertyName("components")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InteractionModalComponentPayload>? Components { get; init; }
}

/// <summary>An option of the command data: a value, or a subcommand or group with nested options (<c>value</c> and <c>options</c> are exclusive).</summary>
internal sealed class InteractionDataOptionPayload
{
    /// <summary>Gets the option name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the option type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the value, omitted for a subcommand or group.</summary>
    [JsonPropertyName("value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InteractionOptionValue? Value { get; init; }

    /// <summary>Gets the nested options of a subcommand or group, omitted for a value.</summary>
    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InteractionDataOptionPayload>? Options { get; init; }

    /// <summary>Gets <see langword="true"/> for the option an autocompletion is typed in; omitted for every other option.</summary>
    [JsonPropertyName("focused")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Focused { get; init; }
}

/// <summary>The entities named by the options, keyed by snowflake string; each map is omitted when empty.</summary>
internal sealed class InteractionResolvedPayload
{
    /// <summary>Gets the users.</summary>
    [JsonPropertyName("users")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, UserResponse>? Users { get; init; }

    /// <summary>Gets the partial members of the users who are members of the guild.</summary>
    [JsonPropertyName("members")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, InteractionResolvedMemberPayload>? Members { get; init; }

    /// <summary>Gets the roles.</summary>
    [JsonPropertyName("roles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, GuildRoleResponse>? Roles { get; init; }

    /// <summary>Gets the partial channels.</summary>
    [JsonPropertyName("channels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, InteractionChannelPayload>? Channels { get; init; }

    /// <summary>Gets the attachments.</summary>
    [JsonPropertyName("attachments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, MessageAttachmentResponse>? Attachments { get; init; }

    /// <summary>Gets the messages: the target of a message command, as the message routes return it.</summary>
    [JsonPropertyName("messages")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, MessageResponse>? Messages { get; init; }
}

/// <summary>The JSON kind of an option value: Discord's <c>value</c> is a string, an integer, a double or a boolean (ADR 0006, rule 5).</summary>
internal enum InteractionOptionValueKind
{
    String,
    Integer,
    Number,
    Boolean,

    /// <summary>An explicit JSON <c>null</c> (a radio group without a choice).</summary>
    Null,
}

/// <summary>An option value of one JSON kind; snowflakes (users, channels, roles, attachments) are strings.</summary>
[JsonConverter(typeof(InteractionOptionValueConverter))]
internal sealed class InteractionOptionValue
{
    private InteractionOptionValue(InteractionOptionValueKind kind, string? text, long integer, double number, bool boolean)
    {
        Kind = kind;
        Text = text;
        Integer = integer;
        Number = number;
        Boolean = boolean;
    }

    /// <summary>Gets the JSON kind of the value.</summary>
    public InteractionOptionValueKind Kind { get; }

    /// <summary>Gets the string, when <see cref="Kind"/> is <see cref="InteractionOptionValueKind.String"/>.</summary>
    public string? Text { get; }

    /// <summary>Gets the integer, when <see cref="Kind"/> is <see cref="InteractionOptionValueKind.Integer"/>.</summary>
    public long Integer { get; }

    /// <summary>Gets the double, when <see cref="Kind"/> is <see cref="InteractionOptionValueKind.Number"/>.</summary>
    public double Number { get; }

    /// <summary>Gets the boolean, when <see cref="Kind"/> is <see cref="InteractionOptionValueKind.Boolean"/>.</summary>
    public bool Boolean { get; }

    /// <summary>Creates a string value.</summary>
    public static InteractionOptionValue OfString(string value) => new(InteractionOptionValueKind.String, value, 0, 0, false);

    /// <summary>Creates an integer value.</summary>
    public static InteractionOptionValue OfInteger(long value) => new(InteractionOptionValueKind.Integer, null, value, 0, false);

    /// <summary>Creates a double value.</summary>
    public static InteractionOptionValue OfNumber(double value) => new(InteractionOptionValueKind.Number, null, 0, value, false);

    /// <summary>Creates a boolean value.</summary>
    public static InteractionOptionValue OfBoolean(bool value) => new(InteractionOptionValueKind.Boolean, null, 0, 0, value);

    /// <summary>Creates an explicit JSON <c>null</c>.</summary>
    public static InteractionOptionValue OfNull() => new(InteractionOptionValueKind.Null, null, 0, 0, false);
}

/// <summary>Writes an <see cref="InteractionOptionValue"/> as the JSON kind it holds; the fake never reads it.</summary>
internal sealed class InteractionOptionValueConverter : JsonConverter<InteractionOptionValue>
{
    /// <inheritdoc />
    public override InteractionOptionValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("The fake only writes interaction option values.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, InteractionOptionValue value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        switch (value.Kind)
        {
            case InteractionOptionValueKind.String:
                writer.WriteStringValue(value.Text);
                break;
            case InteractionOptionValueKind.Integer:
                writer.WriteNumberValue(value.Integer);
                break;
            case InteractionOptionValueKind.Number:
                writer.WriteNumberValue(value.Number);
                break;
            case InteractionOptionValueKind.Boolean:
                writer.WriteBooleanValue(value.Boolean);
                break;
            case InteractionOptionValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new InvalidOperationException($"Unknown option value kind {value.Kind}.");
        }
    }
}
