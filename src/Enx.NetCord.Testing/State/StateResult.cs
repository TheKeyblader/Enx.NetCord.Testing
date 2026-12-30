using System.Diagnostics.CodeAnalysis;

namespace Enx.NetCord.Testing.State;

/// <summary>Business reasons an operation can be refused. Route families add the values they need.</summary>
internal enum StateFailureKind
{
    UnknownUser,
    UnknownGuild,
    UnknownChannel,
    UnknownRole,
    UnknownMember,
    UnknownMessage,
    MemberAlreadyExists,

    /// <summary>The role cannot be deleted: it is the guild's <c>@everyone</c> role (M1-REST-08): 400 <c>50028</c>.</summary>
    InvalidRole,

    /// <summary>
    /// The bot lacks a permission, or targets a role or a member that is not below its highest role, or grants a permission it does not have
    /// (ADR 0019): 403 <c>50013</c> (the status is a hypothesis). Also, for every caller, what no one does to the guild owner and a timeout on
    /// a member with <c>ADMINISTRATOR</c>, which the docs document.
    /// </summary>
    MissingPermissions,

    /// <summary>
    /// An entry of <c>PATCH /guilds/{guild_id}/roles</c> moves a role that is not below the bot's highest one, or moves it there: <b>400</b>
    /// <c>50013</c> (observed, UR-024).
    /// </summary>
    RolePositionForbidden,

    /// <summary>The bot's managed role would be deleted, given or taken away (ADR 0019, § 4).</summary>
    ManagedRole,

    /// <summary>No webhook has this ID: 404 <c>10015</c>.</summary>
    UnknownWebhook,

    /// <summary>The token is not the webhook's one: 401 <c>50027</c>.</summary>
    InvalidWebhookToken,

    /// <summary>The channel already holds 15 webhooks: 400 <c>30007</c> (status is a hypothesis).</summary>
    MaxWebhooks,

    /// <summary>A webhook execution in a forum or media channel names no thread: 400 <c>220001</c> (status is a hypothesis).</summary>
    WebhookThreadRequired,

    /// <summary>A webhook execution names both <c>thread_id</c> and <c>thread_name</c>: 400 <c>220002</c> (status is a hypothesis).</summary>
    WebhookThreadConflict,

    /// <summary>A webhook execution names a <c>thread_name</c> outside a forum or media channel: 400 <c>220003</c> (status is a hypothesis).</summary>
    WebhookThreadNameOutsideForum,

    /// <summary>A member timeout ends more than 28 days from now (documented limit): 400 <c>50035</c> on <c>communication_disabled_until</c> (form observed, UR-019).</summary>
    InvalidMemberTimeout,

    /// <summary>
    /// The update needs the member to be in a voice channel (a server mute or deafen, a move or a disconnection): 400 <c>40032</c>
    /// (observed for <c>mute</c>, UR-019).
    /// </summary>
    UserNotConnectedToVoice,

    /// <summary>
    /// The resource exists but the bot cannot see it: it is not a member of the guild, or, for the guild's application commands, the
    /// application is not installed there (403 <c>50001</c>).
    /// </summary>
    MissingAccess,

    /// <summary>
    /// A text or announcement channel cannot become the requested type (ADR 0013, § 5): 400 <c>50035</c> on <c>type</c>, <c>BASE_TYPE_CHOICES</c>
    /// with the values in <see cref="StateFailure.Choices"/> (observed on Discord, UR-004 § 2; ADR 0005, amendment 05C, revision M1-ADR-05G).
    /// </summary>
    InvalidChannelType,

    /// <summary>
    /// The channel is of a type that never converts and the request asks for another type: 400 <c>50035</c> on <c>type</c>, <c>CHANNEL_TYPE_CHANGE_INVALID</c>
    /// (observed on Discord for a voice channel, UR-004, second run, 11.b; ADR 0005, amendment 05C, revision M1-ADR-05F).
    /// </summary>
    ChannelTypeNotChangeable,

    /// <summary>The requested parent does not exist, or belongs to another guild (ADR 0013, § 2): 400 <c>50035</c> on <c>parent_id</c>.</summary>
    InvalidChannelParent,

    /// <summary>The requested parent exists but is not a category (ADR 0013, § 2): 400 <c>50035</c> on <c>parent_id</c> (observed, UR-008).</summary>
    ChannelParentNotCategory,

