using System.Collections.Immutable;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

// Detached, immutable values copied from the mutable entities under the state lock.
// `CreatedAt` is the instant encoded in the entity's snowflake; `Ordinal` is the internal creation
// order used to break ties between entities created at the same instant.

/// <summary>Discord channel type values used by the fake (<c>ChannelType</c> in the spec; ADR 0013, § 1).</summary>
internal enum ChannelKind
{
    GuildText = 0,
    Dm = 1,
    GuildVoice = 2,

    /// <summary>
    /// Type 3: a group DM, a private channel of the bot with one to nine other users (ADR 0014, § 1), or of one to ten users without the
    /// bot (amendment 14B).
    /// </summary>
    GroupDm = 3,
    GuildCategory = 4,
    GuildAnnouncement = 5,

    /// <summary>Type 10: a thread of an announcement channel (ADR 0020).</summary>
    AnnouncementThread = 10,

    /// <summary>Type 11: a public thread of a text channel, or a post of a forum.</summary>
    PublicThread = 11,

    /// <summary>Type 12: a private thread of a text channel.</summary>
    PrivateThread = 12,
    GuildStageVoice = 13,
    GuildForum = 15,

    /// <summary>Type 16: described by the docs and typed by NetCord, absent from the spec's enumeration (ADR 0013, § 1).</summary>
    GuildMedia = 16,
}

/// <summary>What a permission overwrite applies to (<c>channel.mdx</c>, "Overwrite Object").</summary>
internal enum PermissionOverwriteKind
{
    Role = 0,
    Member = 1,
}

/// <summary>The permission overwrite of one role or user in a channel (ADR 0019, § 5).</summary>
/// <param name="TargetId">The role (the guild ID for <c>@everyone</c>) or the user.</param>
/// <param name="Kind">What <paramref name="TargetId"/> names.</param>
/// <param name="Allow">The bits granted; they win over <paramref name="Deny"/>.</param>
/// <param name="Deny">The bits refused.</param>
internal sealed record PermissionOverwriteValue(ulong TargetId, PermissionOverwriteKind Kind, ulong Allow, ulong Deny);

/// <summary>The family of a channel kind: it decides which block of fields the channel carries.</summary>
internal enum ChannelFamily
{
    Private,
    Text,
    Voice,
    Category,
    Forum,
    Thread,
}

/// <summary>The sorting group of a channel kind: <c>position</c> counts within a group, not across guild channels.</summary>
internal enum ChannelSortGroup
{
    None,
    Textual,
    Voice,
    Category,
}

