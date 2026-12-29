using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Messages;

/// <summary>The route parameters of a request on one message.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
internal sealed record MessageRoute(ulong ChannelId, ulong MessageId);

/// <summary>The validated query of <c>GET /channels/{channel_id}/messages</c>; at most one cursor is set (around, else after, else before).</summary>
/// <param name="Limit">The number of messages, 1 to 100 (default 50).</param>
/// <param name="Before">The exclusive upper bound, or <see langword="null"/>.</param>
/// <param name="After">The exclusive lower bound, or <see langword="null"/>.</param>
/// <param name="Around">The center, or <see langword="null"/>.</param>
internal sealed record MessageWindow(int Limit, ulong? Before, ulong? After, ulong? Around);

/// <summary>The validated route and query of <c>GET /channels/{channel_id}/messages</c> (see <see cref="MessageWindow"/>).</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="Limit">The number of messages, 1 to 100 (default 50).</param>
/// <param name="Before">The exclusive upper bound, or <see langword="null"/>.</param>
/// <param name="After">The exclusive lower bound, or <see langword="null"/>.</param>
/// <param name="Around">The center, or <see langword="null"/>.</param>
internal sealed record MessageListQuery(ulong ChannelId, int Limit, ulong? Before, ulong? After, ulong? Around);

/// <summary>The validated body of <c>POST /channels/{channel_id}/messages/bulk-delete</c>.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageIds">The 2 to 100 distinct IDs.</param>
internal sealed record BulkDeleteRequest(ulong ChannelId, IReadOnlyList<ulong> MessageIds);