    /// <summary>The channel is a category, which cannot have a parent (ADR 0013, § 2): 400 <c>50035</c> on <c>parent_id</c> (observed, UR-008).</summary>
    ChannelCannotHaveParent,

    /// <summary>The requested parent category already holds 50 channels (ADR 0013, § 2): 400 <c>50035</c> on <c>parent_id</c> (observed, UR-008).</summary>
    ChannelParentFull,

    /// <summary>The guild already has 500 channels (ADR 0013, § 1): 400 <c>30013</c> (status is a hypothesis).</summary>
    MaxGuildChannels,

    /// <summary>A guild channel name must be 1-100 code points: 400 <c>50035</c> on <c>name</c> (a DM accepts an empty one). Judged by the validator on REST (phase 1); the state keeps it for the seed.</summary>
    InvalidChannelName,

    /// <summary>The topic is longer than the channel type allows, carried by <see cref="StateFailure.Limit"/> (ADR 0013, § 1): 400 <c>50035</c> on <c>topic</c>. Over REST the structural validator refuses it first.</summary>
    InvalidChannelTopic,

    /// <summary>The bitrate exceeds what the voice or stage channel allows, carried by <see cref="StateFailure.Limit"/> (ADR 0013, § 1): 400 <c>50035</c> on <c>bitrate</c> (observed for a voice channel, UR-010).</summary>
    ChannelBitrateTooHigh,

    /// <summary>A non-empty topic given to a voice channel: 400 <c>50035</c> on <c>topic</c>, <c>CHANNEL_TOPIC_INVALID</c> (observed with one value, UR-010; hypothesis).</summary>
    ChannelTopicNotAllowed,

    /// <summary>The user limit exceeds what the voice or stage channel allows, carried by <see cref="StateFailure.Limit"/> (ADR 0013, § 1): 400 <c>50035</c> on <c>user_limit</c> (observed for a voice channel, UR-010).</summary>
    InvalidChannelUserLimit,

    /// <summary>More than one entry of a <c>PATCH /guilds/{guild_id}/channels</c> carries a parent, whatever its value (observed, UR-009): 400 <c>40009</c> (status documented, <c>guild.mdx:961</c>).</summary>
    TooManyParentChanges,

    /// <summary>
    /// A guild setting points to a channel that is not in the guild or is of the wrong type (an AFK channel is a voice channel, the
    /// system, rules, public updates and safety alerts channels are text or announcement channels), carried by
    /// <see cref="StateFailure.Field"/>: 400 <c>50035</c> on that field (observed for the AFK and system channels, UR-016; extrapolated to
    /// the others).
    /// </summary>
    InvalidGuildChannelReference,

    /// <summary>The bot edits the content, embeds or attachments of another user's message: 403 <c>50005</c>.</summary>
    CannotEditOtherAuthor,

    /// <summary>A message would have neither content, embed nor attachment: 400 <c>50006</c>.</summary>
    EmptyMessage,

    /// <summary>A bulk delete names a message older than two weeks: 400 <c>50034</c>.</summary>
    MessageTooOldForBulkDelete,

    /// <summary>The replied-to message does not exist and the reply must fail: 400 <c>50035</c> on <c>message_reference</c>.</summary>
    UnknownMessageReference,

    /// <summary>
    /// The replied-to message is a system message: 400 <c>50035</c> on <c>message_reference</c> (observed for the system message of a
    /// pin, type 6, UR-153; extrapolated to the other system types).
    /// </summary>
    CannotReplyToSystemMessage,

    /// <summary>The action is for guild channels only and the channel is a DM: 403 <c>50003</c>.</summary>
    CannotExecuteInDm,

    /// <summary>The action does not apply to this type of channel: 400 <c>50024</c>.</summary>
    CannotExecuteOnChannelType,

    /// <summary>
    /// The bot creates an announcement channel in a guild without <c>NEWS</c>: 400 <c>50035</c> <c>BASE_TYPE_CHOICES</c> on <c>type</c>
    /// (observed, UR-010). The values the message lists are a fact of the wire, so the failure carries none.
    /// </summary>
    AnnouncementChannelRequiresNews,

    /// <summary>A store channel (type 6) needs an SKU, which the fake does not model: 400 <c>50035</c> <c>CHANNEL_STORE_SKU_INVALID</c>.</summary>
    StoreChannelRequiresSku,

