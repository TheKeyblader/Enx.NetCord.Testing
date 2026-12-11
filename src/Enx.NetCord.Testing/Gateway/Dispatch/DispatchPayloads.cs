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

/// <summary>The partial emoji of a reaction event: <c>id</c> (<see langword="null"/> for a unicode emoji) and <c>name</c>.</summary>
internal sealed class PartialEmojiPayload
{
    /// <summary>Gets the custom emoji ID, or <see langword="null"/> for a unicode emoji (written as <c>null</c>).</summary>
    [JsonPropertyName("id")]
    public required string? Id { get; init; }

    /// <summary>Gets the unicode emoji, or the custom emoji's name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }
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

    /// <summary>Gets the ID of the author of the message.</summary>
    [JsonPropertyName("message_author_id")]
    public required string MessageAuthorId { get; init; }

    /// <summary>Gets whether it is a super reaction.</summary>
    [JsonPropertyName("burst")]
    public required bool Burst { get; init; }

    /// <summary>Gets the colors of a super reaction; the fake models none, so it is empty.</summary>
    [JsonPropertyName("burst_colors")]
    public required List<string> BurstColors { get; init; }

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
