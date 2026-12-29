using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Threads;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Messages;

/// <summary>
/// Projects detached message snapshots into the wire DTOs of every path that shows a message: the message routes, the Gateway dispatches, the
/// interaction payloads and the token routes. The components are the ones the state keeps (normalized, <see cref="MessageSnapshot.Components"/>);
/// a message without any has <c>[]</c>.
/// </summary>
internal static class MessageWire
{
    /// <summary>The host the deterministic attachment URLs point at; nothing is ever served there.</summary>
    internal const string CdnHost = AttachmentLinks.CdnHost;

    private const string MediaHost = AttachmentLinks.MediaHost;

    /// <summary>
    /// The projection of a message answered to a REST request: what the application reads of it (<see cref="FakeDiscordState.AsReadByApplication"/>,
    /// the <c>MESSAGE_CONTENT</c> intent), then <see cref="ToResponse"/>. Every route that returns a message goes through here, never through
    /// <see cref="ToResponse"/> directly (checked by <c>RestMessageProjectionTests</c>).
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="state">The fake's state.</param>
    /// <returns>The DTO.</returns>
    public static MessageResponse ToRestResponse(MessageSnapshot message, FakeDiscordState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return ToResponse(state.AsReadByApplication(message), state.FindUser);
    }

    /// <summary>
    /// Projects a message and the users it names (author, mentions, replied-to author) with <paramref name="findUser"/>, as given: the caller has
    /// decided what its reader may see.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="findUser">Looks a user up in the state (<c>FindUser</c>).</param>
    /// <param name="nested">Whether the message is itself the replied-to message of another one: its own <c>referenced_message</c> is then omitted.</param>
    /// <returns>The DTO.</returns>
    public static MessageResponse ToResponse(MessageSnapshot message, Func<ulong, UserSnapshot?> findUser, bool nested = false)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(findUser);

