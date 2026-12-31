using System.Collections.Immutable;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

// Mutable server-side entities. They never leave FakeDiscordState: callers only get snapshots.
// Relations are IDs, not references.

internal sealed class UserEntity(ulong id, string username, long ordinal)
{
    internal ulong Id { get; } = id;
    internal long Ordinal { get; } = ordinal;
    internal string Username { get; set; } = username;
    internal string? GlobalName { get; set; }
    internal string? AvatarHash { get; set; }
    internal string? BannerHash { get; set; }
    internal bool IsBot { get; set; }

    // Set by the seed only; never on the wire, so it is in no snapshot (ADR 0004, amendment 04S).
    internal bool RefusesBotDirectMessages { get; set; }

    internal UserSnapshot ToSnapshot() => new(Id, Username, GlobalName, AvatarHash, BannerHash, IsBot, Snowflake.CreatedAt(Id), Ordinal);
}

internal sealed class ApplicationEntity(ulong id, string name, long ordinal)
{
    internal ulong Id { get; } = id;
    internal long Ordinal { get; } = ordinal;
    internal string Name { get; set; } = name;
    internal string Description { get; set; } = string.Empty;

    // The application's custom emojis, in creation order.
    internal List<ulong> EmojiIds { get; } = [];

    internal ApplicationSnapshot ToSnapshot() => new(Id, Name, Description, Snowflake.CreatedAt(Id), Ordinal);
}

internal sealed class GuildEntity(ulong id, string name, ulong ownerId, long ordinal)
{
    internal ulong Id { get; } = id;
    internal long Ordinal { get; } = ordinal;
    internal string Name { get; set; } = name;

    // Every guild has an owner, who is one of its members (ADR 0004, amendment 04D); nothing transfers or removes it.
    internal ulong OwnerId { get; } = ownerId;
    internal string? IconHash { get; set; }
    internal string? Description { get; set; }

    // The settings PATCH /guilds/{guild_id} changes: replaced as a whole (the record is immutable).
    internal GuildSettings Settings { get; set; } = GuildSettings.Default;

    // The guild features, without duplicates, in the order given (ADR 0018, § 1). Outside Settings: PATCH /guilds/{guild_id} does not
    // change them.
    internal EquatableArray<string> Features { get; set; }

    // An administrator authorized the application with the applications.commands scope alone (ADR 0004, amendment 04L). Set by
    // InstallApplication, cleared when the bot leaves. Only GuildAccess.IsApplicationInstalled reads it: nothing the bot reads of a
    // guild shows it, so it is in neither the snapshot nor the projection.
    internal bool ApplicationAuthorized { get; set; }

    // The managed role Discord creates for a bot invited with permissions (ADR 0019, § 3); null without it, and again once the bot left.
    internal ulong? BotRoleId { get; set; }

    // Children in creation order.
    internal List<ulong> ChannelIds { get; } = [];

    // The threads, never in ChannelIds (ADR 0020, § 1): neither the channel list nor the channel limits count them.
    internal SortedSet<ulong> ThreadIds { get; } = [];

    // The scheduled events, completed and canceled ones included (ADR 0022).
    internal SortedSet<ulong> ScheduledEventIds { get; } = [];
    internal List<ulong> RoleIds { get; } = [];
    internal List<ulong> MemberUserIds { get; } = [];
    internal List<ulong> EmojiIds { get; } = [];
    internal List<ulong> StickerIds { get; } = [];

    // The audit log, by creation order, so by ascending ID (ADR 0023). Its entries stay when the bot leaves.
    internal List<AuditLogEntrySnapshot> AuditLog { get; } = [];

    internal GuildSnapshot ToSnapshot() =>
        new(Id, Name, OwnerId, IconHash, Description, Snowflake.CreatedAt(Id), Ordinal) { Settings = Settings, Features = Features };
}

internal sealed class ChannelEntity(ulong id, ChannelKind kind, long ordinal)
{
    internal ulong Id { get; } = id;