    /// <summary>An app channel (type 21) needs an application, which the fake does not model: 400 <c>50035</c> <c>APP_CHANNEL_REQUIRES_APPLICATION</c>.</summary>
    AppChannelRequiresApplication,

    /// <summary>
    /// No emoji matches: <c>10014</c>, 404 by default. The reaction operations yield it, after the message, for a name that is no emoji; adding
    /// a new reaction also yields it for a custom emoji that does not exist or that the bot cannot use. Every reaction route that names an
    /// emoji answers it with 400 (<c>DiscordError.UnknownReactionEmoji</c>, observed, UR-014).
    /// </summary>
    UnknownEmoji,

    /// <summary>The message already has 20 distinct reactions and the emoji is a new one: 403 <c>30010</c>.</summary>
    MaxReactions,

    /// <summary>The channel already has 250 pinned messages: 400 <c>30003</c> (observed, UR-017).</summary>
    MaxPins,

    /// <summary>
    /// The action does not apply to a system message (a pin of the message of type 6, a join…): <c>50021</c>, 403 on a deletion (observed on
    /// type 21, UR-023) and 400 elsewhere (observed for the pin of a message of type 6, UR-017; a hypothesis for the other actions).
    /// </summary>
    CannotExecuteOnSystemMessage,

    /// <summary>A message is sent to a channel that takes none, a category, a forum or a media channel: 400 <c>50008</c>.</summary>
    CannotSendInNonTextChannel,

    /// <summary>The message was already published by a crosspost: 400 <c>40033</c>.</summary>
    MessageAlreadyCrossposted,

    /// <summary>The guild already has 250 roles, <c>@everyone</c> included (M1-REST-08): 400 <c>30005</c> (status is a hypothesis).</summary>
    MaxGuildRoles,

    /// <summary>The user is not banned from the guild (M1-REST-09): 404 <c>10026</c>.</summary>
    UnknownBan,

    /// <summary>The user is banned from the guild and so cannot become a member (M1-REST-09): 403 <c>40007</c> (status is a hypothesis).</summary>
    UserBanned,

    /// <summary>A bulk ban could not ban any user (M1-REST-09): <c>500000</c> (status is a hypothesis).</summary>
    BanFailed,

    /// <summary>
    /// The bot opens a DM with a bot, itself included (ADR 0014, § 2, invariant 3): 400 <c>50007</c> (observed for another bot, by analogy
    /// for itself, UR-003).
    /// </summary>
    CannotMessageUser,

    /// <summary>
    /// The bot sends a message in its DM with a user who does not accept its direct messages (ADR 0004, amendment 04S): 403 <c>50007</c>
    /// (the place and the status of the refusal are hypotheses).
    /// </summary>
    CannotSendMessagesToUser,

    /// <summary>Ten group DMs already exist (ADR 0014, § 2, invariant 4): only reachable by the seed, so with no catalog error yet (<c>30011</c>).</summary>
    MaxGroupDms,

    /// <summary>The author of a message or the user of a reaction is not a participant of the private channel (ADR 0014, § 2, invariant 6): only reachable by the seed, so with no catalog error yet.</summary>
    NotChannelRecipient,

    /// <summary>The bot leaves a guild whose stored owner is the bot (M1-REST-10): 400 <c>50055</c> (code and status are hypotheses, see <c>docs/parity/errors.md</c>).</summary>
    CannotLeaveOwnedGuild,

    /// <summary>The scope has no application command with this ID (M2-07): 404 <c>10063</c>.</summary>
    UnknownApplicationCommand,

    /// <summary>The scope already holds the most commands of the type, or cannot hold any (M2-07): 400 <c>30032</c> (status is a hypothesis).</summary>
    MaxApplicationCommands,

    /// <summary>A patched name does not fit the pattern of the command's type (M2-07): 400 <c>50035</c> on <c>name</c> (form is a hypothesis).</summary>
    InvalidCommandName,

    /// <summary>Another command of the scope has this type and name (M2-07): 400 <c>50035</c> on <c>name</c> (form is a hypothesis).</summary>
    DuplicateCommandName,

    /// <summary>A patched description is not 1-100 characters for a command type that has one (M2-07): 400 <c>50035</c> on <c>description</c>.</summary>
    InvalidCommandDescription,