        return new MessageResponse
        {
            Id = Id(message.Id),
            ChannelId = Id(message.ChannelId),
            // The author of a webhook message is no user of the state: the message carries it.
            Author = message.Webhook is { } hook ? UserWire.ToWebhookAuthor(hook.Author) : User(message.AuthorId, findUser),
            Content = message.Content,
            Timestamp = message.Timestamp.ToString("O", CultureInfo.InvariantCulture),
            EditedTimestamp = message.EditedTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Tts = message.Tts,
            MentionEveryone = message.MentionEveryone,
            Mentions = [.. message.MentionUserIds.Select(id => User(id, findUser))],
            MentionRoles = [.. message.MentionRoleIds.Select(Id)],
            Attachments = [.. message.Attachments.Select(a => ToAttachment(message.ChannelId, a))],
            Embeds = [.. message.Embeds.Select(ToEmbed)],
            Pinned = message.Pinned,
            Type = message.Type,
            Flags = message.Flags,
            Components = [.. message.Components.EnumerateArray().Select(component => new MessageComponentResponse(component))],
            StickerItems = ToStickerItems(message.Stickers),
            Reactions = Reactions.ReactionWire.ToResponses(message.Reactions),
            Nonce = message.Nonce is { } nonce ? new NonceResponse(nonce, message.NumericNonce) : null,
            MessageReference = message.Reference is { } reference
                ? new MessageReferenceResponse
                {
                    Type = reference.Type,
                    ChannelId = Id(reference.ChannelId),
                    MessageId = reference.MessageId is { } referencedId ? Id(referencedId) : null,
                    GuildId = reference.GuildId is { } guildId ? Id(guildId) : null,
                }
                : null,

            // A reference whose target is gone is written as an explicit null (Discord: absent = unknown, null = deleted). A
            // replied-to message is a BasicMessageResponse: it never carries its own referenced_message, whatever it replies to.
            // A forward has no referenced_message: its coupled field is message_snapshots (message.mdx, « Message Reference Types »).
            // The response to a component has a message_reference to the message of the component, and no referenced_message (type 0: message.mdx, footnote 4).
            ReferencedMessage =
                nested || message.Reference is not { } resolving || !resolving.IsResolvedFor(message.Type)
                    ? null
                    : new ReferencedMessageResponse(
                        message.ReferencedMessage is { } referenced ? ToResponse(referenced, findUser, nested: true) : null
                    ),
            Poll = message.Poll is { } poll ? ToPoll(poll) : null,
            MessageSnapshots = message.Forwarded is { } forwarded
                ? [new MessageSnapshotResponse { Message = ToSnapshot(forwarded) }]
                : null,

            // The message of an incoming webhook names it, and the application that owns it. The message an interaction created has the
            // application as webhook (message.mdx, webhook_id / application_id), and the interaction it answers is described by its metadata,
            // plus the deprecated object for a command (M2-15).
            WebhookId =
                message.Webhook is { } sender ? Id(sender.WebhookId)
                : message.Interaction is { } interaction ? Id(interaction.ApplicationId)
                : null,
            ApplicationId =
                message.Webhook is { } webhookOwner ? Id(webhookOwner.ApplicationId)
                : message.Interaction is { } owner ? Id(owner.ApplicationId)
                : null,
            InteractionMetadata = message.Interaction is { } source ? ToMetadata(source.Metadata, findUser) : null,
            Interaction = message.Interaction is { DeprecatedName: { } name } named
                ? new MessageInteractionResponse
                {
                    Id = Id(named.Metadata.InteractionId),
                    Type = named.Metadata.Type,
                    Name = name,
                    User = User(named.Metadata.UserId, findUser),
                    Member = named.InvokerMember is { } member ? MemberWire.ToPartialMember(member) : null,
                }
                : null,
            Thread = message.Thread is { } thread ? ThreadWire.ToThread(thread) : null,
        };
    }

    private static MessageInteractionMetadataResponse ToMetadata(InteractionMetadataValue metadata, Func<ulong, UserSnapshot?> findUser) =>
        new()
        {
            Id = Id(metadata.InteractionId),
            Type = metadata.Type,
            User = User(metadata.UserId, findUser),

            // The same keys as the payload of the interaction, written by the same projection.
            AuthorizingIntegrationOwners = InteractionWire.ToOwners(metadata.Owners),
            OriginalResponseMessageId = metadata.OriginalResponseMessageId is { } original ? Id(original) : null,
            TargetUser = metadata.TargetUserId is { } target ? User(target, findUser) : null,
            TargetMessageId = metadata.TargetMessageId is { } targetMessage ? Id(targetMessage) : null,
            InteractedMessageId = metadata.InteractedMessageId is { } interacted ? Id(interacted) : null,
            TriggeringInteractionMetadata = metadata.Triggering is { } triggering ? ToMetadata(triggering, findUser) : null,
        };

    private static PollResponse ToPoll(PollValue poll) =>
        new()
        {
            Question = new PollMediaResponse { Text = poll.Question },
            Answers =
            [
                .. poll.Answers.Select(answer => new PollAnswerResponse
                {
                    AnswerId = answer.AnswerId,
                    PollMedia = new PollMediaResponse
                    {
                        Text = answer.Text,
                        Emoji = answer.Emoji is { } emoji
                            ? new PollEmojiResponse
                            {
                                Id = emoji.Id is { } emojiId ? Id(emojiId) : null,
                                Name = emoji.Name,
                                Animated = emoji.Animated,
                            }
                            : null,
                    },
                }),
            ],
            Expiry = poll.Expiry.ToString("O", CultureInfo.InvariantCulture),
            AllowMultiselect = poll.AllowMultiselect,
            LayoutType = poll.LayoutType,

            // No vote is modeled yet (M4-REST-06): the counts stay empty and the tally is never final.
            Results = new PollResultsResponse { AnswerCounts = [], IsFinalized = false },
        };

    // The users a snapshot mentions are frozen in it (ForwardedMessageValue.MentionedUsers): nothing is looked up, so no path that shows a
    // forward needs to collect them (Gateway context, interaction payloads).
    private static MinimalContentMessageResponse ToSnapshot(ForwardedMessageValue copy) =>
        new()
        {
            Type = copy.Type,
            Content = copy.Content,
            Mentions = [.. copy.MentionedUsers.Select(UserWire.ToUser)],
            MentionRoles = [.. copy.MentionRoleIds.Select(Id)],
            Attachments = [.. copy.Attachments.Select(a => ToAttachment(copy.SourceChannelId, a))],
            Embeds = [.. copy.Embeds.Select(ToEmbed)],
            Timestamp = copy.Timestamp.ToString("O", CultureInfo.InvariantCulture),
            EditedTimestamp = copy.EditedTimestamp?.ToString("O", CultureInfo.InvariantCulture),
            Flags = copy.Flags,
            Components = [.. copy.Components.EnumerateArray().Select(component => new MessageComponentResponse(component))],
            StickerItems = ToStickerItems(copy.Stickers),
        };

    // Sent only for a message that has stickers (message.mdx, sticker_items).
    private static List<MessageStickerItemResponse>? ToStickerItems(ImmutableArray<MessageStickerValue> stickers) =>
        stickers.IsEmpty
            ? null
            :
            [
                .. stickers.Select(sticker => new MessageStickerItemResponse
                {
                    Id = Id(sticker.Id),
                    Name = sticker.Name,
                    FormatType = sticker.FormatType,
                }),
            ];

    private static UserResponse User(ulong id, Func<ulong, UserSnapshot?> findUser) =>
        findUser(id) is { } user
            ? UserWire.ToUser(user)
            : throw new InvalidOperationException($"The user {id} of a message does not exist in the state.");

    private static MessageAttachmentResponse ToAttachment(ulong channelId, AttachmentValue attachment)
    {
        var path = AttachmentLinks.PathOf(channelId, attachment);
        return new MessageAttachmentResponse
        {
            Id = Id(attachment.Id),
            FileName = attachment.FileName,
            Size = attachment.Size,
            Url = CdnHost + path,
            ProxyUrl = MediaHost + path,
            ContentType = attachment.ContentType,
            Title = attachment.Title,
            Description = attachment.Description,
        };
    }

    private static MessageEmbedResponse ToEmbed(EmbedValue embed) =>
        new()
        {
            Type = "rich",
            Title = embed.Title,
            Description = embed.Description,
            Url = embed.Url,
            Color = embed.Color,
            Timestamp = embed.Timestamp,
            Footer = embed.Footer is { } footer ? new MessageEmbedFooterResponse { Text = footer.Text, IconUrl = footer.IconUrl } : null,
            Image = embed.Image is { } image ? ToImage(image) : null,
            Thumbnail = embed.Thumbnail is { } thumbnail ? ToImage(thumbnail) : null,
            Author = embed.Author is { } author
                ? new MessageEmbedAuthorResponse
                {
                    Name = author.Name,
                    Url = author.Url,
                    IconUrl = author.IconUrl,
                }
                : null,
            Fields = embed.Fields.IsEmpty
                ? null
                :
                [
                    .. embed.Fields.Select(f => new MessageEmbedFieldResponse
                    {
                        Name = f.Name,
                        Value = f.Value,
                        Inline = f.Inline,
                    }),
                ],
        };

    private static MessageEmbedImageResponse ToImage(EmbedMediaValue media) =>
        new()
        {
            Url = media.Url,
            Width = media.Width,
            Height = media.Height,
        };

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
