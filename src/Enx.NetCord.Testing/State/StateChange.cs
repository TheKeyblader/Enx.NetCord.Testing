using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// A committed business fact. <see cref="Number"/> is the fake-wide, strictly increasing change number
/// (not the Gateway sequence <c>s</c>). Payloads are immutable values captured at commit; a fact may map
/// to no Discord event at all. The Gateway translates facts explicitly (no cast of a generic payload).
/// </summary>
internal abstract record StateChange(long Number);

internal sealed record BotIdentityCreated(long Number, UserSnapshot User, ApplicationSnapshot Application) : StateChange(Number);

internal sealed record UserCreated(long Number, UserSnapshot User) : StateChange(Number);

/// <summary>A user changed; the snapshot is the user after the change (the Gateway turns it into <c>USER_UPDATE</c>).</summary>
internal sealed record UserUpdated(long Number, UserSnapshot User) : StateChange(Number);

/// <summary>
/// A guild was created with its <c>@everyone</c> role, its owner's membership (<see cref="OwnerMember"/>: the owner joins in the same
/// commit, without a <see cref="MemberAdded"/>) and, when the bot joined in the same commit, the bot's membership
/// (<see cref="BotMember"/>, <see langword="null"/> for a guild the bot cannot see; the same membership as the owner's when the bot owns the guild).
/// </summary>
internal sealed record GuildCreated(
    long Number,
    GuildSnapshot Guild,
    RoleSnapshot Everyone,
    MemberSnapshot OwnerMember,
    MemberSnapshot? BotMember
) : StateChange(Number)
{
    /// <summary>
    /// Gets the complete guild as the bot receives it when it joined in the same commit (the Gateway turns it into <c>GUILD_CREATE</c>,
    /// ADR 0009, § 5); <see langword="null"/> exactly when <see cref="BotMember"/> is.
    /// </summary>
    internal GuildProjection? Projection { get; init; }
}

/// <summary>
/// The bot joined an existing guild (ADR 0009, § 5): published in the same commit, right after the bot's <see cref="MemberAdded"/>; the
/// projection is the guild after the join (the Gateway turns it into <c>GUILD_CREATE</c>). A guild created with the bot carries its
/// projection on <see cref="GuildCreated.Projection"/> instead.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Guild">The complete guild after the join.</param>
internal sealed record BotJoinedGuild(long Number, GuildProjection Guild) : StateChange(Number);

/// <summary>
/// The application was installed in a guild without its bot user (ADR 0004, amendment 04L). No Gateway event: an installation is not a
/// membership. Its end has no fact of its own, the bot's <see cref="MemberRemoved"/> carries it in the same commit.
/// </summary>
internal sealed record ApplicationInstalled(long Number, ulong GuildId) : StateChange(Number);

/// <summary>A guild changed (name, description, settings…); the snapshot is the guild after the change (the Gateway turns it into <c>GUILD_UPDATE</c>).</summary>
internal sealed record GuildUpdated(long Number, GuildSnapshot Guild) : StateChange(Number)
{
    /// <summary>
    /// Gets the guild's roles in the order of <c>GET /guilds/{guild_id}</c>, for the guild object of <c>GUILD_UPDATE</c> (attached at publication,
    /// <c>WithGatewayContextUnderLock</c>); empty until then.
    /// </summary>
    internal ImmutableArray<RoleSnapshot> Roles { get; init; } = [];
}

/// <summary>
/// A channel was created (the Gateway turns a guild channel or a group DM into <c>CHANNEL_CREATE</c>, and ignores a 1:1 DM).
/// </summary>
internal sealed record ChannelCreated(long Number, ChannelSnapshot Channel) : StateChange(Number)
{
    /// <summary>Gets the recipients of a group DM, in the channel's order (attached at publication, <c>WithGatewayContextUnderLock</c>); empty otherwise.</summary>
    internal ImmutableArray<UserSnapshot> Recipients { get; init; } = [];
}

/// <summary>A guild channel changed; the snapshot is the channel after the change (the Gateway turns it into <c>CHANNEL_UPDATE</c>).</summary>
internal sealed record ChannelUpdated(long Number, ChannelSnapshot Channel) : StateChange(Number)
{
    /// <summary>Gets the recipients of a group DM, in the channel's order (attached at publication, <c>WithGatewayContextUnderLock</c>); empty otherwise.</summary>
    internal ImmutableArray<UserSnapshot> Recipients { get; init; } = [];
}