    /// <summary>A patch makes a command exceed 8000 characters (M2-07B): 400 <c>50035</c> <c>APPLICATION_COMMAND_TOO_LARGE</c> (form is a hypothesis).</summary>
    CommandTooLarge,

    /// <summary>A scope already took 200 command creates in the last 24 hours (M2-07B): 400 <c>30034</c> (status and window are hypotheses).</summary>
    MaxDailyApplicationCommandCreates,

    /// <summary>No live invite has this code, or it expired (M4-REST-03): 404 <c>10006</c>.</summary>
    UnknownInvite,

    /// <summary>A seeded invite would be born expired: its creation instant and lifetime end before the clock. Only the seed sets the instant.</summary>
    InviteAlreadyExpired,

    /// <summary>
    /// An edit sends components whose top level the stored message does not allow (M2-05D): 400 <c>50035</c> on <c>components</c> and
    /// <c>components.N.type</c>, carried by <see cref="StateFailure.Components"/> (codes and messages are the hypotheses of phase 1, UR-098).
    /// </summary>
    InvalidMessageComponents,

    /// <summary>
    /// An edit asks to keep an attachment the message does not have, at <see cref="StateFailure.Index"/> of its <c>attachments</c>: 400
    /// <c>50035</c> <c>ATTACHMENT_NOT_FOUND</c> (UR-011).
    /// </summary>
    UnknownAttachment,

    /// <summary>
    /// The bot, without the <c>MESSAGE_CONTENT</c> intent, forwards a message whose content it cannot read: <c>160014</c> (the status is a
    /// hypothesis).
    /// </summary>
    CannotForwardUnreadableMessage,

    /// <summary>The bot replies to a message without <c>READ_MESSAGE_HISTORY</c>: <c>160002</c> (the status is a hypothesis).</summary>
    CannotReplyWithoutReadingHistory,

    /// <summary>
    /// The bot sends a voice message without <c>SEND_VOICE_MESSAGES</c>: <c>50173</c> (the use of this code and its status are hypotheses).
    /// </summary>
    CannotSendVoiceMessages,

    /// <summary>The application already owns 2000 emojis: 400 <c>30008</c> (status is a hypothesis).</summary>
    MaxApplicationEmojis,

    /// <summary>Another emoji of the application has this name: 400 <c>50035</c> on <c>name</c> (observed, UR-079).</summary>
    DuplicateEmojiName,

    /// <summary>No application has this ID: 404 <c>10002</c> (observed on the emoji routes, UR-079).</summary>
    UnknownApplication,

    /// <summary>The bot creates a static emoji in a guild whose static slots are full: 400 <c>30008</c> (status is a hypothesis).</summary>
    MaxGuildEmojis,

    /// <summary>The bot creates an animated emoji in a guild whose animated slots are full: 400 <c>30018</c> (status is a hypothesis).</summary>
    MaxGuildAnimatedEmojis,

    /// <summary>No sticker with this ID, in this guild when the route names one: 404 <c>10060</c> (observed, UR-080).</summary>
    UnknownSticker,

    /// <summary>The bot creates a sticker in a guild whose slots are full: 400 <c>30039</c> (status is a hypothesis).</summary>
    MaxGuildStickers,

    /// <summary>The bot uploads a Lottie sticker in a guild that may not: 400 <c>50046</c> (hypothesis).</summary>
    StickerFormatNotAllowed,

    /// <summary>
    /// A message is sent with a sticker it cannot take (unknown, of another guild, unavailable, or any sticker in a private channel):
    /// 400 <c>50081</c> (the case and the status are hypotheses).
    /// </summary>
    InvalidStickerSent,

    /// <summary>
    /// An edit sends a non-empty <c>sticker_ids</c> that is not the list the message has: 400 <c>50080</c> (the status and the cases are
    /// hypotheses, UR-180).
    /// </summary>
    CannotEditStickers,

    /// <summary>The channel has no permission overwrite for the role or user (ADR 0019, § 5): 404 <c>10009</c> (hypothesis).</summary>
    UnknownOverwrite,

    /// <summary>The channel already has 1000 permission overwrites: 400 <c>30060</c> (the status is a hypothesis).</summary>
    MaxChannelOverwrites,