/// <summary>What applies to a channel kind: the single source for the state, the wire and the seed (ADR 0013, § 1).</summary>
/// <param name="Family">The family of fields.</param>
/// <param name="SortGroup">The group <c>position</c> is counted in.</param>
/// <param name="CanHaveParent">Whether the channel can sit in a category.</param>
/// <param name="IsMessageable">Whether messages can be sent to the channel (enforced by the message operations of the state).</param>
/// <param name="TopicMaxLength">The maximum topic length, or 0 when the kind has no topic.</param>
/// <param name="HasNsfw">Whether the kind has the <c>nsfw</c> flag.</param>
/// <param name="HasSlowmode">Whether the kind has <c>rate_limit_per_user</c>.</param>
/// <param name="BitrateMax">The maximum bitrate, or 0 when the kind has none.</param>
/// <param name="UserLimitMax">The maximum user limit, or 0 when the kind has none.</param>
internal readonly record struct ChannelTraits(
    ChannelFamily Family,
    ChannelSortGroup SortGroup,
    bool CanHaveParent,
    bool IsMessageable,
    int TopicMaxLength,
    bool HasNsfw,
    bool HasSlowmode,
    int BitrateMax,
    int UserLimitMax
)
{
    /// <summary>Default bitrate of a new voice or stage channel (ADR 0013, lot C; observed on a voice channel, UR-010).</summary>
    internal const int DefaultBitrate = 64000;

    /// <summary>Gets whether the kind has default thread settings (<c>default_auto_archive_duration</c>, <c>default_thread_rate_limit_per_user</c>): text, announcement, forum and media.</summary>
    internal bool HasThreadDefaults => Family is ChannelFamily.Text or ChannelFamily.Forum;

    /// <summary>Gets whether typing in the channel is announced: not in a category, which accepts the request silently (observed, UR-141).</summary>
    internal bool AnnouncesTyping => Family is not ChannelFamily.Category;

    private static readonly ChannelKind[] TextConversions = [ChannelKind.GuildAnnouncement];
    private static readonly ChannelKind[] AnnouncementConversions = [ChannelKind.GuildText];

    /// <summary>
    /// The kinds a guild channel of the kind converts to, the kind itself excluded (ADR 0013, § 5): the only conversion is text &lt;-&gt; announcement.
    /// This is the reading <em>by kind</em>: it tells a channel that converts (<c>BASE_TYPE_CHOICES</c>) from one that never does
    /// (<c>CHANNEL_TYPE_CHANGE_INVALID</c>). What a guild lets a caller convert to is the other reading, in the state (<c>CanBecome</c>: the bot
    /// turns a channel into an announcement channel only in a guild with <c>NEWS</c>, ADR 0005, amendment 05C, and ADR 0018).
    /// </summary>
    /// <param name="kind">The kind of the channel.</param>
    /// <returns>The kinds it can become; empty for every other kind.</returns>
    internal static ReadOnlySpan<ChannelKind> ConvertibleTo(ChannelKind kind) =>
        kind switch
        {
            ChannelKind.GuildText => TextConversions,
            ChannelKind.GuildAnnouncement => AnnouncementConversions,
            _ => [],
        };

    /// <summary>
    /// The values <c>type</c> may take in a request about a guild channel of this kind: the kind itself and the conversions the caller is allowed in the
    /// guild, ascending (<c>(0,)</c> for a text channel of a guild without <c>NEWS</c>, <c>(0, 5)</c> for an announcement channel). Call it only for a kind
    /// that converts (<see cref="ConvertibleTo"/> is not empty): a channel that never converts is <c>CHANNEL_TYPE_CHANGE_INVALID</c>, not a list.
    /// </summary>
    /// <param name="kind">The kind of the channel.</param>
    /// <param name="allowedConversions">The kinds of <see cref="ConvertibleTo"/> the guild lets the caller convert to.</param>
    /// <returns>The values, ascending.</returns>
    internal static EquatableArray<int> TypeChoicesOf(ChannelKind kind, ReadOnlySpan<ChannelKind> allowedConversions)
    {
        var values = new List<int> { (int)kind };
        foreach (var target in allowedConversions)
        {
            values.Add((int)target);
        }

        values.Sort();
        return EquatableArray<int>.From(values);
    }

    /// <summary>Gets the traits of a channel kind.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The traits.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The kind is not modeled.</exception>
    internal static ChannelTraits Of(ChannelKind kind) =>
        kind switch
        {
            ChannelKind.Dm or ChannelKind.GroupDm => new(ChannelFamily.Private, ChannelSortGroup.None, false, true, 0, false, false, 0, 0),
            ChannelKind.GuildText => new(ChannelFamily.Text, ChannelSortGroup.Textual, true, true, 1024, true, true, 0, 0),
            ChannelKind.GuildAnnouncement => new(ChannelFamily.Text, ChannelSortGroup.Textual, true, true, 1024, true, true, 0, 0),
            ChannelKind.GuildVoice => new(ChannelFamily.Voice, ChannelSortGroup.Voice, true, true, 0, true, true, 96000, 99),
            ChannelKind.GuildStageVoice => new(ChannelFamily.Voice, ChannelSortGroup.Voice, true, true, 0, true, true, 64000, 10000),
            ChannelKind.GuildCategory => new(ChannelFamily.Category, ChannelSortGroup.Category, false, false, 0, false, false, 0, 0),
            ChannelKind.AnnouncementThread or ChannelKind.PublicThread or ChannelKind.PrivateThread => new(
                ChannelFamily.Thread,
                ChannelSortGroup.None,
                false,
                true,
                0,
                false,
                true,
                0,
                0
            ),
            ChannelKind.GuildForum or ChannelKind.GuildMedia => new(
                ChannelFamily.Forum,
                ChannelSortGroup.Textual,
                true,
                false,
                4096,
                true,
                true,
                0,
                0
            ),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "The channel kind is not modeled."),
        };
}