/// <summary>
/// A guild channel was deleted, or the bot left a group DM; the snapshot is the channel as it was (the Gateway turns it into <c>CHANNEL_DELETE</c>).
/// </summary>
internal sealed record ChannelDeleted(long Number, ChannelSnapshot Channel) : StateChange(Number)
{
    /// <summary>Gets the recipients of a group DM, in the channel's order (attached at publication, <c>WithGatewayContextUnderLock</c>); empty otherwise.</summary>
    internal ImmutableArray<UserSnapshot> Recipients { get; init; } = [];
}

/// <summary>
/// A thread was created (ADR 0020); the snapshot is the thread once its owner joined. A thread has its own facts, never
/// <see cref="ChannelCreated"/> and the like, which announce channels.
/// </summary>
internal sealed record ThreadCreated(long Number, ChannelSnapshot Thread) : StateChange(Number);

/// <summary>
/// A thread changed: an accepted <c>PATCH</c>, its archival for inactivity, or a message that unarchived it. A message sent or deleted changes
/// its counters without this fact.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Thread">The thread after the change, with the bot's membership of it.</param>
/// <param name="Unarchived">Whether the change took the thread out of the archive.</param>
internal sealed record ThreadUpdated(long Number, ChannelSnapshot Thread, bool Unarchived) : StateChange(Number);

/// <summary>Members joined or left a thread; the snapshot is the thread after the change.</summary>
/// <param name="Number">The change number.</param>
/// <param name="Thread">The thread.</param>
/// <param name="Added">The members that joined, with their guild membership and user.</param>
/// <param name="RemovedIds">The IDs of the users that left.</param>
/// <param name="IsCreation">Whether the members joined by the creation of the thread.</param>
internal sealed record ThreadMembersUpdated(
    long Number,
    ChannelSnapshot Thread,
    ImmutableArray<ThreadMemberDetails> Added,
    ImmutableArray<ulong> RemovedIds,
    bool IsCreation
) : StateChange(Number);

/// <summary>
/// A thread was deleted; the snapshot is the thread as it was. The threads a deleted channel takes with it have no fact of their own.
/// </summary>
internal sealed record ThreadDeleted(long Number, ChannelSnapshot Thread) : StateChange(Number);

/// <summary>
/// The bot gained access to channels, or to the private threads of channels it already saw (the Gateway turns it into
/// <c>THREAD_LIST_SYNC</c>). Losing access has no fact.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelIds">The channels, by ascending ID, those without an active thread included.</param>
/// <param name="Threads">The active threads of these channels the bot now sees, by ascending ID, with its membership of them.</param>
internal sealed record ThreadAccessGained(
    long Number,
    ulong GuildId,
    ImmutableArray<ulong> ChannelIds,
    ImmutableArray<ChannelSnapshot> Threads
) : StateChange(Number);

/// <summary>
/// A user other than the bot left or was removed from a group DM (ADR 0014, § 5); the channel is the one after the removal. Discord documents
/// no event for it: the Gateway sends nothing.
/// </summary>
internal sealed record ChannelRecipientRemoved(long Number, ChannelSnapshot Channel, UserSnapshot User) : StateChange(Number);

internal sealed record RoleCreated(long Number, RoleSnapshot Role) : StateChange(Number);

/// <summary>A role changed (settings or position); the snapshot is the role after the change (the Gateway turns it into <c>GUILD_ROLE_UPDATE</c>).</summary>
internal sealed record RoleUpdated(long Number, RoleSnapshot Role) : StateChange(Number);

/// <summary>
/// A role was deleted; the snapshot is the role as it was (the Gateway turns it into <c>GUILD_ROLE_DELETE</c>, which carries only the IDs). The
/// members that had it lose it in the same commit, which publishes one <see cref="MemberUpdated"/> for each before this fact (observed, UR-024).
/// </summary>
internal sealed record RoleDeleted(long Number, RoleSnapshot Role) : StateChange(Number);

internal sealed record MemberAdded(long Number, MemberSnapshot Member, UserSnapshot User) : StateChange(Number);

/// <summary>A membership changed (nickname, roles, timeout…); the snapshot is the member after the change (the Gateway turns it into <c>GUILD_MEMBER_UPDATE</c>).</summary>
internal sealed record MemberUpdated(long Number, MemberSnapshot Member, UserSnapshot User) : StateChange(Number);