    // Changes only by the text <-> announcement conversion of UpdateChannel (ADR 0013, § 5), which stays in the text family.
    internal ChannelKind Kind { get; set; } = kind;
    internal long Ordinal { get; } = ordinal;
    internal ulong? GuildId { get; set; }
    internal string? Name { get; set; }
    internal string? Topic { get; set; }
    internal int Position { get; set; }
    internal bool Nsfw { get; set; }
    internal int RateLimitPerUser { get; set; }
    internal ulong? LastMessageId { get; set; }

    // The time of the most recent pin of the channel; never earlier than a message that is still pinned (FakeDiscordState.NextPinTime).
    internal DateTimeOffset? LastPinTimestamp
    {
        get;
        set
        {
            field = value;
            WasEverPinned |= value is not null;
        }
    }

    // True from the first pin on, even once nothing is pinned any more: GUILD_CREATE tells the two apart (observed, UR-142).
    internal bool WasEverPinned { get; private set; }
    internal List<ulong> RecipientIds { get; } = [];

    // True for a private channel created without the bot, and for it alone (ADR 0014, amendment 14B): the bot's presence is fixed at creation.
    // RecipientIds then lists every participant.
    internal bool BotAbsent { get; init; }

    // The category the channel sits in (ADR 0013, § 2); always null for a category and for a DM.
    internal ulong? ParentId { get; set; }
    internal int Flags { get; set; }
    internal int? DefaultAutoArchiveDuration { get; set; }

    // The permission overwrites of a guild channel, one per target, in the order they were added; replaced as a whole on every write
    // (ADR 0019, § 5). Always empty for a private channel.
    internal ImmutableArray<PermissionOverwriteValue> Overwrites { get; set; } = [];

    // Null until set: a text or announcement channel does not send the field before (UR-010); a forum sends 0.
    internal int? DefaultThreadRateLimitPerUser { get; set; }

    // Family blocks: Voice is set exactly for the voice family, Forum exactly for the forum family, Thread exactly for the thread family.
    internal VoiceSettings? Voice { get; set; }
    internal ForumSettings? Forum { get; set; }
    internal ThreadSettings? Thread { get; init; }

    // Set exactly for a group DM (ADR 0014, § 1).
    internal GroupDmSettings? Group { get; set; }

    // The threads of the channel, by ascending ID; its ParentId is this channel.
    internal SortedSet<ulong> ThreadIds { get; } = [];

    // The latest archive_timestamp given to a thread of this channel: the next one is at least a second later (NextArchiveTime).
    internal DateTimeOffset? LastThreadArchiveTimestamp { get; set; }

    // Message IDs ordered by ID (Discord's ordering), for list queries.
    internal ChannelMessageIds MessageIds { get; } = new();

    internal ChannelSnapshot ToSnapshot() =>
        new(
            Id,
            Kind,
            GuildId,
            Name,
            Topic,
            Position,
            Nsfw,
            RateLimitPerUser,
            LastMessageId,
            [.. RecipientIds],
            ParentId,
            Flags,
            DefaultAutoArchiveDuration,
            DefaultThreadRateLimitPerUser,
            Voice,
            Forum,
            Snowflake.CreatedAt(Id),
            Ordinal
        )
        {
            LastPinTimestamp = LastPinTimestamp,
            Overwrites = new EquatableArray<PermissionOverwriteValue>(Overwrites),
            WasEverPinned = WasEverPinned,
            Group = Group,
            BotAbsent = BotAbsent,
            Thread = Thread is { } thread
                ? new ThreadSnapshot(
                    thread.OwnerId,
                    thread.Archived,
                    thread.ArchiveTimestamp,
                    thread.AutoArchiveDuration,
                    thread.Locked,
                    thread.Invitable,
                    thread.CreateTimestamp,
                    thread.LastActivityAt,
                    thread.StartedFromMessage
                )
                {
                    // The first message of a post has the ID of the thread and is not counted (hypothesis T10); it was sent, deleted or not.
                    MessageCount = MessageIds.Count - (thread.AppliedTagIds is not null && MessageIds.Contains(Id) ? 1 : 0),
                    TotalMessageSent = MessageIds.EverAdded - (thread.AppliedTagIds is null ? 0 : 1),
                    MemberCount = thread.Members.Count,
                    AppliedTagIds = thread.AppliedTagIds is { } tags ? new EquatableArray<ulong>(tags) : null,
                }
                : null,
        };
}