/// <summary>The settings of a voice or stage channel.</summary>
/// <param name="Bitrate">The bitrate in bits per second.</param>
/// <param name="UserLimit">The user limit, 0 for none.</param>
/// <param name="RtcRegion">The voice region override, or <see langword="null"/> for automatic.</param>
/// <param name="VideoQualityMode">The video quality mode (1 or 2), or <see langword="null"/> when not defined.</param>
internal sealed record VoiceSettings(int Bitrate, int UserLimit, string? RtcRegion, int? VideoQualityMode)
{
    /// <summary>Gets the settings of a new voice channel.</summary>
    internal static VoiceSettings Default { get; } = new(ChannelTraits.DefaultBitrate, 0, null, null);
}

/// <summary>The settings of a forum or media channel.</summary>
/// <param name="DefaultSortOrder">The default sort order of posts, or <see langword="null"/> for none.</param>
/// <param name="DefaultForumLayout">The default layout (0-2).</param>
internal sealed record ForumSettings(int? DefaultSortOrder, int DefaultForumLayout)
{
    /// <summary>Gets the settings of a new forum channel.</summary>
    internal static ForumSettings Default { get; } = new(null, 0);

    /// <summary>Gets the tags a post may carry, in the order they were given (ADR 0020, § 7).</summary>
    internal EquatableArray<ForumTag> AvailableTags { get; init; }

    /// <summary>Gets the emoji of the reaction button of a post, or <see langword="null"/> for none.</summary>
    internal ForumEmoji? DefaultReactionEmoji { get; init; }
}

/// <summary>A tag of a forum or media channel.</summary>
/// <param name="Id">The tag ID.</param>
/// <param name="Name">The name, unique in its channel.</param>
/// <param name="Moderated">Whether adding the tag to a post takes <c>MANAGE_THREADS</c>.</param>
/// <param name="EmojiId">The custom emoji of the guild shown with the tag, or <see langword="null"/>.</param>
/// <param name="EmojiName">The unicode emoji shown with the tag, or <see langword="null"/>.</param>
internal sealed record ForumTag(ulong Id, string Name, bool Moderated, ulong? EmojiId, string? EmojiName);

/// <summary>The default reaction emoji of a forum or media channel: a custom emoji of the guild or a unicode one.</summary>
/// <param name="EmojiId">The custom emoji, or <see langword="null"/>.</param>
/// <param name="EmojiName">The unicode emoji, or <see langword="null"/>.</param>
internal sealed record ForumEmoji(ulong? EmojiId, string? EmojiName);

/// <summary>What only a group DM carries; <see langword="null"/> for every other kind (ADR 0014, § 1).</summary>
/// <param name="OwnerId">The creator of the group.</param>
/// <param name="IconHash">The icon hash, or <see langword="null"/> for none.</param>
/// <param name="ApplicationId">The application that created the group, or <see langword="null"/> for none.</param>
/// <param name="Managed">Whether the channel is managed by an application via the <c>gdm.join</c> OAuth2 scope.</param>
internal sealed record GroupDmSettings(ulong OwnerId, string? IconHash, ulong? ApplicationId, bool Managed);

internal sealed record UserSnapshot(
    ulong Id,
    string Username,
    string? GlobalName,
    string? AvatarHash,
    string? BannerHash,
    bool IsBot,
    DateTimeOffset CreatedAt,
    long Ordinal
);

internal sealed record ApplicationSnapshot(ulong Id, string Name, string Description, DateTimeOffset CreatedAt, long Ordinal)
{
    /// <summary>Gets the ID of the bot user; it equals <see cref="Id"/>.</summary>
    internal ulong BotUserId => Id;
}

