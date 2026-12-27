using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Webhooks;

/// <summary>The route parameters of a token-scoped webhook route.</summary>
/// <param name="WebhookId">The <c>webhook_id</c>: the application ID for an interaction.</param>
/// <param name="Token">The <c>webhook_token</c>, an opaque string the state compares (never decoded, never a <c>50035</c>).</param>
/// <param name="MessageId">The <c>message_id</c>, or <see langword="null"/> for <c>@original</c> and for the execute route.</param>
internal sealed record WebhookRoute(ulong WebhookId, string Token, ulong? MessageId);

/// <summary>The validated input of a token-scoped webhook route that carries a message: a followup, or an edit.</summary>
/// <param name="Route">The route parameters.</param>
/// <param name="Message">The message part.</param>
internal sealed record WebhookMessageRequest(WebhookRoute Route, InteractionWebhookMessageInput Message);

/// <summary>
/// Structural validators of the token-scoped webhook routes (ADR 0005, step 3): no state is read, so a malformed body sent with an unknown or
/// expired token is refused with <c>50035</c>, <c>50109</c> or <c>50006</c>, not with <c>50027</c>. The message is read by the shared readers
/// of <see cref="MessageFormReaders"/> (JSON or multipart), with the rules of the message routes: <c>allowed_mentions.parse</c> exclusive with
/// its lists, and the <c>title</c> of an attachment bounded (hypothesis UR-042, as for the callback); and their size limits, <c>40005</c>
/// judged after the route and query parameters but before the body (hypothesis, UR-106).
/// </summary>
/// <remarks>
/// The query parameters of the spec are read by type, then ignored: <c>wait</c> (always true for a followup), <c>thread_id</c> (not
/// supported by followups), <c>with_components</c>. So are <c>username</c>, <c>avatar_url</c>, <c>thread_name</c> and <c>applied_tags</c>
/// of the execute route, whose bounds are not checked (ADR 0007, § 5: ignored rather than refused, hypothesis).
/// </remarks>
internal static class WebhookValidators
{
    private const int MaxContentLength = 2000;