internal sealed class RoleEntity(ulong id, ulong guildId, string name, long ordinal)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal long Ordinal { get; } = ordinal;
    internal string Name { get; set; } = name;
    internal ulong Permissions { get; set; }
    internal int Color { get; set; }
    internal bool Hoist { get; set; }
    internal bool Mentionable { get; set; }
    internal bool Managed { get; set; }

    // The bot the role is managed for (tags.bot_id); null for any other role.
    internal ulong? BotId { get; set; }
    internal int Position { get; set; }
    internal int? SecondaryColor { get; set; }
    internal int? TertiaryColor { get; set; }
    internal string? IconHash { get; set; }
    internal string? UnicodeEmoji { get; set; }

    internal RoleSnapshot ToSnapshot() =>
        new(Id, GuildId, Name, Permissions, Color, Hoist, Mentionable, Managed, Position, Snowflake.CreatedAt(Id), Ordinal)
        {
            SecondaryColor = SecondaryColor,
            TertiaryColor = TertiaryColor,
            IconHash = IconHash,
            UnicodeEmoji = UnicodeEmoji,
            BotId = BotId,
        };
}

internal sealed class MemberEntity(ulong guildId, ulong userId, DateTimeOffset joinedAt, long ordinal)
{
    internal ulong GuildId { get; } = guildId;
    internal ulong UserId { get; } = userId;
    internal long Ordinal { get; } = ordinal;
    internal DateTimeOffset JoinedAt { get; set; } = joinedAt;
    internal string? Nick { get; set; }
    internal bool Deaf { get; set; }
    internal bool Mute { get; set; }

    // The guild-specific profile (PATCH /guilds/{guild_id}/members/{user_id} and /@me).
    internal string? AvatarHash { get; set; }
    internal string? BannerHash { get; set; }
    internal DateTimeOffset? CommunicationDisabledUntil { get; set; }
    internal int Flags { get; set; }

    // Excludes the implicit @everyone role, as the Discord `roles` member field does.
    internal List<ulong> RoleIds { get; } = [];

    internal MemberSnapshot ToSnapshot() =>
        new(GuildId, UserId, Nick, [.. RoleIds], JoinedAt, Deaf, Mute, Ordinal)
        {
            AvatarHash = AvatarHash,
            BannerHash = BannerHash,
            CommunicationDisabledUntil = CommunicationDisabledUntil,
            Flags = Flags,
        };
}

internal sealed class MessageEntity(ulong id, ulong channelId, ulong authorId, long ordinal)
{
    internal ulong Id { get; } = id;
    internal ulong ChannelId { get; } = channelId;
    internal ulong AuthorId { get; } = authorId;
    internal long Ordinal { get; } = ordinal;
    internal string Content { get; set; } = string.Empty;
    internal DateTimeOffset? EditedTimestamp { get; set; }
    internal bool Tts { get; set; }

    // When the message was pinned (second precision, see FakeDiscordState.NextPinTime); null when it is not pinned.
    internal DateTimeOffset? PinnedAt { get; set; }
    internal bool Pinned => PinnedAt is not null;
    internal int Type { get; set; }
    internal int Flags { get; set; }
    internal List<EmbedValue> Embeds { get; } = [];
    internal List<AttachmentValue> Attachments { get; } = [];
    internal List<ulong> MentionUserIds { get; } = [];
    internal List<ulong> MentionRoleIds { get; } = [];
    internal bool MentionEveryone { get; set; }
    internal MessageReferenceValue? Reference { get; set; }

