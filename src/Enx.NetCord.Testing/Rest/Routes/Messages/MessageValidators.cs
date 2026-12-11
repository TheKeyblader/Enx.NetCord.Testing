using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Messages;

/// <summary>The route parameters of a request on one message.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
internal sealed record MessageRoute(ulong ChannelId, ulong MessageId);

/// <summary>The validated query of <c>GET /channels/{channel_id}/messages</c>; at most one cursor is set.</summary>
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
/// <see cref="FormValidation"/> and <see cref="EmbedValidation"/>; only what is specific to messages stays here.
/// </summary>
internal static class MessageValidators
{
    internal const int DefaultLimit = 50;
    internal const int MaxLimit = 100;
    internal const int MaxContentLength = 2000;
    internal const int MaxNonceLength = 25;
    internal const int MinBulkDelete = 2;
    internal const int MaxBulkDelete = 100;
    internal const int MaxComponents = 40;

    // SUPPRESS_EMBEDS, SUPPRESS_NOTIFICATIONS, IS_VOICE_MESSAGE, IS_COMPONENTS_V2: the bits Discord lets a client set on a new message.
    private const int CreatableFlags = (1 << 2) | (1 << 12) | (1 << 13) | (1 << 15);

    /// <summary>Validates the route of <c>GET /channels/{channel_id}/messages</c> and its query.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="MessageListQuery"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateList(FakeRestRequest request)
    {
        var channel = FormValidation.ValidateRouteSnowflake(request, "channel_id");
        if (channel.IsInvalid)
        {
            return channel;
        }

        var errors = new FormErrors();
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        var around = FormValidation.ReadQuerySnowflake(request, "around", errors);
        var before = FormValidation.ReadQuerySnowflake(request, "before", errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        // The cursors are documented as mutually exclusive without saying what happens otherwise: the first of around, before, after
        // wins (hypothesis, docs/parity/rest.md).
        return RestValidation.Valid(new MessageListQuery(
            (ulong)channel.Payload!,
            limit ?? DefaultLimit,
            around is null ? before : null,
            around is null && before is null ? after : null,
            around));
    }

    /// <summary>Validates the <c>channel_id</c> and <c>message_id</c> of a route.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="MessageRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateMessageRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var channelId = FormValidation.ReadRouteSnowflake(request, "channel_id", errors);
        var messageId = FormValidation.ReadRouteSnowflake(request, "message_id", errors);
        return errors.IsEmpty
            ? RestValidation.Valid(new MessageRoute(channelId, messageId))
            : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>Validates <c>POST /channels/{channel_id}/messages</c>: a JSON body, or a multipart one with <c>payload_json</c> and <c>files[n]</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateMessageInput"/> payload with a zero author (the handler sets the caller), <c>50035</c>, <c>50109</c> or <c>50006</c>.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        var channel = FormValidation.ValidateRouteSnowflake(request, "channel_id");
        if (channel.IsInvalid)
        {
            return channel;
        }

        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var content = FormValidation.ReadNullableString(root, "content", errors, out _);
            if (content is not null)
            {
                FormValidation.CheckMaxLength(content, "content", MaxContentLength, errors);
            }

            var tts = FormValidation.ReadOptionalBoolean(root, "tts", errors) ?? false;
            var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors) ?? 0;
            var (nonce, enforceNonce) = ReadNonce(root, errors);
            var embeds = EmbedValidation.ReadEmbeds(root, errors, out _);
            var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, errors, rejectParseWithList: true);
            var reference = ReadReference(root, errors);
            var attachments = MessageFormReaders.ReadNewAttachments(root, files, errors, out _);
            var stickerIds = FormValidation.ReadSnowflakeArray(root, "sticker_ids", 0, 3, false, errors);
            var components = ReadComponents(root, errors);
            var hasOtherParts = stickerIds is { Count: > 0 } || MessageComponents.HasAny(components) || HasValue(root, "poll");

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            // Stickers, polls and shared themes are accepted but not modeled; they only keep a message from being empty. The components are
            // kept (normalized), a message the route creates always knows its own: none when absent.
            var isEmpty = string.IsNullOrEmpty(content) && embeds.Count == 0 && attachments.Count == 0 && !hasOtherParts;
            if (isEmpty)
            {
                return DiscordError.EmptyMessage();
            }

            return RestValidation.Valid(new CreateMessageInput(
                (ulong)channel.Payload!,
                0,
                content ?? string.Empty,
                Tts: tts,
                Flags: flags & CreatableFlags,
                Embeds: embeds,
                Attachments: attachments,
                AllowedMentions: allowedMentions,
                Reference: reference,
                Nonce: nonce,
                EnforceNonce: enforceNonce,
                Components: components ?? MessageComponents.Empty));
        }
    }

    /// <summary>
    /// Validates <c>PATCH /channels/{channel_id}/messages/{message_id}</c> (<c>MessageEditRequestPartial</c>: every field is optional and nullable).
    /// A <c>null</c> content or embed list clears it. When <c>attachments</c> is sent it lists what to keep: an ID that is not the index of an
    /// uploaded file is an existing attachment to retain, and uploaded files are appended.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>An <see cref="EditMessageInput"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateEdit(FakeRestRequest request)
    {
        var route = ValidateMessageRoute(request);
        if (route.IsInvalid)
        {
            return route;
        }

        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var errors = new FormErrors();

            var content = FormValidation.ReadNullableString(root, "content", errors, out var changeContent);
            if (content is not null)
            {
                FormValidation.CheckMaxLength(content, "content", MaxContentLength, errors);
            }

            var embeds = EmbedValidation.ReadEmbeds(root, errors, out var embedsPresent);
            var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors);
            var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, errors, rejectParseWithList: true);
            var newAttachments = MessageFormReaders.ReadNewAttachments(root, files, errors, out var retained);
            _ = FormValidation.ReadSnowflakeArray(root, "sticker_ids", 0, 1521, false, errors);

            // Absent leaves the components unchanged; null or an empty array clears them (hypothesis, as for the embeds).
            var components = ReadComponents(root, errors);
            if (components is null && root.TryGetProperty("components", out var sent) && sent.ValueKind == JsonValueKind.Null)
            {
                components = MessageComponents.Empty;
            }

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            var target = (MessageRoute)route.Payload!;
            return RestValidation.Valid(new EditMessageInput(
                target.ChannelId,
                target.MessageId,
                ChangeContent: changeContent,
                Content: content,
                Embeds: embedsPresent ? embeds : null,
                Flags: flags,
                AllowedMentions: allowedMentions,
                RetainedAttachmentIds: retained,
                NewAttachments: newAttachments,
                Components: components));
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
        var channel = FormValidation.ValidateRouteSnowflake(request, "channel_id");
        if (channel.IsInvalid)
        {
            return channel;
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var ids = FormValidation.ReadSnowflakeArray(document.RootElement, "messages", MinBulkDelete, MaxBulkDelete, true, errors);
            if (ids is null && errors.IsEmpty)
            {
                // Absent or null: the field is required.
                FormValidation.AddRequired(errors, "messages");
            }

            return errors.IsEmpty && ids is not null
                ? RestValidation.Valid(new BulkDeleteRequest((ulong)channel.Payload!, ids))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    // The components array of a message body, normalized as Discord answers it (MessageComponents), or null when absent or null. Their
    // structure is not checked (rows, nesting, limits: M2-05B), only that the field is an array of at most 40 items.
    private static JsonElement? ReadComponents(JsonElement root, FormErrors errors)
    {
        if (!FormValidation.TryReadArray(root, "components", errors, out var components))
        {
            return null;
        }

        FormValidation.CheckMaxCount(components.GetArrayLength(), "components", MaxComponents, errors);
        return MessageComponents.Normalize(components);
    }

    private static bool HasValue(JsonElement root, string name)
        => root.TryGetProperty(name, out var element)
            && (element.ValueKind == JsonValueKind.Array ? element.GetArrayLength() > 0 : element.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));

    private static (string? Nonce, bool Enforce) ReadNonce(JsonElement root, FormErrors errors)
    {
        var enforce = FormValidation.ReadOptionalBoolean(root, "enforce_nonce", errors) ?? false;
        if (!root.TryGetProperty("nonce", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return (null, enforce);
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                var text = element.GetString()!;
                FormValidation.CheckMaxLength(text, "nonce", MaxNonceLength, errors);
                return (text, enforce);

            case JsonValueKind.Number when element.TryGetInt64(out var number):
                return (number.ToString(CultureInfo.InvariantCulture), enforce);

            default:
                errors.Add("nonce", "NUMBER_TYPE_COERCE", $"Value \"{element.GetRawText()}\" is not int64.");
                return (null, enforce);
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
        if (reference.TryGetProperty("channel_id", out var channelElement) && channelElement.ValueKind != JsonValueKind.Null
            && FormValidation.TryReadSnowflake(channelElement, "channel_id", scope, out var parsedChannel))
        {
            channelId = parsedChannel;
        }

        if (reference.TryGetProperty("guild_id", out var guildElement) && guildElement.ValueKind != JsonValueKind.Null)
        {
            FormValidation.TryReadSnowflake(guildElement, "guild_id", scope, out _);
        }

        var failIfNotExists = FormValidation.ReadOptionalBoolean(reference, "fail_if_not_exists", scope) ?? true;

        // Only the default reference (a reply) is modeled; a forward needs message snapshots.
        var type = FormValidation.ReadOptionalInteger(reference, "type", int.MinValue, int.MaxValue, scope);
        if (type is { } value and not 0)
        {
            FormValidation.AddChoices(scope, "type", [0]);
        }

        return scope.IsEmpty ? new MessageReferenceInput(messageId, channelId, failIfNotExists) : null;
    }
}