internal sealed record BotIdentitySnapshot(UserSnapshot User, ApplicationSnapshot Application);

internal sealed record GuildSnapshot(
    ulong Id,
    string Name,
    ulong OwnerId,
    string? IconHash,
    string? Description,
    DateTimeOffset CreatedAt,
    long Ordinal
)
{
    /// <summary>Gets the settings a guild update changes (verification level, channels it points to, images…).</summary>
    internal GuildSettings Settings { get; init; } = GuildSettings.Default;

    /// <summary>Gets the guild features, without duplicates, in the order they were given; every projection of a guild renders them.</summary>
    internal EquatableArray<string> Features { get; init; }

    /// <summary>Gets the custom emojis, in creation order: every projection of a guild goes through <c>FakeDiscordState.SnapshotOf</c>.</summary>
    internal EquatableArray<EmojiSnapshot> Emojis { get; init; }

    /// <summary>Gets the guild stickers, in creation order, filled like <see cref="Emojis"/>.</summary>
    internal EquatableArray<StickerSnapshot> Stickers { get; init; }
}

internal sealed record ChannelSnapshot(
    ulong Id,
    ChannelKind Kind,
    ulong? GuildId,
    string? Name,
    string? Topic,
    int Position,
    bool Nsfw,
    int RateLimitPerUser,
    ulong? LastMessageId,
    ImmutableArray<ulong> RecipientIds,
    ulong? ParentId,
    int Flags,
    int? DefaultAutoArchiveDuration,
    int? DefaultThreadRateLimitPerUser,
    VoiceSettings? Voice,
    ForumSettings? Forum,
    DateTimeOffset CreatedAt,
    long Ordinal
)
{
    /// <summary>Gets when the most recent message was pinned in the channel, or <see langword="null"/> when it has no pin date (never pinned, or unpinned since).</summary>
    internal DateTimeOffset? LastPinTimestamp { get; init; }

    /// <summary>
    /// Gets whether a message was ever pinned in the channel, even if none is any more: only <c>GUILD_CREATE</c> shows it, with a
    /// <see langword="null"/> <c>last_pin_timestamp</c> instead of an absent one (observed, UR-142).
    /// </summary>
    internal bool WasEverPinned { get; init; }

    /// <summary>Gets the permission overwrites of a guild channel, one per target, in the order they were added (ADR 0019, § 5).</summary>
    internal EquatableArray<PermissionOverwriteValue> Overwrites { get; init; }

    /// <summary>Gets the group DM block, present exactly for a <see cref="ChannelKind.GroupDm"/> (ADR 0014, § 1).</summary>
    internal GroupDmSettings? Group { get; init; }

    /// <summary>Gets whether this is a private channel the bot is not part of (ADR 0014, amendment 14B); always <see langword="false"/> for a guild channel.</summary>
    internal bool BotAbsent { get; init; }

    /// <summary>Gets the thread block, present exactly for a thread (ADR 0020, § 1).</summary>
    internal ThreadSnapshot? Thread { get; init; }

    /// <summary>Gets what applies to this channel's kind.</summary>
    internal ChannelTraits Traits => ChannelTraits.Of(Kind);
}

internal sealed record RoleSnapshot(
    ulong Id,
    ulong GuildId,
    string Name,
    ulong Permissions,
    int Color,
    bool Hoist,
    bool Mentionable,
    bool Managed,
    int Position,
    DateTimeOffset CreatedAt,
    long Ordinal
)
{
    /// <summary>Gets whether this is the guild's <c>@everyone</c> role (same ID as the guild).</summary>
    internal bool IsEveryone => Id == GuildId;

    /// <summary>Gets the secondary color of a gradient role, or <see langword="null"/> (M1-REST-08).</summary>
    internal int? SecondaryColor { get; init; }

    /// <summary>Gets the tertiary color of a holographic role, or <see langword="null"/> (M1-REST-08).</summary>
    internal int? TertiaryColor { get; init; }

    /// <summary>Gets the icon hash derived from the uploaded image, or <see langword="null"/> (M1-REST-08).</summary>
    internal string? IconHash { get; init; }

    /// <summary>Gets the Unicode emoji of the role, or <see langword="null"/> (M1-REST-08).</summary>
    internal string? UnicodeEmoji { get; init; }

    /// <summary>Gets the bot the role is managed for (<c>tags.bot_id</c>), or <see langword="null"/> (ADR 0019, § 3).</summary>
    internal ulong? BotId { get; init; }
}