    /// <summary>A thread was already created from the message, even if it was deleted since (ADR 0020): 400 <c>160004</c>.</summary>
    ThreadAlreadyCreated,

    /// <summary>
    /// The requested thread type is not one the parent channel takes: 400 <c>50035</c> <c>BASE_TYPE_CHOICES</c> on <c>type</c>, with the values
    /// in <see cref="StateFailure.Choices"/> (hypothesis).
    /// </summary>
    InvalidThreadType,

    /// <summary>A thread cannot be started from a message of this type: 400 <c>50068</c> (the status and the types are hypotheses).</summary>
    InvalidMessageType,

    /// <summary>The thread already has 1000 members: 400 <c>30033</c> (the status is a hypothesis).</summary>
    MaxThreadMembers,

    /// <summary>The thread is archived and takes no new content nor edit: 400 <c>50083</c> (the status and the message are hypotheses).</summary>
    ThreadArchived,

    /// <summary>The thread is locked and the bot lacks <c>MANAGE_THREADS</c>: 403 <c>160005</c> (the status is a hypothesis).</summary>
    ThreadLocked,

    /// <summary>A tag is none of the forum or media channel's: 400 <c>10087</c> (the status is a hypothesis).</summary>
    UnknownTag,

    /// <summary>A post carries no tag in a channel that requires one: 400 <c>40067</c> (the status is a hypothesis).</summary>
    TagRequired,

    /// <summary>Two tags of a forum or media channel have the same name: 400 <c>40061</c> (the status is a hypothesis).</summary>
    DuplicateTagName,

    /// <summary>The forum or media channel already has a pinned post: 400 <c>30047</c> (the status is a hypothesis).</summary>
    MaxPinnedThreads,

    /// <summary>
    /// The custom emoji of a tag or of the default reaction is no emoji of the guild: 400 <c>10014</c> (the check, the code and the status are
    /// hypotheses).
    /// </summary>
    UnknownForumEmoji,

    /// <summary>The forum or media channel already has 20 tags: only reachable by the seed, a request is refused on its body.</summary>
    MaxForumTags,

    /// <summary>The channel requires a tag and every tag it has is moderated, for a caller without <c>MANAGE_THREADS</c> (40066).</summary>
    NoTagForNonModerators,

    /// <summary>The poll has ended: no vote and no second end (ADR 0021): 400 <c>520001</c> (the status is a hypothesis).</summary>
    PollExpired,

    /// <summary>A message with a poll is never modified (ADR 0021, § 3): 400 <c>520003</c> (the status and the scope are hypotheses).</summary>
    CannotEditPollMessage,

    /// <summary>
    /// The bot deletes the rules channel or the community updates channel of a <c>COMMUNITY</c> guild (ADR 0018): 400 <c>50074</c> (the
    /// status and the rank are hypotheses).
    /// </summary>
    ChannelRequiredForCommunity,

    /// <summary>The message has no poll: 400 <c>520006</c> on its end (the status is a hypothesis); its voters answer <c>10008</c>.</summary>
    NotAPollMessage,

    /// <summary>The poll has no such answer; <see cref="StateFailure.Limit"/> is its number of answers. Only the seed votes.</summary>
    UnknownPollAnswer,

    /// <summary>A bot votes: "Apps are not allowed to vote on polls" (<c>poll.mdx</c>). Only the seed votes.</summary>
    PollVoterIsBot,

    /// <summary>
    /// The user already voted for another answer of a single-choice poll, the one in <see cref="StateFailure.Index"/>. Only the seed votes.
    /// </summary>
    PollSingleAnswer,

    /// <summary>The guild has no scheduled event with this ID (ADR 0022): 404 <c>10070</c> (the status is a hypothesis).</summary>
    UnknownScheduledEvent,

    /// <summary>The guild already has 100 scheduled or active events: 400 <c>30038</c> (the status is a hypothesis).</summary>
    TooManyScheduledEvents,

    /// <summary>
    /// The scheduled event is completed or canceled: 400 <c>180000</c> (the status is a hypothesis). <see cref="StateFailure.Index"/> is
    /// its status.
    /// </summary>
    ScheduledEventFinished,

    /// <summary>
    /// A scheduled event lacks what its type requires, the field in <see cref="StateFailure.Field"/>: 400 <c>50035</c>
    /// <c>BASE_TYPE_REQUIRED</c>.
    /// </summary>
    ScheduledEventFieldRequired,

