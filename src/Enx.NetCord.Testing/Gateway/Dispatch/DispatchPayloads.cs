using System.Text.Json.Serialization;
using Enx.NetCord.Testing.Serialization;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

// The `d` of the dispatches whose payload is not a REST resource (gateway-events.mdx, one class per « Event Fields » table). A snowflake is a
// string; an optional field (`guild_id?`, `member?`) is omitted when absent, a nullable one (`last_pin_timestamp`) is written as null.

/// <summary>The <c>d</c> of <c>MESSAGE_DELETE</c> (« Message Delete Event Fields »).</summary>
internal sealed class MessageDeletePayload
{
    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM and for an ephemeral message.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }
}

/// <summary>The <c>d</c> of <c>MESSAGE_DELETE_BULK</c> (« Message Delete Bulk Event Fields »).</summary>
internal sealed class MessageDeleteBulkPayload
{
    /// <summary>Gets the message IDs.</summary>
    [JsonPropertyName("ids")]
    public required List<string> Ids { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the guild ID, omitted outside a guild.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }
}

/// <summary>
/// The partial emoji of a reaction event: <c>id</c> (<see langword="null"/> for a unicode emoji), <c>name</c>, and <c>animated</c> for an
/// animated emoji.
/// </summary>
internal sealed class PartialEmojiPayload
{
    /// <summary>Gets the custom emoji ID, or <see langword="null"/> for a unicode emoji (written as <c>null</c>).</summary>
    [JsonPropertyName("id")]
    public required string? Id { get; init; }

    /// <summary>
    /// Gets the unicode emoji, or the custom emoji's name; <see langword="null"/> (written as <c>null</c>) for a custom emoji that was deleted,
    /// in <c>MESSAGE_REACTION_ADD</c> and <c>_REMOVE</c> only (<c>emoji.mdx</c>, « Custom Emoji Examples »).
    /// </summary>
    [JsonPropertyName("name")]
    public required string? Name { get; init; }

    /// <summary>
    /// Gets whether the custom emoji is animated: « returned for animated emoji » (<c>emoji.mdx</c>, « Custom Emoji Examples »), so omitted
    /// otherwise (the omission is a hypothesis, UR-077).
    /// </summary>
    [JsonPropertyName("animated")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Animated { get; init; }
}

/// <summary>The <c>d</c> of <c>MESSAGE_REACTION_ADD</c> (« Message Reaction Add Event Fields »).</summary>
internal sealed class MessageReactionAddPayload
{
    /// <summary>Gets the ID of the user who reacted.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the member who reacted (with its user), omitted in a DM or for a user who is not a member.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuildMemberResponse? Member { get; init; }

    /// <summary>Gets the emoji.</summary>
    [JsonPropertyName("emoji")]
    public required PartialEmojiPayload Emoji { get; init; }