internal sealed record MemberSnapshot(
    ulong GuildId,
    ulong UserId,
    string? Nick,
    ImmutableArray<ulong> RoleIds,
    DateTimeOffset JoinedAt,
    bool Deaf,
    bool Mute,
    long Ordinal
)
{
    /// <summary>Gets the member's guild avatar hash, or <see langword="null"/> when the member uses their user avatar.</summary>
    internal string? AvatarHash { get; init; }

    /// <summary>Gets the member's guild banner hash, or <see langword="null"/> for none.</summary>
    internal string? BannerHash { get; init; }

    /// <summary>Gets when the member's timeout ends, as stored: <see langword="null"/> for none, possibly an instant already passed.</summary>
    internal DateTimeOffset? CommunicationDisabledUntil { get; init; }

    /// <summary>Gets the guild member flags bitfield.</summary>
    internal int Flags { get; init; }
}

/// <summary>A guild member with the user it represents, as the member routes read it (the Discord <c>user</c> field of a member).</summary>
/// <param name="Member">The membership.</param>
/// <param name="User">The user.</param>
internal sealed record MemberDetails(MemberSnapshot Member, UserSnapshot User);

internal sealed record MessageSnapshot(
    ulong Id,
    ulong ChannelId,
    ulong? GuildId,
    ulong AuthorId,
    string Content,
    DateTimeOffset Timestamp,
    DateTimeOffset? EditedTimestamp,
    bool Tts,
    bool Pinned,
    int Type,
    int Flags,
    long Ordinal
)
{
    /// <summary>Gets the embeds, in order.</summary>
    internal ImmutableArray<EmbedValue> Embeds { get; init; } = [];

    /// <summary>Gets the attachments, in order.</summary>
    internal ImmutableArray<AttachmentValue> Attachments { get; init; } = [];

    /// <summary>Gets the IDs of the mentioned users, in order of appearance.</summary>
    internal ImmutableArray<ulong> MentionUserIds { get; init; } = [];

    /// <summary>Gets the IDs of the mentioned roles, in order of appearance.</summary>
    internal ImmutableArray<ulong> MentionRoleIds { get; init; } = [];

    /// <summary>Gets whether <c>@everyone</c> or <c>@here</c> was mentioned (and allowed).</summary>
    internal bool MentionEveryone { get; init; }

    /// <summary>Gets the reply target, or <see langword="null"/> for a message that replies to nothing.</summary>
    internal MessageReferenceValue? Reference { get; init; }

    /// <summary>Gets the replied-to message as it is now (one level only), or <see langword="null"/> when none or since deleted.</summary>
    internal MessageSnapshot? ReferencedMessage { get; init; }

    /// <summary>
    /// Gets whether the message replies to a response of the bot to an interaction, followups included (M3-04C). Fixed when the message is
    /// created: unlike <see cref="ReferencedMessage"/>, it outlives the replied-to message, and the copy a <see cref="ReferencedMessage"/> holds
    /// has it too. Read by <see cref="MessageContentAccess"/> only, never written on the wire.
    /// </summary>
    internal bool RepliesToInteractionResponse { get; init; }

    /// <summary>Gets the nonce sent by the client, if any.</summary>
    internal string? Nonce { get; init; }

    /// <summary>Gets whether <see cref="Nonce"/> was sent as a JSON number.</summary>
    internal bool NumericNonce { get; init; }

    /// <summary>Gets the reactions, in the order of the first reaction with each emoji.</summary>
    internal ImmutableArray<ReactionSnapshot> Reactions { get; init; } = [];

    /// <summary>
    /// Gets the components of the message (a detached, normalized JSON array): <c>[]</c> for a message without any, never <see langword="null"/>.
    /// </summary>
    internal JsonElement Components { get; init; } = MessageComponents.Empty;

    /// <summary>Gets the poll the message was created with, or <see langword="null"/> for a message without one.</summary>
    internal PollValue? Poll { get; init; }

    /// <summary>Gets the message a forward copied, or <see langword="null"/> for a message that is not a forward.</summary>
    internal ForwardedMessageValue? Forwarded { get; init; }

    /// <summary>Gets the stickers the message was sent with, as they were then, in the order they were sent.</summary>
    internal ImmutableArray<MessageStickerValue> Stickers { get; init; } = [];

    /// <summary>
    /// Gets what the interaction that created the message remembers of it (<c>webhook_id</c>, <c>application_id</c>, <c>interaction_metadata</c>,
    /// M2-15), or <see langword="null"/> for a message no interaction created.
    /// </summary>
    internal MessageInteractionValue? Interaction { get; init; }

    /// <summary>
    /// Gets what the message keeps of the webhook that sent it (incoming or follower), its author included, or <see langword="null"/> for a
    /// message of a user or of an interaction.
    /// </summary>
    internal MessageWebhookValue? Webhook { get; init; }

    /// <summary>
    /// Gets the channel of the first original of a copy received from a followed channel, whose attachment URLs the copy keeps, or
    /// <see langword="null"/> for any other message.
    /// </summary>
    internal ulong? AttachmentSourceChannelId { get; init; }

    /// <summary>Gets the channel the URLs of the attachments name: the message's own, or <see cref="AttachmentSourceChannelId"/>.</summary>
    internal ulong AttachmentChannelId => AttachmentSourceChannelId ?? ChannelId;

    /// <summary>Gets the <c>mention_channels</c> of a copy received from a followed channel; empty for any other message.</summary>
    internal ImmutableArray<ChannelMentionValue> ChannelMentions { get; init; } = [];

    /// <summary>
    /// Gets the thread of the message's ID in its channel (the thread the message started, or its <c>THREAD_CREATED</c> message), as it was
    /// when the snapshot was taken, or <see langword="null"/>.
    /// </summary>
    internal ChannelSnapshot? Thread { get; init; }
}