/// <summary>A member left or was removed; the snapshot is the member as it was (the Gateway turns it into <c>GUILD_MEMBER_REMOVE</c>).</summary>
internal sealed record MemberRemoved(long Number, MemberSnapshot Member, UserSnapshot User) : StateChange(Number);

/// <summary>
/// A member joined, moved in or left a voice or stage channel, or changed its flags there; the snapshot is the voice state after the change, with
/// a <see langword="null"/> channel once the member left (the Gateway turns it into <c>VOICE_STATE_UPDATE</c>).
/// </summary>
internal sealed record VoiceStateUpdated(long Number, VoiceStateSnapshot VoiceState, MemberDetails Member) : StateChange(Number);

/// <summary>
/// The presence of a member of a guild changed (the Gateway turns it into <c>PRESENCE_UPDATE</c>): one fact per guild of the user, published by
/// ascending guild ID. The snapshot carries all the dispatch writes; its presence is <see langword="null"/> once the user is offline.
/// </summary>
internal sealed record PresenceUpdated(long Number, ulong GuildId, PresenceSnapshot Presence) : StateChange(Number);

/// <summary>
/// A webhook of a channel was created, changed or deleted (the Gateway turns it into <c>WEBHOOKS_UPDATE</c>, which carries the guild and the
/// channel only). A move publishes one for each channel.
/// </summary>
internal sealed record WebhooksUpdated(long Number, ulong GuildId, ulong ChannelId) : StateChange(Number);

/// <summary>A message was created (the Gateway turns it into <c>MESSAGE_CREATE</c>).</summary>
internal sealed record MessageCreated(long Number, MessageSnapshot Message, UserSnapshot Author, MemberSnapshot? AuthorMember)
    : StateChange(Number)
{
    /// <summary>Gets the users the message names besides its author, and their memberships (attached at publication, <c>WithGatewayContextUnderLock</c>).</summary>
    internal MessageUsers Users { get; init; } = MessageUsers.Empty;
}

/// <summary>A message changed: edit, pin, unpin, crosspost… (the Gateway turns it into <c>MESSAGE_UPDATE</c>).</summary>
internal sealed record MessageEdited(long Number, MessageSnapshot Message, UserSnapshot Author, MemberSnapshot? AuthorMember)
    : StateChange(Number)
{
    /// <summary>Gets the users the message names besides its author, and their memberships (attached at publication, <c>WithGatewayContextUnderLock</c>).</summary>
    internal MessageUsers Users { get; init; } = MessageUsers.Empty;
}

/// <summary>
/// The users a message names besides its author (mentions, and the author and mentions of the replied-to message), with their membership in
/// the message's guild: what a Gateway message payload needs (<c>mentions</c> with a partial <c>member</c>) and the fact alone does not carry.
/// Attached by the state when it publishes the fact to the Gateway (<c>FakeDiscordState.WithGatewayContextUnderLock</c>), so the translation
/// never reads the state.
/// </summary>
/// <param name="Users">The users, without duplicates.</param>
/// <param name="Members">The memberships of those users in the message's guild; empty in a DM.</param>
internal sealed record MessageUsers(ImmutableArray<UserSnapshot> Users, ImmutableArray<MemberSnapshot> Members)
{
    /// <summary>Gets the value of a fact nothing was attached to.</summary>
    internal static MessageUsers Empty { get; } = new([], []);
}

/// <summary>
/// A message was deleted (the Gateway turns it into <c>MESSAGE_DELETE</c>). <see cref="IsEphemeral"/> tells an ephemeral interaction message
/// apart, since the fact carries IDs only: the Gateway shapes its dispatch like the other facts of an ephemeral message (intent
/// <c>DIRECT_MESSAGES</c>, no <c>guild_id</c>; ADR 0007, amendment 07B, § 2, M3-03).
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild of the channel, or <see langword="null"/> in a DM.</param>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
/// <param name="IsEphemeral">Whether the message was an ephemeral interaction message (flag 64), kept apart from its channel.</param>
internal sealed record MessageDeleted(long Number, ulong? GuildId, ulong ChannelId, ulong MessageId, bool IsEphemeral = false)
    : StateChange(Number);

/// <summary>Several messages of one channel were deleted at once (the Gateway turns it into <c>MESSAGE_DELETE_BULK</c>).</summary>
internal sealed record MessagesBulkDeleted(long Number, ulong? GuildId, ulong ChannelId, ImmutableArray<ulong> MessageIds)
    : StateChange(Number);