    /// <summary>An external scheduled event has a channel: 400 <c>50035</c> on <c>channel_id</c> (code and message are hypotheses).</summary>
    ScheduledEventChannelNotAllowed,

    /// <summary>The bot schedules an event in the past: 400 <c>50035</c> on <c>scheduled_start_time</c>.</summary>
    ScheduledEventStartInPast,

    /// <summary>A scheduled event ends before it starts: 400 <c>50035</c> on <c>scheduled_end_time</c>.</summary>
    ScheduledEventEndBeforeStart,

    /// <summary>
    /// A status change that is none of the three allowed ones: 400 <c>50035</c> on <c>status</c> (code and message are hypotheses).
    /// <see cref="StateFailure.Index"/> is the status of the event.
    /// </summary>
    InvalidScheduledEventTransition,

    /// <summary>
    /// An active scheduled event no longer changes the field in <see cref="StateFailure.Field"/>: 400 <c>50035</c> (hypothesis).
    /// </summary>
    ScheduledEventFieldFrozen,

    /// <summary>A bot subscribes to a scheduled event. Only the seed subscribes users.</summary>
    ScheduledEventSubscriberIsBot,

    /// <summary>The channel has no open stage (ADR 0022): 404 <c>10067</c> (the status is a hypothesis).</summary>
    UnknownStageInstance,

    /// <summary>The channel already has an open stage: 400 <c>150006</c> (the status is a hypothesis).</summary>
    StageAlreadyOpen,

    /// <summary>
    /// A stage event starts while the stage of its channel is already open: 400 <c>180002</c> (the status and the case are hypotheses).
    /// </summary>
    StageCreationFailed,

    /// <summary>
    /// The scheduled event a new stage names is not the scheduled stage event of its channel: 400 <c>50035</c> on
    /// <c>guild_scheduled_event_id</c> (code and message are hypotheses).
    /// </summary>
    InvalidStageScheduledEvent,

    /// <summary>The guild has no auto moderation rule with this ID (ADR 0022): 404 with code 0 (no code is documented).</summary>
    UnknownAutoModerationRule,

    /// <summary>
    /// The guild already has as many rules of the trigger type as it may: 400 <c>50035</c> on <c>trigger_type</c> (code and message are
    /// hypotheses). <see cref="StateFailure.Limit"/> is the maximum and <see cref="StateFailure.Index"/> the trigger type.
    /// </summary>
    TooManyAutoModerationRules,

    /// <summary>
    /// The alert channel of an action is no channel of the guild that holds messages: 400 <c>50035</c> on the <c>channel_id</c> of the action
    /// <see cref="StateFailure.Index"/> (code and message are hypotheses).
    /// </summary>
    InvalidAutoModerationAlertChannel,

    /// <summary>The event type does not go with the trigger type of the rule: 400 <c>50035</c> on <c>event_type</c> (hypothesis).</summary>
    InvalidAutoModerationEventType,

    /// <summary>
    /// The action <see cref="StateFailure.Index"/> times members out in a rule whose trigger type does not allow it: 400 <c>50035</c>
    /// (hypothesis).
    /// </summary>
    InvalidAutoModerationTimeout,

    /// <summary>
    /// The <c>allow_list</c> of a modification is longer than the trigger type of the rule allows, <see cref="StateFailure.Limit"/>: 400
    /// <c>50035</c>.
    /// </summary>
    TooManyAutoModerationAllowListEntries,

    /// <summary>The triggered rule is disabled. Only the seed triggers rules.</summary>
    AutoModerationRuleDisabled,

    /// <summary>The triggered rule watches member profiles, not messages. Only the seed triggers rules.</summary>
    AutoModerationRuleNotForMessages,

    /// <summary>A bot triggers a rule. Only the seed triggers rules.</summary>
    AutoModerationAuthorIsBot,

    /// <summary>The rule exempts a role of the author, <see cref="StateFailure.ResourceId"/>. Only the seed triggers rules.</summary>
    AutoModerationExemptRole,

    /// <summary>The rule exempts the channel <see cref="StateFailure.ResourceId"/>. Only the seed triggers rules.</summary>
    AutoModerationExemptChannel,
}

