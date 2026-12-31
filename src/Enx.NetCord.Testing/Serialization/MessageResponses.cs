using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>MessageEmbedFooterResponse</c>.</summary>
internal sealed class MessageEmbedFooterResponse
{
    /// <summary>Gets the footer text.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; init; }

    /// <summary>Gets the footer icon URL.</summary>
    [JsonPropertyName("icon_url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconUrl { get; init; }
}

/// <summary>The Discord <c>MessageEmbedAuthorResponse</c>.</summary>
internal sealed class MessageEmbedAuthorResponse
{
    /// <summary>Gets the author name.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>Gets the author URL.</summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }

    /// <summary>Gets the author icon URL.</summary>
    [JsonPropertyName("icon_url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconUrl { get; init; }
}

/// <summary>The Discord <c>MessageEmbedImageResponse</c> (image or thumbnail).</summary>
internal sealed class MessageEmbedImageResponse
{
    /// <summary>Gets the image URL.</summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>Gets the width, if sent.</summary>
    [JsonPropertyName("width")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Width { get; init; }

    /// <summary>Gets the height, if sent.</summary>
    [JsonPropertyName("height")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Height { get; init; }
}

/// <summary>The Discord <c>MessageEmbedFieldResponse</c>.</summary>
internal sealed class MessageEmbedFieldResponse
{
    /// <summary>Gets the field name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the field value.</summary>
    [JsonPropertyName("value")]
    public required string Value { get; init; }

    /// <summary>Gets whether the field is displayed inline.</summary>
    [JsonPropertyName("inline")]
    public required bool Inline { get; init; }
}

/// <summary>The Discord <c>MessageEmbedResponse</c>; the fake only produces <c>rich</c> embeds, and omits what was not sent.</summary>
internal sealed class MessageEmbedResponse
{
    /// <summary>Gets the embed type, always <c>rich</c>.</summary>
    [JsonPropertyName("type")]
    public required string Type { get; init; }

    /// <summary>Gets the title.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>Gets the description.</summary>
    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    /// <summary>Gets the URL.</summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; init; }

    /// <summary>Gets the color.</summary>
    [JsonPropertyName("color")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Color { get; init; }

    /// <summary>Gets the ISO 8601 timestamp.</summary>
    [JsonPropertyName("timestamp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Timestamp { get; init; }

    /// <summary>Gets the footer.</summary>
    [JsonPropertyName("footer")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageEmbedFooterResponse? Footer { get; init; }

    /// <summary>Gets the image.</summary>
    [JsonPropertyName("image")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageEmbedImageResponse? Image { get; init; }

    /// <summary>Gets the thumbnail.</summary>
    [JsonPropertyName("thumbnail")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageEmbedImageResponse? Thumbnail { get; init; }

    /// <summary>Gets the author.</summary>
    [JsonPropertyName("author")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageEmbedAuthorResponse? Author { get; init; }

    /// <summary>Gets the fields.</summary>
    [JsonPropertyName("fields")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageEmbedFieldResponse>? Fields { get; init; }
}

/// <summary>The Discord <c>MessageAttachmentResponse</c>. The URLs are deterministic and fictitious: the fake serves no file.</summary>
internal sealed class MessageAttachmentResponse
{
    /// <summary>Gets the attachment ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the file name.</summary>
    [JsonPropertyName("filename")]
    public required string FileName { get; init; }

    /// <summary>Gets the size in bytes.</summary>
    [JsonPropertyName("size")]
    public required long Size { get; init; }

    /// <summary>Gets the URL.</summary>
    [JsonPropertyName("url")]
    public required string Url { get; init; }

    /// <summary>Gets the proxy URL.</summary>
    [JsonPropertyName("proxy_url")]
    public required string ProxyUrl { get; init; }

    /// <summary>Gets the media type.</summary>
    [JsonPropertyName("content_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentType { get; init; }

    /// <summary>Gets the title.</summary>
    [JsonPropertyName("title")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; init; }

    /// <summary>Gets the description.</summary>
    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }

    /// <summary>Gets whether the attachment is ephemeral (an upload of an interaction option); omitted for a message attachment.</summary>
    [JsonPropertyName("ephemeral")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Ephemeral { get; init; }
}

/// <summary>The Discord <c>MessageStickerItemResponse</c>: what a message shows of a sticker it was sent with.</summary>
internal sealed class MessageStickerItemResponse
{
    /// <summary>Gets the sticker ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the sticker name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the format type of the sticker.</summary>
    [JsonPropertyName("format_type")]
    public required int FormatType { get; init; }
}

/// <summary>The Discord <c>MessageMentionChannelResponse</c>: a channel a crossposted message names.</summary>
internal sealed class MessageChannelMentionResponse
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild of the channel.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the channel name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the channel type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }
}

/// <summary>The Discord <c>MessageReferenceResponse</c>.</summary>
internal sealed class MessageReferenceResponse
{
    /// <summary>Gets the reference type; <c>0</c> for a reply.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the message ID; absent for the <c>THREAD_CREATED</c> message of a thread, which names a channel only.</summary>
    [JsonPropertyName("message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public required string? MessageId { get; init; }

    /// <summary>Gets the guild ID, absent in a DM.</summary>
    [JsonPropertyName("guild_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GuildId { get; init; }
}

/// <summary>
/// A top-level message component, written as the detached JSON the state keeps (normalized by <c>MessageComponents</c>, M2-05). The one
/// projection, <c>MessageWire.ToResponse</c>, writes the stored ones on every path that shows a message.
/// </summary>
/// <param name="value">The component object.</param>
[JsonConverter(typeof(MessageComponentResponseConverter))]
internal sealed class MessageComponentResponse(JsonElement value)
{
    /// <summary>Gets the component object.</summary>
    public JsonElement Value { get; } = value;
}

/// <summary>Writes a <see cref="MessageComponentResponse"/> as its JSON object, and reads one back as is.</summary>
internal sealed class MessageComponentResponseConverter : JsonConverter<MessageComponentResponse>
{
    /// <inheritdoc />
    public override MessageComponentResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(JsonElement.ParseValue(ref reader));

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, MessageComponentResponse value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        value.Value.WriteTo(writer);
    }
}

/// <summary>The Discord <c>MessageResponse</c> (spec schema of <c>get_message</c>), as sent in REST responses: no <c>guild_id</c> and no <c>member</c>.</summary>
internal sealed class MessageResponse
{
    /// <summary>Gets the message ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the author.</summary>
    [JsonPropertyName("author")]
    public required UserResponse Author { get; init; }

    /// <summary>Gets the content.</summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>Gets the creation instant, ISO 8601.</summary>
    [JsonPropertyName("timestamp")]
    public required string Timestamp { get; init; }

    /// <summary>Gets the instant of the last edit, <see langword="null"/> if never edited.</summary>
    [JsonPropertyName("edited_timestamp")]
    public required string? EditedTimestamp { get; init; }

    /// <summary>Gets whether the message is text-to-speech.</summary>
    [JsonPropertyName("tts")]
    public required bool Tts { get; init; }

    /// <summary>Gets whether <c>@everyone</c> or <c>@here</c> is mentioned.</summary>
    [JsonPropertyName("mention_everyone")]
    public required bool MentionEveryone { get; init; }

    /// <summary>Gets the mentioned users.</summary>
    [JsonPropertyName("mentions")]
    public required List<UserResponse> Mentions { get; init; }

    /// <summary>Gets the mentioned role IDs.</summary>
    [JsonPropertyName("mention_roles")]
    public required List<string> MentionRoles { get; init; }

    /// <summary>Gets the channels a crossposted message names; omitted when there are none, and for every other message.</summary>
    [JsonPropertyName("mention_channels")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageChannelMentionResponse>? MentionChannels { get; init; }

    /// <summary>Gets the attachments.</summary>
    [JsonPropertyName("attachments")]
    public required List<MessageAttachmentResponse> Attachments { get; init; }

    /// <summary>Gets the embeds.</summary>
    [JsonPropertyName("embeds")]
    public required List<MessageEmbedResponse> Embeds { get; init; }

    /// <summary>Gets whether the message is pinned.</summary>
    [JsonPropertyName("pinned")]
    public required bool Pinned { get; init; }

    /// <summary>Gets the message type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the message flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets the components: the stored components, <c>[]</c> when none.</summary>
    [JsonPropertyName("components")]
    public required List<MessageComponentResponse> Components { get; init; }

    /// <summary>Gets the stickers the message was sent with; omitted when there are none. The deprecated <c>stickers</c> is not written.</summary>
    [JsonPropertyName("sticker_items")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageStickerItemResponse>? StickerItems { get; init; }

    /// <summary>Gets the reactions, in the order of the first reaction with each emoji; omitted when there are none, as Discord does.</summary>
    [JsonPropertyName("reactions")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageReactionResponse>? Reactions { get; init; }

    /// <summary>Gets the nonce the client sent, written with the JSON type it was sent with.</summary>
    [JsonPropertyName("nonce")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public NonceResponse? Nonce { get; init; }

    /// <summary>Gets the reply reference.</summary>
    [JsonPropertyName("message_reference")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageReferenceResponse? MessageReference { get; init; }

    /// <summary>
    /// Gets the replied-to message of a reply: absent for a message that is no reply, <c>null</c> when the replied-to message was
    /// deleted (Discord: absent means unknown, <c>null</c> means deleted).
    /// </summary>
    [JsonPropertyName("referenced_message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReferencedMessageResponse? ReferencedMessage { get; init; }

    /// <summary>Gets the poll the message was created with; omitted for a message without one.</summary>
    [JsonPropertyName("poll")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PollResponse? Poll { get; init; }

    /// <summary>Gets the message a forward copied (one snapshot); omitted for a message that is not a forward.</summary>
    [JsonPropertyName("message_snapshots")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageSnapshotResponse>? MessageSnapshots { get; init; }

    /// <summary>Gets the thread the message started, or whose <c>THREAD_CREATED</c> message it is; omitted without one.</summary>
    [JsonPropertyName("thread")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThreadResponse? Thread { get; init; }

    /// <summary>Gets the ID of the application, written as the webhook of a message an interaction created; omitted for any other message.</summary>
    [JsonPropertyName("webhook_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WebhookId { get; init; }

    /// <summary>Gets the ID of the application of a message an interaction created; omitted for any other message.</summary>
    [JsonPropertyName("application_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApplicationId { get; init; }

    /// <summary>Gets the metadata of the interaction that created the message; omitted for any other message.</summary>
    [JsonPropertyName("interaction_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageInteractionMetadataResponse? InteractionMetadata { get; init; }

    /// <summary>Gets the deprecated interaction object, sent for the response to an application command only.</summary>
    [JsonPropertyName("interaction")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageInteractionResponse? Interaction { get; init; }
}

/// <summary>
/// The Discord <c>interaction_metadata</c> of a message: one class for the three shapes of the spec
/// (<c>ApplicationCommandInteractionMetadataResponse</c>, <c>MessageComponentInteractionMetadataResponse</c>,
/// <c>ModalSubmitInteractionMetadataResponse</c>), whose optional fields are told apart by <see cref="Type"/> and written only when the shape has them.
/// </summary>
internal sealed class MessageInteractionMetadataResponse
{
    /// <summary>Gets the ID of the interaction.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the interaction type: 2 (application command), 3 (message component) or 5 (modal submit).</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the user who triggered the interaction.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>Gets the installation owners by integration type (<c>0</c>, guild install).</summary>
    [JsonPropertyName("authorizing_integration_owners")]
    public required Dictionary<string, string> AuthorizingIntegrationOwners { get; init; }

    /// <summary>Gets the ID of the original response, present only on a followup.</summary>
    [JsonPropertyName("original_response_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalResponseMessageId { get; init; }

    /// <summary>Gets the user a user command ran on.</summary>
    [JsonPropertyName("target_user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? TargetUser { get; init; }

    /// <summary>Gets the ID of the message a message command ran on.</summary>
    [JsonPropertyName("target_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetMessageId { get; init; }

    /// <summary>Gets the ID of the message that held the component of a message component interaction.</summary>
    [JsonPropertyName("interacted_message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InteractedMessageId { get; init; }

    /// <summary>Gets the metadata of the interaction that opened the modal of a modal submit interaction.</summary>
    [JsonPropertyName("triggering_interaction_metadata")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageInteractionMetadataResponse? TriggeringInteractionMetadata { get; init; }
}

/// <summary>The Discord <c>MessageInteractionResponse</c> (deprecated <c>interaction</c> of a message).</summary>
internal sealed class MessageInteractionResponse
{
    /// <summary>Gets the ID of the interaction.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the interaction type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the name of the command, with its subcommand group and subcommand.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the user who invoked the interaction.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>
    /// Gets the membership of the user in the guild, a partial member (no <c>user</c>); omitted in a DM. The spec's schema does not declare it,
    /// the docs do (<c>receiving-and-responding.mdx</c>, « Message Interaction Structure »: <c>member?</c>; a contract exception covers it).
    /// </summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PartialMemberResponse? Member { get; init; }
}

/// <summary>The Discord partial guild member: a <c>GuildMemberResponse</c> without its <c>user</c>, as an object that already names the user shows it.</summary>
internal sealed class PartialMemberResponse
{
    /// <summary>Gets the guild nickname, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("nick")]
    public string? Nick { get; init; }

    /// <summary>Gets the guild avatar hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    /// <summary>Gets the guild banner hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets the role IDs, snowflake strings; <c>@everyone</c> is never listed.</summary>
    [JsonPropertyName("roles")]
    public required List<string> Roles { get; init; }

    /// <summary>Gets when the user joined, ISO 8601.</summary>
    [JsonPropertyName("joined_at")]
    public required string JoinedAt { get; init; }

    /// <summary>Gets when the user started boosting the guild; always <see langword="null"/> (boosts are not modeled).</summary>
    [JsonPropertyName("premium_since")]
    public string? PremiumSince { get; init; }

    /// <summary>Gets whether the user is deafened in voice channels.</summary>
    [JsonPropertyName("deaf")]
    public required bool Deaf { get; init; }

    /// <summary>Gets whether the user is muted in voice channels.</summary>
    [JsonPropertyName("mute")]
    public required bool Mute { get; init; }

    /// <summary>Gets the guild member flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets whether the user has not passed the membership screening; always <see langword="false"/>.</summary>
    [JsonPropertyName("pending")]
    public required bool Pending { get; init; }

    /// <summary>Gets when the timeout ends, ISO 8601, or <see langword="null"/>.</summary>
    [JsonPropertyName("communication_disabled_until")]
    public string? CommunicationDisabledUntil { get; init; }
}

/// <summary>The Discord <c>MessageReactionEmojiResponse</c> of a poll answer: both <c>id</c> and <c>name</c> are written, <c>null</c> when absent.</summary>
internal sealed class PollEmojiResponse
{
    /// <summary>Gets the custom emoji ID, <see langword="null"/> for a default emoji.</summary>
    [JsonPropertyName("id")]
    public required string? Id { get; init; }

    /// <summary>Gets the emoji name or the unicode character.</summary>
    [JsonPropertyName("name")]
    public required string? Name { get; init; }

    /// <summary>Gets whether the emoji is animated.</summary>
    [JsonPropertyName("animated")]
    public required bool Animated { get; init; }
}

/// <summary>The Discord <c>PollMediaResponse</c>: the text and, for an answer, the optional emoji.</summary>
internal sealed class PollMediaResponse
{
    /// <summary>Gets the text; omitted for an answer that has only an emoji.</summary>
    [JsonPropertyName("text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }

    /// <summary>Gets the emoji; omitted when there is none.</summary>
    [JsonPropertyName("emoji")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PollEmojiResponse? Emoji { get; init; }
}

/// <summary>The Discord <c>PollAnswerResponse</c>.</summary>
internal sealed class PollAnswerResponse
{
    /// <summary>Gets the answer ID, 1 for the first answer.</summary>
    [JsonPropertyName("answer_id")]
    public required int AnswerId { get; init; }

    /// <summary>Gets the data of the answer.</summary>
    [JsonPropertyName("poll_media")]
    public required PollMediaResponse PollMedia { get; init; }
}

/// <summary>The Discord <c>PollResultsResponse</c>; the votes are final once the poll has ended.</summary>
internal sealed class PollResultsResponse
{
    /// <summary>Gets the votes of each answer that has some (<c>PollResultsEntryResponse</c>).</summary>
    [JsonPropertyName("answer_counts")]
    public required List<PollResultsEntryResponse> AnswerCounts { get; init; }

    /// <summary>Gets whether the votes have been precisely counted.</summary>
    [JsonPropertyName("is_finalized")]
    public required bool IsFinalized { get; init; }
}

/// <summary>The Discord <c>PollResultsEntryResponse</c>: the votes of one answer.</summary>
internal sealed class PollResultsEntryResponse
{
    /// <summary>Gets the answer ID.</summary>
    [JsonPropertyName("id")]
    public required int Id { get; init; }

    /// <summary>Gets the number of votes.</summary>
    [JsonPropertyName("count")]
    public required int Count { get; init; }

    /// <summary>Gets whether the current user voted for this answer.</summary>
    [JsonPropertyName("me_voted")]
    public required bool MeVoted { get; init; }
}

/// <summary>The Discord <c>PollAnswerDetailsResponse</c>: the voters of an answer.</summary>
internal sealed class PollVotersResponse
{
    /// <summary>Gets the voters, by ascending ID.</summary>
    [JsonPropertyName("users")]
    public required List<UserResponse> Users { get; init; }
}

/// <summary>The Discord <c>PollResponse</c>.</summary>
internal sealed class PollResponse
{
    /// <summary>Gets the question; only its text is supported.</summary>
    [JsonPropertyName("question")]
    public required PollMediaResponse Question { get; init; }

    /// <summary>Gets the answers.</summary>
    [JsonPropertyName("answers")]
    public required List<PollAnswerResponse> Answers { get; init; }

    /// <summary>Gets the instant the poll ends, ISO 8601.</summary>
    [JsonPropertyName("expiry")]
    public required string Expiry { get; init; }

    /// <summary>Gets whether a user can select several answers.</summary>
    [JsonPropertyName("allow_multiselect")]
    public required bool AllowMultiselect { get; init; }

    /// <summary>Gets the layout type, <c>1</c>.</summary>
    [JsonPropertyName("layout_type")]
    public required int LayoutType { get; init; }

    /// <summary>Gets the results.</summary>
    [JsonPropertyName("results")]
    public required PollResultsResponse Results { get; init; }
}

/// <summary>The Discord <c>MessageSnapshotResponse</c>: the copy a forward holds.</summary>
internal sealed class MessageSnapshotResponse
{
    /// <summary>Gets the copied message: the minimal subset of fields, without <c>author</c>.</summary>
    [JsonPropertyName("message")]
    public required MinimalContentMessageResponse Message { get; init; }
}

/// <summary>The Discord <c>MinimalContentMessageResponse</c>: the fields of a message a snapshot keeps (no ID, channel, author or pin state).</summary>
internal sealed class MinimalContentMessageResponse
{
    /// <summary>Gets the type of the copied message.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the content.</summary>
    [JsonPropertyName("content")]
    public required string Content { get; init; }

    /// <summary>Gets the mentioned users.</summary>
    [JsonPropertyName("mentions")]
    public required List<UserResponse> Mentions { get; init; }

    /// <summary>Gets the mentioned role IDs.</summary>
    [JsonPropertyName("mention_roles")]
    public required List<string> MentionRoles { get; init; }

    /// <summary>Gets the attachments, with the URLs of the original message.</summary>
    [JsonPropertyName("attachments")]
    public required List<MessageAttachmentResponse> Attachments { get; init; }

    /// <summary>Gets the embeds.</summary>
    [JsonPropertyName("embeds")]
    public required List<MessageEmbedResponse> Embeds { get; init; }

    /// <summary>Gets the creation instant of the original message, ISO 8601.</summary>
    [JsonPropertyName("timestamp")]
    public required string Timestamp { get; init; }

    /// <summary>Gets the instant of the last edit of the original message, <see langword="null"/> if never edited.</summary>
    [JsonPropertyName("edited_timestamp")]
    public required string? EditedTimestamp { get; init; }

    /// <summary>Gets the flags of the original message.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets the components, <c>[]</c> when none.</summary>
    [JsonPropertyName("components")]
    public required List<MessageComponentResponse> Components { get; init; }

    /// <summary>Gets the stickers of the original message; omitted when there are none.</summary>
    [JsonPropertyName("sticker_items")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageStickerItemResponse>? StickerItems { get; init; }
}

/// <summary>A message <c>nonce</c> (<c>oneOf</c> an <c>int64</c> or a string in the spec), in the type the client sent.</summary>
/// <param name="Text">The nonce as text.</param>
/// <param name="IsNumber">Whether it is written as a JSON number.</param>
[JsonConverter(typeof(NonceResponseConverter))]
internal sealed record NonceResponse(string Text, bool IsNumber);

/// <summary>Writes a <see cref="NonceResponse"/> as a JSON number or string.</summary>
internal sealed class NonceResponseConverter : JsonConverter<NonceResponse>
{
    /// <inheritdoc />
    public override NonceResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("The fake only writes nonces.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, NonceResponse value, JsonSerializerOptions options)
    {
        if (value.IsNumber)
        {
            writer.WriteNumberValue(long.Parse(value.Text, CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteStringValue(value.Text);
        }
    }
}

/// <summary>
/// Holds the <c>referenced_message</c> of a reply so that "deleted" (<c>null</c>) can be told from "not a reply" (property omitted):
/// the property is omitted when this wrapper is <see langword="null"/>, and written as <c>null</c> when <see cref="Message"/> is.
/// </summary>
/// <param name="Message">The replied-to message, or <see langword="null"/> when it was deleted.</param>
[JsonConverter(typeof(ReferencedMessageResponseConverter))]
internal sealed record ReferencedMessageResponse(MessageResponse? Message);

/// <summary>Writes a <see cref="ReferencedMessageResponse"/> as the message it holds, or <c>null</c>.</summary>
internal sealed class ReferencedMessageResponseConverter : JsonConverter<ReferencedMessageResponse>
{
    /// <inheritdoc />
    public override ReferencedMessageResponse Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw new NotSupportedException("The fake only writes referenced messages.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, ReferencedMessageResponse value, JsonSerializerOptions options)
    {
        if (value.Message is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            JsonSerializer.Serialize(writer, value.Message, FakeDiscordJsonContext.Default.MessageResponse);
        }
    }
}