/// <summary>
/// Structural validators of the message routes (ADR 0005, step 3): no state is read. The generic parts live in
/// <see cref="FormValidation"/> and <see cref="EmbedValidation"/>; only what is specific to messages stays here. The routes declare a scope,
/// so the pipeline has parsed their IDs and query and resolved their channel before these run (amendments 05C and 05I): a body sent to an
/// unknown or unreachable channel is never read.
/// </summary>
internal static class MessageValidators
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 100;
    internal const int MaxContentLength = 2000;
    internal const int MaxNonceLength = 25;
    internal const int MinBulkDelete = 2;
    internal const int MaxBulkDelete = 100;

    // SUPPRESS_EMBEDS, SUPPRESS_NOTIFICATIONS, IS_VOICE_MESSAGE, IS_COMPONENTS_V2: the bits Discord lets a client set on a new message.
    private const int CreatableFlags = (1 << 2) | (1 << 12) | (1 << 13) | (1 << 15);

    // The first message of a forum post cannot be a voice message (channel.mdx, "Forum and Media Thread Message Params").
    private const int CreatablePostFlags = CreatableFlags & ~(1 << 13);

    /// <summary>Assembles the request of <c>GET /channels/{channel_id}/messages</c> from its channel and the query <see cref="ReadWindow"/> parsed.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="MessageListQuery"/> payload.</returns>
    public static RestValidation ValidateList(FakeRestRequest request)
    {
        var window = request.GetQueryPayload<MessageWindow>();
        return RestValidation.Valid(new MessageListQuery(request.Scope.Id, window.Limit, window.Before, window.After, window.Around));
    }

    /// <summary>Reads the query of <c>GET /channels/{channel_id}/messages</c>, judged before the channel (observed, UR-011).</summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>A <see cref="MessageWindow"/>.</returns>
    public static object ReadWindow(FakeRestRequest request, FormErrors errors)
    {
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        var around = FormValidation.ReadQuerySnowflake(request, "around", errors);
        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);

        // The cursors are documented as mutually exclusive; Discord accepts several. Observed (UR-011, step 7.i, a probe that does not tell
        // "after alone" from every reading): after wins over before. That around wins over both is a hypothesis.
        return new MessageWindow(
            limit ?? DefaultLimit,
            around is null && after is null ? before : null,
            around is null ? after : null,
            around
        );
    }

    /// <summary>Assembles the route of a request on one message.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="MessageRoute"/> payload.</returns>
    public static RestValidation ValidateMessageRoute(FakeRestRequest request) => RestValidation.Valid(ReadMessageRoute(request));

    /// <summary>Validates <c>POST /channels/{channel_id}/messages</c>: a JSON body, or a multipart one with <c>payload_json</c> and <c>files[n]</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateMessageInput"/> payload with a zero author (the handler sets the caller), <c>50035</c>, <c>50109</c> or <c>50006</c>.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var (message, isEmpty) = ReadNewMessage(document.RootElement, request.Scope.Id, files, errors, ofPost: false);

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            return isEmpty ? DiscordError.EmptyMessage() : RestValidation.Valid(message);
        }
    }

    /// <summary>
    /// Reads a new message: the body of <c>POST /channels/{channel_id}/messages</c>, or the <c>message</c> object of a forum post
    /// (<c>ForumAndMediaThreadMessageParams</c>), which has neither <c>tts</c>, nor <c>nonce</c>, nor <c>message_reference</c>, and takes the
    /// flags <c>SUPPRESS_EMBEDS</c>, <c>SUPPRESS_NOTIFICATIONS</c> and <c>IS_COMPONENTS_V2</c> only.
    /// </summary>
    /// <param name="root">The message object.</param>
    /// <param name="channelId">The channel of the request.</param>
    /// <param name="files">The uploaded parts by index.</param>
    /// <param name="errors">The collector, scoped to the object.</param>
    /// <param name="ofPost">Whether the object is the first message of a forum post.</param>
    /// <returns>The message with a zero author, and whether it has nothing to show, which is <c>50006</c> once the form is valid.</returns>
    internal static (CreateMessageInput Message, bool IsEmpty) ReadNewMessage(
        JsonElement root,
        ulong channelId,
        IReadOnlyDictionary<int, MultipartPart> files,
        FormErrors errors,
        bool ofPost
    )
    {
        var content = MessageFormReaders.ReadContent(root, errors, out _);
        if (content is not null)
        {
            FormValidation.CheckMaxLength(content, "content", MaxContentLength, errors);
        }

        var tts = !ofPost && (FormValidation.ReadOptionalBoolean(root, "tts", errors) ?? false);
        var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors) ?? 0;
        var (nonce, numericNonce, enforceNonce) = ofPost ? default : ReadNonce(root, errors);
        var embeds = EmbedValidation.ReadEmbeds(root, errors, out _);
        var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, errors, rejectParseWithList: true);
        var reference = ofPost ? null : ReadReference(root, errors);
        var attachments = MessageFormReaders.ReadNewAttachments(root, files, errors, out _);
        var stickerIds = FormValidation.ReadSnowflakeArray(root, "sticker_ids", 0, FakeDiscordState.MaxMessageStickers, false, errors);
        var mode = ComponentValidation.ModeOf(flags, creating: true);
        var components = ComponentValidation.ReadMessageComponents(root, "components", mode, errors, out _);
        var poll = PollValidation.ReadPoll(root, errors);
        var hasOtherParts = stickerIds is { Count: > 0 } || MessageComponents.HasAny(components) || poll is not null;

        // A Components V2 message shows its components only: content, embeds, stickers and a poll are refused (message.mdx, Create Message).
        // shared_client_theme is refused with the others ("Providing content, embeds, sticker_ids, poll, or shared_client_theme will fail"); the
        // theme itself is read by nothing else, so only its presence is judged.
        var hasSharedTheme = root.TryGetProperty("shared_client_theme", out var theme) && theme.ValueKind == JsonValueKind.Object;
        ComponentValidation.CheckLegacyFields(
            errors,
            mode,
            !string.IsNullOrEmpty(content),
            embeds.Count > 0,
            stickerIds is { Count: > 0 },
            poll is not null,
            hasSharedTheme
        );

        // Shared themes are accepted but not modeled. The stickers (judged by the state), the components and the poll are kept (the
        // components normalized: a message the route creates always knows its own, none when absent). A forward is never empty: its
        // snapshot is its content ("When forwarding a message, only message_reference is required").
        var isEmpty =
            string.IsNullOrEmpty(content)
            && embeds.Count == 0
            && attachments.Count == 0
            && !hasOtherParts
            && reference is not { Type: FakeDiscordState.ForwardReferenceType };
        var message = new CreateMessageInput(
            channelId,
            0,
            content ?? string.Empty,
            Tts: tts,
            Flags: flags & (ofPost ? CreatablePostFlags : CreatableFlags),
            Embeds: embeds,
            Attachments: attachments,
            AllowedMentions: allowedMentions,
            Reference: reference,
            Nonce: nonce,
            EnforceNonce: enforceNonce,
            Components: components ?? MessageComponents.Empty,
            Poll: poll,
            NumericNonce: numericNonce,
            StickerIds: stickerIds
        );
        return (message, isEmpty);
    }

    /// <summary>
    /// Validates <c>PATCH /channels/{channel_id}/messages/{message_id}</c> (<c>MessageEditRequestPartial</c>: every field is optional and nullable).
    /// A <c>null</c> content or embed list clears it. When <c>attachments</c> is sent it lists what to keep: an ID that is not the index of an
    /// uploaded file is an existing attachment to retain (the state refuses one the message does not have), and uploaded files are appended.
    /// An empty or <c>null</c> <c>sticker_ids</c> removes the stickers (<c>message.mdx</c>, Edit Message: reset to <c>[]</c>); the parameters of
    /// the endpoint have no <c>sticker_ids</c> to add or replace any, so the state refuses a non-empty list that is not the message's (50080).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="EditMessageInput"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateEdit(FakeRestRequest request)
    {
        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var content = MessageFormReaders.ReadContent(root, errors, out var changeContent);
            if (content is not null)
            {
                FormValidation.CheckMaxLength(content, "content", MaxContentLength, errors);
            }

            var embeds = EmbedValidation.ReadEmbeds(root, errors, out var embedsPresent);
            var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors);
            var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, errors, rejectParseWithList: true);
            var newAttachments = MessageFormReaders.ReadNewAttachments(root, files, errors, out var retained);
            var stickerIds = FormValidation.ReadSnowflakeArray(root, "sticker_ids", 0, 1521, false, errors);

            // Absent leaves the components unchanged; null or an empty array clears them (hypothesis, as for the embeds).
            var mode = ComponentValidation.ModeOf(flags, creating: false);
            var components = ComponentValidation.ReadMessageComponents(root, "components", mode, errors, out _);

            // Content, embeds, stickers and the poll the message already has are judged by the state with the stored message
            // (MessageComponents.CheckEdited). The stickers a request sends are never stored, so one that sets the flag and sends some is
            // refused here.
            ComponentValidation.CheckLegacyFields(
                errors,
                mode,
                hasContent: false,
                hasEmbeds: false,
                hasStickers: stickerIds is { Count: > 0 },
                hasPoll: false
            );
            if (components is null && root.TryGetProperty("components", out var sent) && sent.ValueKind == JsonValueKind.Null)
            {
                components = MessageComponents.Empty;
            }

            if (
                stickerIds is null
                && root.TryGetProperty("sticker_ids", out var sentStickers)
                && sentStickers.ValueKind == JsonValueKind.Null
            )
            {
                stickerIds = [];
            }

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            var target = ReadMessageRoute(request);
            return RestValidation.Valid(
                new EditMessageInput(
                    target.ChannelId,
                    target.MessageId,
                    ChangeContent: changeContent,
                    Content: content,
                    Embeds: embedsPresent ? embeds : null,
                    Flags: flags,
                    AllowedMentions: allowedMentions,
                    RetainedAttachments: retained,
                    NewAttachments: newAttachments,
                    Components: components,
                    StickerIds: stickerIds
                )
            );
        }
    }

    /// <summary>
    /// Validates <c>POST /channels/{channel_id}/messages/bulk-delete</c>: <c>messages</c> is required and holds 2 to 100 distinct snowflakes.
    /// Message IDs that do not exist still count, as Discord documents.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="BulkDeleteRequest"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateBulkDelete(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var ids = FormValidation.ReadSnowflakeArray(
                document.RootElement,
                "messages",
                MinBulkDelete,
                MaxBulkDelete,
                unique: false,
                errors
            );
            if (ids is null && errors.IsEmpty)
            {
                // Absent or null: the field is required.
                FormValidation.AddRequired(errors, "messages");
            }

            // Observed on Discord (UR-011, step 2.a): the bulk delete reads a set and names the repeated entry, not the array. Every
            // repetition is named (extrapolated: only one duplicate was observed).
            var distinct = new HashSet<ulong>();
            for (var index = 0; index < (ids?.Count ?? 0); index++)
            {
                if (!distinct.Add(ids![index]))
                {
                    errors.Add(
                        $"messages.{index.ToString(CultureInfo.InvariantCulture)}",
                        "SET_TYPE_ALREADY_CONTAINS_VALUE",
                        "The set already contains this value"
                    );
                }
            }

            return errors.IsEmpty && ids is not null
                ? RestValidation.Valid(new BulkDeleteRequest(request.Scope.Id, ids))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    private static MessageRoute ReadMessageRoute(FakeRestRequest request) => new(request.Scope.Id, request.GetRouteId("message_id"));

    // The nonce keeps the JSON type it was sent with: Discord gives a number back as a number (UR-011, step 8).
    private static (string? Nonce, bool Numeric, bool Enforce) ReadNonce(JsonElement root, FormErrors errors)
    {
        var enforce = FormValidation.ReadOptionalBoolean(root, "enforce_nonce", errors) ?? false;
        if (!root.TryGetProperty("nonce", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return (null, false, enforce);
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString()!;
                FormValidation.CheckMaxLength(text, "nonce", MaxNonceLength, errors);
                return (text, false, enforce);

            case JsonValueKind.Number when element.TryGetInt64(out var number):
                return (number.ToString(CultureInfo.InvariantCulture), true, enforce);

            default:
                errors.Add("nonce", "NUMBER_TYPE_COERCE", $"Value \"{element.GetRawText()}\" is not int64.");
                return (null, false, enforce);
        }
    }

    private static MessageReferenceInput? ReadReference(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadObject(root, "message_reference", errors, out var reference))
        {
            return null;
        }

        var scope = errors.Scope("message_reference");
        ulong messageId = 0;
        if (!reference.TryGetProperty("message_id", out var messageElement) || messageElement.ValueKind == JsonValueKind.Null)
        {
            FormValidation.AddRequired(scope, "message_id");
        }
        else
        {
            FormValidation.TryReadSnowflake(messageElement, "message_id", scope, out messageId);
        }

        ulong? channelId = null;
        if (
            reference.TryGetProperty("channel_id", out var channelElement)
            && channelElement.ValueKind != JsonValueKind.Null
            && FormValidation.TryReadSnowflake(channelElement, "channel_id", scope, out var parsedChannel)
        )
        {
            channelId = parsedChannel;
        }

        if (reference.TryGetProperty("guild_id", out var guildElement) && guildElement.ValueKind != JsonValueKind.Null)
        {
            FormValidation.TryReadSnowflake(guildElement, "guild_id", scope, out _);
        }

        var failIfNotExists = FormValidation.ReadOptionalBoolean(reference, "fail_if_not_exists", scope) ?? true;

        // 0 is a reply (DEFAULT), 1 a forward (FORWARD, message.mdx: the spec's MessageReferenceType lists only DEFAULT). An unset type is a reply.
        var type = FormValidation.ReadOptionalInteger(reference, "type", int.MinValue, int.MaxValue, scope);
        if (type is { } value and not (0 or FakeDiscordState.ForwardReferenceType))
        {
            FormValidation.AddChoices(scope, "type", [0, FakeDiscordState.ForwardReferenceType]);
        }

        // A forward names its source channel: "Required fields: type, message_id, channel_id".
        if (
            type == FakeDiscordState.ForwardReferenceType
            && (!reference.TryGetProperty("channel_id", out var sentChannel) || sentChannel.ValueKind == JsonValueKind.Null)
        )
        {
            FormValidation.AddRequired(scope, "channel_id");
        }

        return scope.IsEmpty ? new MessageReferenceInput(messageId, channelId, failIfNotExists, type ?? 0) : null;
    }
}