    /// <summary>Validates the route and query of a <c>GET</c> or <c>DELETE</c> on a webhook message.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="WebhookRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateMessageRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        _ = FormValidation.ReadQuerySnowflake(request, "thread_id", errors);
        return errors.IsEmpty ? RestValidation.Valid(route) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Validates <c>POST /webhooks/{webhook_id}/{webhook_token}</c> (<c>IncomingWebhookRequestPartial</c>): a JSON body, or a multipart one with
    /// <c>payload_json</c> and <c>files[n]</c>. A message with nothing to show is refused with <c>50006</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="WebhookMessageRequest"/> payload, <c>40005</c>, <c>50035</c>, <c>50109</c> or <c>50006</c>.</returns>
    public static RestValidation ValidateExecute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        _ = FormValidation.ReadQueryBoolean(request, "wait", errors);
        _ = FormValidation.ReadQuerySnowflake(request, "thread_id", errors);
        _ = FormValidation.ReadQueryBoolean(request, "with_components", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var message = ReadMessage(root, files, creating: true, errors);
            var tts = FormValidation.ReadOptionalBoolean(root, "tts", errors) ?? false;

            // Not supported by an interaction followup (receiving-and-responding.mdx:477): only their type is read, never their bounds, so
            // that a value Discord ignores is not refused (ADR 0007, § 5: ignore rather than refuse). The ordinary webhooks of M4-REST-02 will
            // bound them.
            _ = FormValidation.ReadNullableString(root, "username", errors, out _);
            _ = FormValidation.ReadNullableString(root, "avatar_url", errors, out _);
            _ = FormValidation.ReadNullableString(root, "thread_name", errors, out _);
            _ = FormValidation.ReadSnowflakeArray(root, "applied_tags", 0, int.MaxValue, false, errors);

            if (!errors.IsEmpty)
            {
                return DiscordError.InvalidFormBody(errors);
            }

            if (
                string.IsNullOrEmpty(message.Content)
                && message.Embeds is not { Count: > 0 }
                && message.Attachments.Count == 0
                && !message.HasOtherParts
            )
            {
                return DiscordError.EmptyMessage();
            }

            return RestValidation.Valid(new WebhookMessageRequest(route, message with { Tts = tts, RetainedAttachments = null }));
        }
    }

    /// <summary>
    /// Validates a <c>PATCH</c> on a webhook message (<c>IncomingWebhookUpdateRequestPartial</c>: every field optional and nullable). A
    /// <c>null</c> content or embed list clears it; <c>attachments</c>, when sent, lists the existing attachments to keep, and uploaded files
    /// are appended.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="WebhookMessageRequest"/> payload, <c>40005</c>, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateEdit(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var route = ReadRoute(request, errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        _ = FormValidation.ReadQuerySnowflake(request, "thread_id", errors);
        _ = FormValidation.ReadQueryBoolean(request, "with_components", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!MessageFormReaders.TryReadBody(request.Body, out var document, out var files, out var error))
        {
            return error;
        }

        using (document)
        {
            var message = ReadMessage(document.RootElement, files, creating: false, errors);
            return errors.IsEmpty ? RestValidation.Valid(new WebhookMessageRequest(route, message)) : DiscordError.InvalidFormBody(errors);
        }
    }

    private static WebhookRoute ReadRoute(FakeRestRequest request, FormErrors errors)
    {
        var webhookId = FormValidation.ReadRouteSnowflake(request, "webhook_id", errors);
        ulong? messageId = request.RouteParameters.ContainsKey("message_id")
            ? FormValidation.ReadRouteSnowflake(request, "message_id", errors)
            : null;
        return new WebhookRoute(webhookId, request.RouteParameters["webhook_token"], messageId);
    }

    // The fields both schemas share: content, embeds, allowed_mentions, components, attachments, poll, flags.
    private static InteractionWebhookMessageInput ReadMessage(
        JsonElement root,
        IReadOnlyDictionary<int, MultipartPart> files,
        bool creating,
        FormErrors errors
    )
    {
        var content = FormValidation.ReadNullableString(root, "content", errors, out var changeContent);
        if (content is not null)
        {
            FormValidation.CheckMaxLength(content, "content", MaxContentLength, errors);
        }

        var embeds = EmbedValidation.ReadEmbeds(root, errors, out var embedsPresent);
        var flags = FormValidation.ReadOptionalInteger(root, "flags", int.MinValue, int.MaxValue, errors);
        var allowedMentions = MessageFormReaders.ReadAllowedMentions(root, errors, rejectParseWithList: true);
        var attachments = MessageFormReaders.ReadNewAttachments(root, files, errors, out var retained);

        var hasOtherParts = false;

        // Judged by the structure rules shared with the message routes and the callback (M2-05B), then kept with the message (M2-05): a component
        // interaction is checked against them.
        var mode = ComponentValidation.ModeOf(flags, creating);
        var normalized = ComponentValidation.ReadMessageComponents(root, "components", mode, errors, out var components);
        if (normalized is not null)
        {
            hasOtherParts = components.GetArrayLength() > 0;
        }

        var hasPoll = FormValidation.TryReadObject(root, "poll", errors, out _);
        if (hasPoll)
        {
            hasOtherParts = true;
        }

        // A followup created as Components V2 shows its components only; an edit is judged by the state with the stored message
        // (MessageComponents.CheckEdited, phase 2), after the token and the message have been resolved: nothing is judged here for it.
        if (creating)
        {
            ComponentValidation.CheckLegacyFields(
                errors,
                mode,
                !string.IsNullOrEmpty(content),
                embedsPresent && embeds.Count > 0,
                hasStickers: false,
                hasPoll
            );
        }

        return new InteractionWebhookMessageInput(
            content,
            changeContent,
            Tts: false,
            flags,
            embedsPresent ? embeds : null,
            allowedMentions,
            attachments,
            retained,
            hasOtherParts
        )
        {
            Components = normalized,
        };
    }
}