    /// <summary>Gets the ID of the author of the message, omitted when an incoming webhook sent it (hypothesis, UR-187).</summary>
    [JsonPropertyName("message_author_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MessageAuthorId { get; init; }

    /// <summary>Gets whether it is a super reaction.</summary>
    [JsonPropertyName("burst")]
    public required bool Burst { get; init; }

    /// <summary>Gets the colors of a super reaction (the fake models none, so it is empty), omitted for a normal reaction (observed, UR-089).</summary>
    [JsonPropertyName("burst_colors")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public required List<string>? BurstColors { get; init; }

    /// <summary>Gets the reaction type: 0 normal, 1 burst.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }
}

/// <summary>The <c>d</c> of <c>MESSAGE_REACTION_REMOVE</c> (« Message Reaction Remove Event Fields »).</summary>
internal sealed class MessageReactionRemovePayload
{
    /// <summary>Gets the ID of the user whose reaction was removed.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the emoji.</summary>
    [JsonPropertyName("emoji")]
    public required PartialEmojiPayload Emoji { get; init; }

    /// <summary>Gets whether it was a super reaction.</summary>
    [JsonPropertyName("burst")]
    public required bool Burst { get; init; }

    /// <summary>Gets the reaction type: 0 normal, 1 burst.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }
}

/// <summary>The <c>d</c> of <c>MESSAGE_REACTION_REMOVE_ALL</c> (« Message Reaction Remove All Event Fields »).</summary>
internal sealed class MessageReactionRemoveAllPayload
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }
}

/// <summary>The <c>d</c> of <c>MESSAGE_REACTION_REMOVE_EMOJI</c> (« Message Reaction Remove Emoji Event Fields »).</summary>
internal sealed class MessageReactionRemoveEmojiPayload
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    /// <summary>Gets the emoji whose reactions were removed.</summary>
    [JsonPropertyName("emoji")]
    public required PartialEmojiPayload Emoji { get; init; }
}

/// <summary>
/// The <c>d</c> of <c>MESSAGE_POLL_VOTE_ADD</c> and <c>MESSAGE_POLL_VOTE_REMOVE</c> (« Message Poll Vote Add Fields », « Message Poll Vote
/// Remove Fields »): one user, one answer.
/// </summary>
internal sealed class PollVotePayload
{
    /// <summary>Gets the ID of the voter.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the channel ID, the one of the thread for a poll in a thread.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the ID of the message with the poll.</summary>
    [JsonPropertyName("message_id")]
    public required string MessageId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the ID of the answer: a number, not a snowflake.</summary>
    [JsonPropertyName("answer_id")]
    public required int AnswerId { get; init; }
}

/// <summary>The <c>d</c> of <c>CHANNEL_PINS_UPDATE</c> (« Channel Pins Update Event Fields »).</summary>
internal sealed class ChannelPinsUpdatePayload
{
    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>
    /// Gets when the most recent remaining pin was made, or <see langword="null"/> when none remains; always written, <c>null</c> included
    /// (observed on 2026-12-06).
    /// </summary>
    [JsonPropertyName("last_pin_timestamp")]
    public required string? LastPinTimestamp { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_DELETE</c> for a guild the bot left (an unavailable guild object, « Guild Delete »): the ID only.</summary>
internal sealed class GuildDeletePayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

/// <summary>
/// The <c>d</c> of the events that name a guild and a user: <c>GUILD_MEMBER_REMOVE</c> (« Guild Member Remove Event Fields »),
/// <c>GUILD_BAN_ADD</c> and <c>GUILD_BAN_REMOVE</c> (« Guild Ban Add / Remove Event Fields »), three identical tables.
/// </summary>
internal sealed class GuildUserEventPayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the user (the user object of the REST routes).</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_ROLE_CREATE</c> and <c>GUILD_ROLE_UPDATE</c> (« Guild Role Create / Update Event Fields »).</summary>
internal sealed class GuildRoleEventPayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the role (the role object of the REST routes).</summary>
    [JsonPropertyName("role")]
    public required GuildRoleResponse Role { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_ROLE_DELETE</c> (« Guild Role Delete Event Fields »).</summary>
internal sealed class GuildRoleDeletePayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the ID of the deleted role.</summary>
    [JsonPropertyName("role_id")]
    public required string RoleId { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_EMOJIS_UPDATE</c> (« Guild Emojis Update Event Fields »).</summary>
internal sealed class GuildEmojisUpdatePayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets every emoji of the guild (the emoji object of the guild object, without its user).</summary>
    [JsonPropertyName("emojis")]
    public required List<EmojiResponse> Emojis { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_STICKERS_UPDATE</c> (« Guild Stickers Update Event Fields »).</summary>
internal sealed class GuildStickersUpdatePayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets every sticker of the guild (the sticker object of the guild object, without its user).</summary>
    [JsonPropertyName("stickers")]
    public required List<GuildStickerResponse> Stickers { get; init; }
}

/// <summary>
/// The <c>d</c> of <c>INVITE_CREATE</c> (« Invite Create Event Fields »). <c>target_application</c> is not modeled. The
/// table has no <c>type</c>, which NetCord reads and takes for 0 (a guild invite) when absent.
/// </summary>
internal sealed class InviteCreatePayload
{
    /// <summary>Gets the ID of the channel the invite is for.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the invite code.</summary>
    [JsonPropertyName("code")]
    public required string Code { get; init; }

    /// <summary>Gets when the invite was created.</summary>
    [JsonPropertyName("created_at")]
    public required string CreatedAt { get; init; }

    /// <summary>Gets the guild ID; always written, the fake only has guild invites.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the user who created the invite, omitted without one.</summary>
    [JsonPropertyName("inviter")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? Inviter { get; init; }

    /// <summary>Gets the lifetime in seconds, 0 for never.</summary>
    [JsonPropertyName("max_age")]
    public required int MaxAge { get; init; }

    /// <summary>Gets the most uses, 0 for unlimited.</summary>
    [JsonPropertyName("max_uses")]
    public required int MaxUses { get; init; }

    /// <summary>Gets the type of target (1 stream, 2 embedded application), omitted without one.</summary>
    [JsonPropertyName("target_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetType { get; init; }

    /// <summary>Gets the user whose stream the invite shows, omitted without one.</summary>
    [JsonPropertyName("target_user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? TargetUser { get; init; }

    /// <summary>Gets whether the invite grants temporary membership.</summary>
    [JsonPropertyName("temporary")]
    public required bool Temporary { get; init; }

    /// <summary>Gets how many times the invite was used: always 0 in this event (docs).</summary>
    [JsonPropertyName("uses")]
    public required int Uses { get; init; }

    /// <summary>Gets when the invite expires, written <c>null</c> for never.</summary>
    [JsonPropertyName("expires_at")]
    public required string? ExpiresAt { get; init; }

    /// <summary>Gets the IDs of the roles given to who joins through the invite, omitted without one (hypothesis, UR-230).</summary>
    [JsonPropertyName("role_ids")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RoleIds { get; init; }
}

/// <summary>The <c>d</c> of <c>INVITE_DELETE</c> (« Invite Delete Event Fields »).</summary>
internal sealed class InviteDeletePayload
{
    /// <summary>Gets the ID of the channel of the invite.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the guild ID; always written, the fake only has guild invites.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the invite code.</summary>
    [JsonPropertyName("code")]
    public required string Code { get; init; }
}

/// <summary>The <c>d</c> of <c>WEBHOOKS_UPDATE</c> (« Webhooks Update Event Fields »).</summary>
internal sealed class WebhooksUpdatePayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the ID of the channel whose webhooks changed.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }
}

/// <summary>
/// The <c>d</c> of <c>VOICE_STATE_UPDATE</c> and an element of <c>GUILD_CREATE.voice_states</c> (<c>voice.mdx</c>, « Voice State Structure »).
/// <c>self_stream</c> is omitted: a bot does not stream.
/// </summary>
internal sealed class VoiceStatePayload
{
    /// <summary>Gets the guild ID, omitted in <c>GUILD_CREATE</c>.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the channel ID, written <c>null</c> once the user left.</summary>
    [JsonPropertyName("channel_id")]
    public required string? ChannelId { get; init; }

    /// <summary>Gets the user ID.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the member (with its user), omitted in <c>GUILD_CREATE</c>.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuildMemberResponse? Member { get; init; }

    /// <summary>Gets the ID of the session that joined.</summary>
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    /// <summary>Gets whether the user is deafened by the guild.</summary>
    [JsonPropertyName("deaf")]
    public required bool Deaf { get; init; }

    /// <summary>Gets whether the user is muted by the guild.</summary>
    [JsonPropertyName("mute")]
    public required bool Mute { get; init; }

    /// <summary>Gets whether the user deafened themselves.</summary>
    [JsonPropertyName("self_deaf")]
    public required bool SelfDeaf { get; init; }

    /// <summary>Gets whether the user muted themselves.</summary>
    [JsonPropertyName("self_mute")]
    public required bool SelfMute { get; init; }

    /// <summary>Gets whether the camera is on; the fake models none.</summary>
    [JsonPropertyName("self_video")]
    public bool SelfVideo { get; init; }

    /// <summary>Gets whether the user may not speak (the audience of a stage).</summary>
    [JsonPropertyName("suppress")]
    public required bool Suppress { get; init; }

    /// <summary>Gets when the user asked to speak; always <c>null</c>, requests to speak are not modeled.</summary>
    [JsonPropertyName("request_to_speak_timestamp")]
    public string? RequestToSpeakTimestamp { get; init; }
}

/// <summary>The <c>d</c> of <c>GUILD_MEMBERS_CHUNK</c> (« Guild Members Chunk Event Fields »).</summary>
internal sealed class GuildMembersChunkPayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the members of this chunk, at most 1 000 (the member object of the REST routes, with its user).</summary>
    [JsonPropertyName("members")]
    public required List<GuildMemberResponse> Members { get; init; }

    /// <summary>Gets the index of this chunk, from 0.</summary>
    [JsonPropertyName("chunk_index")]
    public required int ChunkIndex { get; init; }

    /// <summary>Gets the number of chunks of the answer.</summary>
    [JsonPropertyName("chunk_count")]
    public required int ChunkCount { get; init; }

    /// <summary>Gets the requested user IDs that are not members, omitted when there is none.</summary>
    [JsonPropertyName("not_found")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? NotFound { get; init; }

    /// <summary>Gets the presences of the members of this chunk who are not offline, omitted when the session does not get them.</summary>
    [JsonPropertyName("presences")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PresencePayload>? Presences { get; init; }

    /// <summary>Gets the nonce of the request, omitted without a valid one.</summary>
    [JsonPropertyName("nonce")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Nonce { get; init; }
}

/// <summary>
/// The <c>d</c> of <c>PRESENCE_UPDATE</c> (« Presence Update Event Fields »), and an element of the <c>presences</c> of <c>GUILD_CREATE</c> and
/// <c>GUILD_MEMBERS_CHUNK</c>.
/// </summary>
internal sealed class PresencePayload
{
    /// <summary>Gets the user, reduced to its ID.</summary>
    [JsonPropertyName("user")]
    public required PresenceUserPayload User { get; init; }

    /// <summary>Gets the guild ID, omitted in <c>GUILD_CREATE</c> and <c>GUILD_MEMBERS_CHUNK</c>.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the status: <c>online</c>, <c>idle</c>, <c>dnd</c> or <c>offline</c>.</summary>
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    /// <summary>Gets the activities, in display order; empty without any.</summary>
    [JsonPropertyName("activities")]
    public required List<ActivityPayload> Activities { get; init; }

    /// <summary>Gets the status on each active client; always written, empty for an offline user.</summary>
    [JsonPropertyName("client_status")]
    public required ClientStatusPayload ClientStatus { get; init; }
}

/// <summary>The partial user of a presence: « the only field which must be sent is the <c>id</c> field ».</summary>
internal sealed class PresenceUserPayload
{
    /// <summary>Gets the user ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}

/// <summary>An activity of a presence (« Activity Structure »); the Rich Presence fields are not modeled.</summary>
internal sealed class ActivityPayload
{
    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the activity type, 0 to 5.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets when the activity was added, in Unix milliseconds.</summary>
    [JsonPropertyName("created_at")]
    public required long CreatedAt { get; init; }

    /// <summary>Gets the party status, or the text of a custom status; omitted without one.</summary>
    [JsonPropertyName("state")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? State { get; init; }

    /// <summary>Gets what the user is doing; omitted without it.</summary>
    [JsonPropertyName("details")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Details { get; init; }

    /// <summary>Gets the stream URL; omitted without one.</summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }
}

/// <summary>
/// The clients of a presence (« Client Status Object »), each omitted when the user is not active on it. <c>vr</c> is documented but not modeled:
/// the pinned NetCord has no such platform.
/// </summary>
internal sealed class ClientStatusPayload
{
    /// <summary>Gets the status on a desktop client.</summary>
    [JsonPropertyName("desktop")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Desktop { get; init; }

    /// <summary>Gets the status on a mobile client.</summary>
    [JsonPropertyName("mobile")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mobile { get; init; }

    /// <summary>Gets the status on a web client.</summary>
    [JsonPropertyName("web")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Web { get; init; }
}

/// <summary>
/// The <c>d</c> of <c>GUILD_SCHEDULED_EVENT_USER_ADD</c> and <c>GUILD_SCHEDULED_EVENT_USER_REMOVE</c> (« Guild Scheduled Event User Add Event
/// Fields »).
/// </summary>
internal sealed class ScheduledEventUserPayload
{
    /// <summary>Gets the scheduled event ID.</summary>
    [JsonPropertyName("guild_scheduled_event_id")]
    public required string GuildScheduledEventId { get; init; }

    /// <summary>Gets the user ID.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }
}

/// <summary>The <c>d</c> of <c>AUTO_MODERATION_ACTION_EXECUTION</c> (« Auto Moderation Action Execution Event Fields »).</summary>
internal sealed class AutoModerationActionExecutionPayload
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the action that ran (the action object of the rule).</summary>
    [JsonPropertyName("action")]
    public required AutoModerationActionResponse Action { get; init; }

    /// <summary>Gets the rule ID.</summary>
    [JsonPropertyName("rule_id")]
    public required string RuleId { get; init; }

    /// <summary>Gets the trigger type of the rule.</summary>
    [JsonPropertyName("rule_trigger_type")]
    public required int RuleTriggerType { get; init; }

    /// <summary>Gets the ID of the user whose content triggered the rule.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the ID of the channel of the content; always written, the fake only triggers a rule from a channel.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the ID of the message, omitted when the rule blocked it.</summary>
    [JsonPropertyName("message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MessageId { get; init; }

    /// <summary>Gets the ID of the alert this action posted, omitted for the other actions.</summary>
    [JsonPropertyName("alert_system_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AlertSystemMessageId { get; init; }

    /// <summary>Gets the content, empty without <c>MESSAGE_CONTENT</c>.</summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>Gets the word of the rule that matched, or <see langword="null"/> (written as <c>null</c>).</summary>
    [JsonPropertyName("matched_keyword")]
    public required string? MatchedKeyword { get; init; }

    /// <summary>
    /// Gets the part of the content that matched, or <see langword="null"/> (written as <c>null</c>); empty without <c>MESSAGE_CONTENT</c>.
    /// </summary>
    [JsonPropertyName("matched_content")]
    public required string? MatchedContent { get; init; }
}

/// <summary>The <c>d</c> of <c>THREAD_DELETE</c> (« Thread Delete »): « a subset of the channel object ».</summary>
internal sealed class ThreadDeletePayload
{
    /// <summary>Gets the thread ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the ID of the channel the thread was created in.</summary>
    [JsonPropertyName("parent_id")]
    public required string ParentId { get; init; }

    /// <summary>Gets the thread type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }
}

/// <summary>The <c>d</c> of <c>TYPING_START</c> (« Typing Start Event Fields »).</summary>
internal sealed class TypingStartPayload
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the guild ID, omitted in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }

    /// <summary>Gets the ID of the user who started typing.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets when the user started typing, in Unix seconds.</summary>
    [JsonPropertyName("timestamp")]
    public required long Timestamp { get; init; }

    /// <summary>Gets the member who started typing (with its user), omitted in a DM or for a user who is not a member.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuildMemberResponse? Member { get; init; }
}