/// <summary>A refused operation: the reason and the ID of the resource it concerns. No HTTP here.</summary>
/// <param name="Kind">The reason.</param>
/// <param name="ResourceId">The ID of the resource the refusal concerns.</param>
/// <param name="Limit">The bound the request exceeded when the message needs it (a user limit), otherwise 0.</param>
/// <param name="Field">The wire field the refusal concerns when the kind covers several (a guild setting that names a channel), otherwise <see langword="null"/>.</param>
/// <param name="Index">
/// The index of the entry of an array of the body the refusal concerns (<c>PATCH /guilds/{guild_id}/channels</c>, the <c>attachments</c> of an
/// edit), or the answer ID of <see cref="StateFailureKind.PollSingleAnswer"/>, or the status of the event of
/// <see cref="StateFailureKind.ScheduledEventFinished"/> and <see cref="StateFailureKind.InvalidScheduledEventTransition"/>, otherwise
/// <see langword="null"/>.
/// </param>
/// <param name="Choices">
/// The values the field may take, ascending, when the message lists them (ADR 0005, amendment 05C, § 5: <c>BASE_TYPE_CHOICES</c> of a channel
/// <c>type</c>); <c>default</c> (empty) otherwise. Only <see cref="StateFailureKind.InvalidChannelType"/> and
/// <see cref="StateFailureKind.InvalidThreadType"/> carry it.
/// </param>
/// <param name="Components">The refused top level of a component array, for <see cref="StateFailureKind.InvalidMessageComponents"/> only; <see langword="null"/> otherwise.</param>
/// <param name="Name">The name another resource already has, for <see cref="StateFailureKind.DuplicateEmojiName"/> only; <see langword="null"/> otherwise.</param>
internal readonly record struct StateFailure(
    StateFailureKind Kind,
    ulong ResourceId,
    int Limit = 0,
    string? Field = null,
    int? Index = null,
    EquatableArray<int> Choices = default,
    ComponentsRefusal? Components = null,
    string? Name = null
)
{
    public override string ToString() =>
        (Limit, Field, Index) switch
        {
            (0, null, null) => $"{Kind} ({ResourceId})",
            (0, _, null) => $"{Kind} ({ResourceId}, field {Field})",
            (0, null, _) => $"{Kind} ({ResourceId}, entry {Index})",
            _ => $"{Kind} ({ResourceId}, limit {Limit})",
        };
}

/// <summary>
/// Typed outcome of a state operation: a detached value or a business failure. A <c>default</c> instance is
/// neither: it is neither <see cref="IsSuccess"/> nor does it have a <see cref="Failure"/>, and reading its
/// value or failure throws, so it can never be mistaken for a real <c>UnknownUser(0)</c>.
/// </summary>
internal readonly struct StateResult<T>
{
    private enum Outcome : byte
    {
        Uninitialized = 0,
        Success,
        Failed,
    }

    private readonly T? _value;
    private readonly StateFailure _failure;
    private readonly Outcome _outcome;

    private StateResult(T value)
    {
        _value = value;
        _failure = default;
        _outcome = Outcome.Success;
    }

    private StateResult(StateFailure failure)
    {
        _value = default;
        _failure = failure;
        _outcome = Outcome.Failed;
    }

    internal bool IsSuccess => _outcome == Outcome.Success;

    /// <summary>Gets the value of a successful result.</summary>
    internal T Value =>
        _outcome switch
        {
            Outcome.Success => _value!,
            Outcome.Failed => throw new InvalidOperationException($"The operation failed: {_failure}."),
            _ => throw new InvalidOperationException("The result was not initialized."),
        };

    /// <summary>Gets the failure of an unsuccessful result.</summary>
    internal StateFailure Failure =>
        _outcome switch
        {
            Outcome.Failed => _failure,
            Outcome.Success => throw new InvalidOperationException("The operation succeeded."),
            _ => throw new InvalidOperationException("The result was not initialized."),
        };

    internal bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = _outcome == Outcome.Success ? _value : default;
        return IsSuccess;
    }

    /// <summary>Returns the value or throws <see cref="InvalidOperationException"/> (seed-style callers).</summary>
    internal T ValueOrThrow() => Value;

    public static implicit operator StateResult<T>(T value) => new(value);

    public static implicit operator StateResult<T>(StateFailure failure) => new(failure);
}
