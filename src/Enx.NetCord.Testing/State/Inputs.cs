using System.Collections.Immutable;
using System.Text.Json;

namespace Enx.NetCord.Testing.State;

// Inputs of state operations. `Id` is optional everywhere: null allocates through the generator; a
// value must be nonzero and never previously assigned in this fake, and is neither compared with the
// last allocated ID nor with the clock (its encoded millisecond is the entity's creation date).

internal sealed record CreateBotIdentityInput(
    string Username,
    string? ApplicationName = null,
    string? ApplicationDescription = null,
    ulong? Id = null
);

internal sealed record CreateUserInput(
    string Username,
    ulong? Id = null,
    string? GlobalName = null,
    string? AvatarHash = null,
    bool IsBot = false
);

internal sealed record CreateGuildInput(
    string Name,
    ulong? Id = null,
    ulong? OwnerId = null,
    string? IconHash = null,
    string? Description = null,
    ulong? EveryonePermissions = null,
    bool WithBot = false,
    EquatableArray<string> Features = default,
    // What the bot's managed role grants; zero creates no role (ADR 0019, § 3). Ignored without the bot.
    ulong BotPermissions = 0
);

// Creates any guild channel (ADR 0013). Position null means "after the others of the sorting group". Settings that do not
// apply to the kind (a topic on a voice channel) are not stored; the seed refuses them before calling.
internal sealed record CreateGuildChannelInput(
    ulong GuildId,
    ChannelKind Kind,
    string Name,
    ulong? Id = null,
    ulong? ParentId = null,
    int? Position = null,
    string? Topic = null,
    bool Nsfw = false,
    int RateLimitPerUser = 0,
    VoiceSettings? Voice = null,
    ForumSettings? Forum = null,
    int? DefaultAutoArchiveDuration = null,
    int? DefaultThreadRateLimitPerUser = null,
    EquatableArray<PermissionOverwriteInput>? Overwrites = null,
    // Forum and media channels only (ADR 0020, § 7); ignored by the other kinds. The IDs of the tags are ignored: a new channel has none.
    EquatableArray<ForumTagInput>? AvailableTags = null,
    ForumEmoji? DefaultReactionEmoji = null
);

// One tag of a forum or media channel as a caller writes it: with the ID of a tag the channel has, that tag is kept, without one it is new.
internal sealed record ForumTagInput(
    string Name,
    bool Moderated = false,
    ulong? Id = null,
    ulong? EmojiId = null,
    string? EmojiName = null
);

// One permission overwrite as a caller writes it (ADR 0019, § 5): without a kind, a role of the guild is a role and anything else a user.
internal sealed record PermissionOverwriteInput(ulong TargetId, PermissionOverwriteKind? Kind, ulong Allow = 0, ulong Deny = 0);

internal sealed record CreateDmChannelInput(ulong RecipientId, ulong? Id = null);

// A DM between two users, which the bot is not part of (ADR 0014, amendment 14B). Used by the seed only.
internal sealed record CreateUserDmChannelInput(ulong UserId, ulong OtherUserId, ulong? Id = null);

// A group DM (ADR 0014). RecipientIds are the participants other than the bot: distinct users, none of them the bot, one to nine
// with the bot (which owns the group) and one to ten without it (the first one owns it; amendment 14B). A list that does not
// describe a group is an ArgumentException, thrown before any write.
internal sealed record CreateGroupDmChannelInput(
    ImmutableArray<ulong> RecipientIds,
    string? Name = null,
    ulong? Id = null,
    bool WithBot = true
);

// A partial channel update: null means "unchanged", except for the three-state fields, where the wire distinguishes an
// absent key from a null one: Topic, ParentId (null leaves the category), RtcRegion (null is automatic) and
// DefaultSortOrder (null clears it) are applied only when their Change* flag is set. Type and ParentId are requests the state
// checks under its lock (ADR 0013, § 2 and § 5): the type converts only between text and announcement, the parent must pass the
// four invariants. Fields the channel's type has no use for are ignored. Name through DefaultForumLayout are validated against
// the channel's type after the conversion. Only a group DM reads the icon (ADR 0014, § 4): ChangeIcon says it was sent (a null IconHash
// removes it). The validator of the route has already refused a value that is no image, in phase 1 of the group DM schema (ADR 0005,
// amendment 05C, § 3), so the state never judges the icon.
internal sealed record UpdateChannelInput(
    ulong ChannelId,
    string? Name = null,
    bool ChangeTopic = false,
    string? Topic = null,
    bool? Nsfw = null,
    int? RateLimitPerUser = null,
    int? Position = null,
    int? Type = null,
    ulong? ParentId = null,
    bool ChangeParent = false,
    int? Bitrate = null,
    int? UserLimit = null,
    bool ChangeRtcRegion = false,
    string? RtcRegion = null,
    int? VideoQualityMode = null,
    int? DefaultAutoArchiveDuration = null,
    int? DefaultThreadRateLimitPerUser = null,
    bool ChangeDefaultSortOrder = false,
    int? DefaultSortOrder = null,
    int? DefaultForumLayout = null,
    bool ChangeIcon = false,
    string? IconHash = null,
    EquatableArray<PermissionOverwriteInput>? Overwrites = null,
    // Forum and media channels only: the list replaces the tags, the emoji has three states like the sort order, and only the flags a
    // forum or media channel takes are read.
    EquatableArray<ForumTagInput>? AvailableTags = null,
    bool ChangeDefaultReactionEmoji = false,
    ForumEmoji? DefaultReactionEmoji = null,
    int? Flags = null
);