    // Whether the message replies to one an interaction created (M3-04C): fixed at creation, since the replied-to message may be deleted later.
    internal bool RepliesToInteractionResponse { get; init; }

    // The author a reply (type 19) cites, and whether the reply asked to ping them: both fixed at creation, for the edits that rebuild the
    // mentions (FakeDiscordState.RebuildEditedMentions), since the replied-to message may be deleted by then. Null and false for any other message.
    internal ulong? RepliedAuthorId { get; init; }
    internal bool PingsRepliedAuthor { get; init; }

    // The incoming webhook that sent the message (M4-REST-02): AuthorId is then the webhook ID, which is no user of the state.
    internal MessageWebhookValue? Webhook { get; init; }

    // For a copy received from a followed channel (M4-REST-02C), both fixed when it is made: the channel the URLs of its attachments name
    // (that of the first original) and its mention_channels. Null and empty for any other message.
    internal ulong? AttachmentSourceChannelId { get; init; }
    internal ImmutableArray<ChannelMentionValue> ChannelMentions { get; init; } = [];

    internal string? Nonce { get; set; }

    // Whether the client sent the nonce as a JSON number: it is given back with the same type.
    internal bool NumericNonce { get; set; }

    // The poll of a message created with one: its definition never changes, its end sets Ended and may move Expiry (ADR 0021).
    internal PollValue? Poll
    {
        get;
        set
        {
            field = value;
            PollVotes ??= value is null ? null : [.. value.Answers.Select(_ => new SortedSet<ulong>())];
        }
    }

    // The voters of each answer, in the order of the answers; non-null exactly when the message has a poll.
    internal SortedSet<ulong>[]? PollVotes { get; private set; }

    // The message a forward copied, fixed at creation.
    internal ForwardedMessageValue? Forwarded { get; set; }

    // Copied from the stickers when the message is created; an edit can only remove them all.
    internal ImmutableArray<MessageStickerValue> Stickers { get; set; } = [];

    // The components of every message, normalized (MessageComponents): [] for a message without any (a seeded one without the option, the system
    // message of a pin included), never null.
    internal JsonElement Components { get; set; } = MessageComponents.Empty;

    // What the interaction that created the message remembers of it (M2-15): fixed at creation, null for any other message.
    internal MessageInteractionValue? Interaction { get; init; }

    // In the order of the first reaction with each emoji; an emoji nobody reacted with any more is removed.
    internal List<ReactionEntity> Reactions { get; } = [];

    /// <summary>
    /// Projects the message; <paramref name="referenced"/> is the message it replies to, already detached, and
    /// <paramref name="viewerId"/> the user the reactions' <c>me</c> flags are relative to.
    /// </summary>
    internal MessageSnapshot ToSnapshot(ulong? guildId, MessageSnapshot? referenced = null, ulong? viewerId = null) =>
        new(Id, ChannelId, guildId, AuthorId, Content, Snowflake.CreatedAt(Id), EditedTimestamp, Tts, Pinned, Type, Flags, Ordinal)
        {
            Reactions = [.. Reactions.Select(reaction => reaction.ToSnapshot(viewerId))],
            Embeds = [.. Embeds],
            Attachments = [.. Attachments],
            MentionUserIds = [.. MentionUserIds],
            MentionRoleIds = [.. MentionRoleIds],
            MentionEveryone = MentionEveryone,
            Reference = Reference,
            ReferencedMessage = referenced,
            RepliesToInteractionResponse = RepliesToInteractionResponse,
            Nonce = Nonce,
            NumericNonce = NumericNonce,
            Components = Components,
            Poll = Poll is null ? null : Poll with { Counts = [.. PollVotes!.Select(voters => voters.Count)] },
            Forwarded = Forwarded,
            Stickers = Stickers,
            Interaction = Interaction,
            Webhook = Webhook,
            AttachmentSourceChannelId = AttachmentSourceChannelId,
            ChannelMentions = ChannelMentions,
        };
}
