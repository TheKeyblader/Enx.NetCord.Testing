using System.Collections.Immutable;
using System.Text.Json;
using NetCord;

namespace Enx.NetCord.Testing.State;

// Immutable values carried by messages. They are plain data (no behaviour) shared by inputs, entities and snapshots,
// so a message never exposes anything mutable. Embeds keep the strings as sent: Discord does not normalize them.

/// <summary>
/// What whoever writes the text of a message may do with it (ADR 0019, § 2 and amendment 19B). What it may not do is filtered out of the
/// message, never refused. Each operation that writes a text says who writes: it is never read from the message.
/// </summary>
/// <param name="MentionEveryone"><c>@everyone</c>, <c>@here</c> and the roles that are not mentionable mention (<c>MENTION_EVERYONE</c>).</param>
/// <param name="ExternalEmojis">The custom emojis of another guild are kept as written (<c>USE_EXTERNAL_EMOJIS</c>).</param>
internal readonly record struct MessageWritePermissions(bool MentionEveryone, bool ExternalEmojis)
{
    /// <summary>Gets what an exempt writer has: everything.</summary>
    internal static MessageWritePermissions All { get; } = new(MentionEveryone: true, ExternalEmojis: true);

    /// <summary>Reads them from a permission set.</summary>
    /// <param name="permissions">The permission bits of the writer.</param>
    /// <returns>What they let the writer do.</returns>
    internal static MessageWritePermissions From(ulong permissions) =>
        new((permissions & (ulong)Permissions.MentionEveryone) != 0, (permissions & (ulong)Permissions.UseExternalEmojis) != 0);
}

/// <summary>The footer of an embed.</summary>
internal sealed record EmbedFooterValue(string? Text, string? IconUrl);

/// <summary>The author block of an embed.</summary>
internal sealed record EmbedAuthorValue(string? Name, string? Url, string? IconUrl);

/// <summary>An embed image or thumbnail. The fake never fetches or resizes anything, so width and height are the ones sent.</summary>
internal sealed record EmbedMediaValue(string? Url, int? Width, int? Height);

/// <summary>A field of an embed.</summary>
internal sealed record EmbedFieldValue(string Name, string Value, bool Inline);

/// <summary>
/// An embed, <c>rich</c> unless <c>Type</c> says otherwise (only the state makes another one: <c>poll_result</c>).
/// <see cref="Timestamp"/> is the ISO 8601 text as sent.
/// </summary>
internal sealed record EmbedValue(
    string? Title,
    string? Description,
    string? Url,
    int? Color,
    string? Timestamp,
    EmbedFooterValue? Footer,
    EmbedMediaValue? Image,
    EmbedMediaValue? Thumbnail,
    EmbedAuthorValue? Author,
    ImmutableArray<EmbedFieldValue> Fields
)
{
    /// <summary>The <c>type</c> of an embed the state makes itself; <see langword="null"/> for a <c>rich</c> one.</summary>
    internal string? Type { get; init; }
}

/// <summary>An attachment of a message. Only the metadata is kept: the fake serves no file.</summary>
internal sealed record AttachmentValue(ulong Id, string FileName, long Size, string? ContentType, string? Title, string? Description);

/// <summary>An uploaded file, before the state gives it an ID.</summary>
internal sealed record NewAttachment(
    string FileName,
    long Size,
    string? ContentType = null,
    string? Title = null,
    string? Description = null
);

/// <summary>
/// A sticker a message was sent with (the Discord sticker item: <c>id</c>, <c>name</c>, <c>format_type</c>), copied from the sticker when the
/// message is created: the message keeps it as it was, whatever happens to the sticker afterwards.
/// </summary>
/// <param name="Id">The sticker ID.</param>
/// <param name="Name">The name the sticker had.</param>
/// <param name="FormatType">The Discord format type: 1 PNG, 2 APNG, 3 Lottie, 4 GIF.</param>
internal sealed record MessageStickerValue(ulong Id, string Name, int FormatType);

/// <summary>A channel a crossposted message names (<c>mention_channels</c>), as it was when the copy was made.</summary>
/// <param name="Id">The channel ID.</param>
/// <param name="GuildId">Its guild.</param>
/// <param name="Name">The name it had.</param>
/// <param name="Kind">Its type.</param>
internal sealed record ChannelMentionValue(ulong Id, ulong GuildId, string Name, ChannelKind Kind);

/// <summary>
/// The <c>allowed_mentions</c> of a request. An absent object (<see langword="null"/> where it is used) means the default of the message whose
/// content is written: <see cref="UsersOnly"/> for a message an interaction created, <see cref="Everything"/> for any other.
/// </summary>
internal sealed record AllowedMentionsValue(
    bool ParseUsers,
    bool ParseRoles,
    bool ParseEveryone,
    ImmutableArray<ulong> Users,
    ImmutableArray<ulong> Roles,
    bool RepliedUser
)
{
    /// <summary>
    /// The default of an ordinary message and of an incoming webhook (type 1): <c>parse: ["users","roles","everyone"]</c>. The author a reply
    /// cites is let through too: the reply itself keeps whether it pings them (<see cref="MessageEntity.PingsRepliedAuthor"/>).
    /// </summary>
    internal static AllowedMentionsValue Everything { get; } = new(true, true, true, [], [], RepliedUser: true);

    /// <summary>The default of an application webhook (type 3), which sends the interaction responses and followups: <c>parse: ["users"]</c>.</summary>
    internal static AllowedMentionsValue UsersOnly { get; } = new(true, false, false, [], [], RepliedUser: false);
}