internal sealed record CreateRoleInput(
    ulong GuildId,
    string Name,
    ulong? Id = null,
    ulong Permissions = 0,
    int Color = 0,
    bool Hoist = false,
    bool Mentionable = false,
    int? Position = null,
    bool InheritEveryonePermissions = false,
    RoleColorsValue? Colors = null,
    string? IconHash = null,
    string? UnicodeEmoji = null,
    // Seed only: stacks the role above the bot's own managed role (ADR 0019, § 3).
    bool AboveBot = false
);

// JoinedAt is an explicit instant, allowed by ADR 0003 ("instant explicite" for seeded fixtures): a member that
// joined a year ago is a legitimate fixture. Unlike an ID it is not validated against the clock or the last
// allocation, and it never feeds the allocator; null means "the clock's instant of this mutation".
// TimedOutFor is a duration, not an instant: the state adds it to the instant of the mutation (amendment 04K of ADR 0004).
// InviteCode is the live invite of the guild the user joins through (amendment 04H of ADR 0004); no route passes it.
internal sealed record AddMemberInput(
    ulong GuildId,
    ulong UserId,
    string? Nick = null,
    IReadOnlyList<ulong>? RoleIds = null,
    DateTimeOffset? JoinedAt = null,
    TimeSpan? TimedOutFor = null,
    string? InviteCode = null
);

internal sealed record CreateMessageInput(
    ulong ChannelId,
    ulong AuthorId,
    string Content,
    ulong? Id = null,
    bool Tts = false,
    bool Pinned = false,
    int Type = 0,
    int Flags = 0,
    IReadOnlyList<EmbedValue>? Embeds = null,
    IReadOnlyList<NewAttachment>? Attachments = null,
    AllowedMentionsValue? AllowedMentions = null,
    MessageReferenceInput? Reference = null,
    string? Nonce = null,
    bool EnforceNonce = false,
    JsonElement? Components = null,
    PollInput? Poll = null,
    bool NumericNonce = false,
    IReadOnlyList<ulong>? StickerIds = null
);

// An existing attachment an edit asks to keep, with its position in the attachments array of the request: the path of its refusal.
internal readonly record struct RetainedAttachment(ulong Id, int Index);

// A partial message edit: null means "unchanged", except for the content, where ChangeContent distinguishes an absent
// content from a null one (which clears it). Embeds is the complete new list when set (empty clears). RetainedAttachments
// lists the existing attachments to keep (null keeps all); NewAttachments are appended, as Discord appends uploaded files.
// Flags is the requested bitfield: only the bits a user may change are applied. AllowedMentions drives the rebuild of the
// mentions when the content changes; null means the default of the edited message (AllowedMentionsValue). Components is the
// complete new component array, normalized (MessageComponents), when set (an empty array clears them); null leaves them
// unchanged. StickerIds is the sticker_ids sent (null here: not sent): an empty list (or null on the wire) removes the
// stickers of the message; an edit adds or replaces none, so a non-empty list must be the one the message has (UR-180).
internal sealed record EditMessageInput(
    ulong ChannelId,
    ulong MessageId,
    bool ChangeContent = false,
    string? Content = null,
    IReadOnlyList<EmbedValue>? Embeds = null,
    int? Flags = null,
    AllowedMentionsValue? AllowedMentions = null,
    IReadOnlyList<RetainedAttachment>? RetainedAttachments = null,
    IReadOnlyList<NewAttachment>? NewAttachments = null,
    JsonElement? Components = null,
    IReadOnlyList<ulong>? StickerIds = null
);