/// <summary>
/// A guild with its <c>@everyone</c> role, its owner's membership and, if requested, the bot's membership, as produced by the single
/// guild-creating commit. When the bot owns the guild, <see cref="OwnerMember"/> and <see cref="BotMember"/> are the same membership.
/// </summary>
internal sealed record GuildCreation(GuildSnapshot Guild, RoleSnapshot Everyone, MemberSnapshot OwnerMember, MemberSnapshot? BotMember)
{
    /// <summary>Gets the managed role created for the bot with the guild, or <see langword="null"/> (ADR 0019, § 3).</summary>
    internal RoleSnapshot? BotRole { get; init; }
}

/// <summary>
/// A detached picture of the whole state (messages excluded) taken under the lock, together with the
/// number of the last committed change it already reflects.
/// </summary>
internal sealed record StateProjection(
    long LastChangeNumber,
    BotIdentitySnapshot? Bot,
    ImmutableArray<UserSnapshot> Users,
    ImmutableArray<GuildSnapshot> Guilds,
    ImmutableArray<ChannelSnapshot> Channels,
    ImmutableArray<RoleSnapshot> Roles,
    ImmutableArray<MemberSnapshot> Members
)
{
    /// <summary>
    /// Gets the guilds the bot is a member of, complete, in guild creation order: the source of <c>READY.guilds</c> and of the initial
    /// <c>GUILD_CREATE</c> of a session (ADR 0009, § 5). Empty without a bot identity.
    /// </summary>
    internal ImmutableArray<GuildProjection> BotGuilds { get; init; } = [];
}