/// <summary>
/// The <c>message_reference</c> of a reply (<see cref="Type"/> <c>0</c>) or of a forward (<c>1</c>, <see cref="FakeDiscordState.ForwardReferenceType"/>), as sent.
/// A forward names its source channel in <see cref="ChannelId"/> (the validator requires it); a reply may leave it out.
/// </summary>
internal sealed record MessageReferenceInput(ulong MessageId, ulong? ChannelId, bool FailIfNotExists, int Type = 0);

/// <summary>
/// The resolved reply or forward target stored on a message; for a forward the IDs are those of the source message. An interaction response
/// (M2-15B) stores one too: the message a message command ran on (type 23 message) or the message holding the component (type 0 message).
/// The <c>THREAD_CREATED</c> message of a thread (type 18) names the thread alone, with no <see cref="MessageId"/> (ADR 0020).
/// </summary>
internal sealed record MessageReferenceValue(ulong? MessageId, ulong ChannelId, ulong? GuildId, int Type = 0)
{
    /// <summary>
    /// Tells whether a message of type <paramref name="messageType"/> shows the target it references as <c>referenced_message</c>:
    /// a default reference (not a forward) of a message of type 19 (reply), 21 (thread starter) or 23 (context menu command), the only types
    /// <c>message.mdx</c> (footnote 4) returns <c>referenced_message</c> for. Any other message that holds a reference has the
    /// <c>message_reference</c> alone: the system message of a pin (6), the response to a component (0).
    /// </summary>
    /// <param name="messageType">The type of the message that holds the reference.</param>
    /// <returns><see langword="true"/> when the message projects the target it references.</returns>
    internal bool IsResolvedFor(int messageType) => Type == 0 && messageType is 19 or 21 or 23;
}

/// <summary>
/// The message a forward copied (the Discord <c>message_snapshots[0].message</c>, <c>MinimalContentMessageResponse</c>): taken when the forward
/// is created and immutable afterwards: the mentioned users are frozen as <see cref="UserSnapshot"/> values too, so that no projection of the
/// forward (REST, Gateway, interaction payload) has a user to look up. <see cref="SourceChannelId"/> keeps the channel of the original message so that the attachment URLs,
/// which name it, stay those of the original.
/// </summary>
internal sealed record ForwardedMessageValue(
    int Type,
    string Content,
    ImmutableArray<EmbedValue> Embeds,
    ImmutableArray<AttachmentValue> Attachments,
    DateTimeOffset Timestamp,
    DateTimeOffset? EditedTimestamp,
    int Flags,
    ImmutableArray<UserSnapshot> MentionedUsers,
    ImmutableArray<ulong> MentionRoleIds,
    JsonElement Components,
    ImmutableArray<MessageStickerValue> Stickers,
    ulong SourceChannelId
);

/// <summary>The emoji of a poll answer, as sent: a custom emoji by <see cref="Id"/> or a default one by <see cref="Name"/>. Neither is checked against an emoji table.</summary>
internal sealed record PollEmojiValue(ulong? Id, string? Name, bool Animated);

/// <summary>An answer of a poll being created: a text, an emoji, or both.</summary>
internal sealed record PollAnswerInput(string? Text, PollEmojiValue? Emoji);

/// <summary>
/// The <c>poll</c> of a message being created (the Discord <c>PollCreateRequest</c>), validated: the answers are 1 to 10, the duration is 1 to 768
/// hours, the layout is <c>1</c>. The state gives it the answer IDs and the expiry.
/// </summary>
internal sealed record PollInput(
    string Question,
    IReadOnlyList<PollAnswerInput> Answers,
    int DurationHours,
    bool AllowMultiselect,
    int LayoutType
);

/// <summary>An answer of a stored poll; <see cref="AnswerId"/> starts at 1 and goes up sequentially.</summary>
internal sealed record PollAnswerValue(int AnswerId, string? Text, PollEmojiValue? Emoji);

/// <summary>
/// The poll of a message (the Discord <c>PollResponse</c>), stored when the message is created (ADR 0021). Its votes are kept by the message
/// (<see cref="MessageEntity.PollVotes"/>): a snapshot carries their <see cref="Counts"/>.
/// </summary>
internal sealed record PollValue(
    string Question,
    ImmutableArray<PollAnswerValue> Answers,
    DateTimeOffset Expiry,
    bool AllowMultiselect,
    int LayoutType
)
{
    /// <summary>Whether the poll has ended: it takes no vote any more. An early end also moves <see cref="Expiry"/>.</summary>
    internal bool Ended { get; init; }

    /// <summary>The votes of each answer, in the order of <see cref="Answers"/>. Filled in snapshots only.</summary>
    internal ImmutableArray<int> Counts { get; init; } = [];
}
