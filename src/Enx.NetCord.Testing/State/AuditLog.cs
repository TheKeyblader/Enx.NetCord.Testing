using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The audit log (ADR 0023): its values, its fact and the query of its read. The origin, the recorder and the read are in
// FakeDiscordState.AuditLog.cs; each family of operations calls the recorder in its own commit.

/// <summary>The audit log actions the fake writes, by their wire value: NetCord's enumeration does not have all of Discord's.</summary>
internal static class AuditLogAction
{
    public const int GuildUpdate = 1;
    public const int ChannelCreate = 10;
    public const int ChannelUpdate = 11;
    public const int ChannelDelete = 12;
    public const int ChannelOverwriteCreate = 13;
    public const int ChannelOverwriteUpdate = 14;
    public const int ChannelOverwriteDelete = 15;
    public const int ChannelPositionUpdate = 16;
    public const int MemberKick = 20;
    public const int MemberBanAdd = 22;
    public const int MemberBanRemove = 23;
    public const int MemberUpdate = 24;
    public const int MemberRoleUpdate = 25;
    public const int MemberMove = 26;
    public const int MemberDisconnect = 27;
    public const int RoleCreate = 30;
    public const int RoleUpdate = 31;
    public const int RoleDelete = 32;
    public const int RolePositionUpdate = 33;
    public const int InviteCreate = 40;
    public const int InviteDelete = 42;
    public const int WebhookCreate = 50;
    public const int WebhookUpdate = 51;
    public const int WebhookDelete = 52;
    public const int EmojiCreate = 60;
    public const int EmojiUpdate = 61;
    public const int EmojiDelete = 62;
    public const int MessageDelete = 72;
    public const int MessageBulkDelete = 73;
    public const int MessagePin = 74;
    public const int MessageUnpin = 75;
    public const int StickerCreate = 90;
    public const int StickerUpdate = 91;
    public const int StickerDelete = 92;
    public const int ThreadCreate = 110;
    public const int ThreadUpdate = 111;
    public const int ThreadDelete = 112;
}

/// <summary>Who the entries written in a flow of execution are signed by (<see cref="FakeDiscordState.ActAs"/>).</summary>
/// <param name="AuthorId">The user who acts.</param>
/// <param name="Reason">The reason of the action, or <see langword="null"/> for none.</param>
internal sealed record AuditOrigin(ulong AuthorId, string? Reason);

/// <summary>
/// A value of a change of an audit log entry, typed: no JSON is written under the lock, the wire layer writes it in the form of the field of
/// the object it comes from.
/// </summary>
internal abstract record AuditValue;

/// <summary>A string field.</summary>
/// <param name="Value">The string.</param>
internal sealed record AuditText(string Value) : AuditValue;

/// <summary>A boolean field.</summary>
/// <param name="Value">The boolean.</param>
internal sealed record AuditBoolean(bool Value) : AuditValue;

/// <summary>An instant field.</summary>
/// <param name="Value">The instant.</param>
internal sealed record AuditInstant(DateTimeOffset Value) : AuditValue;

/// <summary>The roles of <c>$add</c> and <c>$remove</c>: an array of <c>{id, name}</c> objects.</summary>
/// <param name="Items">The objects, by ascending ID.</param>
internal sealed record AuditNamedObjects(ImmutableArray<AuditNamedObject> Items) : AuditValue;

/// <summary>One object of an <see cref="AuditNamedObjects"/> value.</summary>
/// <param name="Id">The ID.</param>
/// <param name="Name">The name at the time of the action.</param>
internal sealed record AuditNamedObject(ulong Id, string Name);

/// <summary>An integer field.</summary>
/// <param name="Value">The integer.</param>
internal sealed record AuditInteger(int Value) : AuditValue;

/// <summary>A snowflake or a permission bitfield, which the wire writes as a string.</summary>
/// <param name="Value">The number.</param>
internal sealed record AuditUInt64(ulong Value) : AuditValue;

/// <summary>A list of strings (<c>features</c>).</summary>
/// <param name="Items">The strings, in order.</param>
internal sealed record AuditTexts(EquatableArray<string> Items) : AuditValue;

/// <summary>The <c>colors</c> object of a role.</summary>
/// <param name="Primary">The primary color.</param>
/// <param name="Secondary">The secondary color, or <see langword="null"/>.</param>
/// <param name="Tertiary">The tertiary color, or <see langword="null"/>.</param>
internal sealed record AuditRoleColors(int Primary, int? Secondary, int? Tertiary) : AuditValue;

/// <summary>The <c>permission_overwrites</c> of a channel.</summary>
/// <param name="Items">The overwrites, in the order of the channel.</param>
internal sealed record AuditOverwrites(EquatableArray<PermissionOverwriteValue> Items) : AuditValue;

/// <summary>The <c>available_tags</c> of a forum or media channel.</summary>
/// <param name="Items">The tags, in the order of the channel.</param>
internal sealed record AuditForumTags(EquatableArray<ForumTag> Items) : AuditValue;

/// <summary>The <c>default_reaction_emoji</c> of a forum or media channel.</summary>
/// <param name="Emoji">The emoji.</param>
internal sealed record AuditForumReactionEmoji(ForumEmoji Emoji) : AuditValue;

/// <summary>A change of an audit log entry.</summary>
/// <param name="Key">The name of the changed field, or <c>$add</c> or <c>$remove</c>.</param>
/// <param name="Old">The value before, or <see langword="null"/> when the field had none.</param>
/// <param name="New">The value after, or <see langword="null"/> when the field has none.</param>
internal sealed record AuditChange(string Key, AuditValue? Old, AuditValue? New);

/// <summary>The "Optional Audit Entry Info" of an entry (<c>audit-log.mdx</c>), with only the keys the fake writes.</summary>
/// <param name="ChannelId">The channel of the action, or <see langword="null"/>.</param>
/// <param name="Count">
/// How many times, or on how many entities, the action was done, or <see langword="null"/>. An entry with a count takes a later action of the
/// same author, target and channel within the merge window.
/// </param>
/// <param name="MessageId">The message, or <see langword="null"/>.</param>
/// <param name="Id">The role or user of a permission overwrite, or <see langword="null"/>.</param>
/// <param name="Type">What <paramref name="Id"/> names, or <see langword="null"/>.</param>
/// <param name="RoleName">The name of the role of a permission overwrite, or <see langword="null"/> for a member or another action.</param>
internal sealed record AuditOptions(
    ulong? ChannelId = null,
    int? Count = null,
    ulong? MessageId = null,
    ulong? Id = null,
    PermissionOverwriteKind? Type = null,
    string? RoleName = null
);

/// <summary>
/// An entry of the audit log of a guild: immutable, so it is its own detached value. A merge replaces it in the log by a copy with a higher
/// count.
/// </summary>
/// <param name="Id">The entry ID, which also carries its creation instant.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Action">The action, one of <see cref="AuditLogAction"/>.</param>
/// <param name="AuthorId">The user who acted.</param>
/// <param name="TargetId">What the action is about, or <see langword="null"/>.</param>
/// <param name="Reason">The reason, or <see langword="null"/> for none.</param>
/// <param name="CreatedAt">The instant of the action on the fake's clock.</param>
internal sealed record AuditLogEntrySnapshot(
    ulong Id,
    ulong GuildId,
    int Action,
    ulong AuthorId,
    ulong? TargetId,
    string? Reason,
    DateTimeOffset CreatedAt
)
{
    /// <summary>Gets the changes, empty for an action that has none.</summary>
    public ImmutableArray<AuditChange> Changes { get; init; } = [];

    /// <summary>Gets the additional information, or <see langword="null"/>.</summary>
    public AuditOptions? Options { get; init; }
}

/// <summary>
/// An entry was added to the audit log of a guild (the Gateway event <c>GUILD_AUDIT_LOG_ENTRY_CREATE</c>), after the facts of the action it
/// records and in the same commit. Only queued when the bot has <c>VIEW_AUDIT_LOG</c>. A merge into an existing entry publishes none.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Entry">The entry.</param>
internal sealed record AuditLogEntryCreated(long Number, AuditLogEntrySnapshot Entry) : StateChange(Number);

/// <summary>What <c>GET /guilds/{guild_id}/audit-logs</c> asks for.</summary>
/// <param name="UserId">Only the actions of this user, or <see langword="null"/>.</param>
/// <param name="Action">Only the actions of this type, or <see langword="null"/>.</param>
/// <param name="TargetId">Only the actions about this target, or <see langword="null"/>.</param>
/// <param name="Before">Only entries with an ID below this one, or <see langword="null"/>; with it <paramref name="After"/> is ignored.</param>
/// <param name="After">Only entries with an ID above this one, or <see langword="null"/>.</param>
/// <param name="Limit">The most entries to return.</param>
internal sealed record AuditLogQuery(ulong? UserId, int? Action, ulong? TargetId, ulong? Before, ulong? After, int Limit);

/// <summary>A page of an audit log, detached.</summary>
/// <param name="Entries">The entries, by descending ID, ascending when the query has <c>after</c> alone.</param>
/// <param name="Users">The authors of those entries and the users they are about, by ascending ID, each once.</param>
internal sealed record AuditLogPage(ImmutableArray<AuditLogEntrySnapshot> Entries, ImmutableArray<UserSnapshot> Users)
{
    /// <summary>Gets the webhooks those entries are about and that still exist, by ascending ID.</summary>
    public ImmutableArray<WebhookDetails> Webhooks { get; init; } = [];

    /// <summary>Gets the threads those entries are about and that still exist, by ascending ID.</summary>
    public ImmutableArray<ChannelSnapshot> Threads { get; init; } = [];
}
