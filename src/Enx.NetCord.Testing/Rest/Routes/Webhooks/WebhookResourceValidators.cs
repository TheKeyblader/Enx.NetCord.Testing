using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Webhooks;

/// <summary>The route parameters of a change of a webhook.</summary>
/// <param name="WebhookId">The <c>webhook_id</c>.</param>
/// <param name="Token">The <c>webhook_token</c>, or <see langword="null"/> on the route of the bot.</param>
/// <param name="Change">The change.</param>
internal sealed record ModifyWebhookRequest(ulong WebhookId, string? Token, ModifyWebhookInput Change);

/// <summary>
/// Structural validators of the webhook resource (M4-REST-02; ADR 0005, step 3): no state is read. The channel and guild routes declare a
/// scope, so their channel or guild is resolved by the pipeline.
/// </summary>
/// <remarks>
/// A name (of a webhook, or the <c>username</c> of a message) is 1 to 80 characters and contains neither <c>clyde</c> nor <c>discord</c>,
/// whatever the case (<c>webhook.mdx</c>, Create Webhook); the code and message of that refusal are hypotheses. The other nickname rules of
/// Discord are not checked.
/// </remarks>
internal static class WebhookResourceValidators
{
    private const int MaxNameLength = 80;
    private const int MaxAvatarUrlLength = 2048;
    private const int MaxThreadNameLength = 100;

    private static readonly string[] ForbiddenNameParts = ["clyde", "discord"];

    /// <summary>
    /// Validates <c>POST /channels/{channel_id}/webhooks</c>: <c>name</c> (required) and <c>avatar</c> (image data or <see langword="null"/>).
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="CreateWebhookInput"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateCreate(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            string? name = null;
            if (!root.TryGetProperty("name", out var element) || element.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(errors, "name");
            }
            else
            {
                name = ReadName(root, "name", errors);
            }

            var avatar = GuildValidators.ReadImage(root, "avatar", errors);
            return errors.IsEmpty
                ? RestValidation.Valid(new CreateWebhookInput(request.Scope.Id, request.Caller.UserId, name!, avatar.Value))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>Validates <c>POST /channels/{channel_id}/followers</c>: <c>webhook_channel_id</c> (required).</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="FollowChannelInput"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateFollow(FakeRestRequest request)
    {
        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var errors = new FormErrors();
            var root = document.RootElement;
            ulong target = 0;
            if (!root.TryGetProperty("webhook_channel_id", out var element) || element.ValueKind == JsonValueKind.Null)
            {
                FormValidation.AddRequired(errors, "webhook_channel_id");
            }
            else
            {
                FormValidation.TryReadSnowflake(element, "webhook_channel_id", errors, out target);
            }

            return errors.IsEmpty
                ? RestValidation.Valid(new FollowChannelInput(request.Scope.Id, target, request.Caller.UserId))
                : DiscordError.InvalidFormBody(errors);
        }
    }

    /// <summary>Validates <c>PATCH /webhooks/{webhook_id}</c>: <c>name</c>, <c>avatar</c> and <c>channel_id</c>, all optional.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ModifyWebhookRequest"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateModify(FakeRestRequest request) => ValidateChange(request, withToken: false);

    /// <summary>Validates <c>PATCH /webhooks/{webhook_id}/{webhook_token}</c>: <c>name</c> and <c>avatar</c>; <c>channel_id</c> is ignored.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="ModifyWebhookRequest"/> payload, <c>50035</c> or <c>50109</c>.</returns>
    public static RestValidation ValidateModifyWithToken(FakeRestRequest request) => ValidateChange(request, withToken: true);

    /// <summary>Validates <c>GET</c> and <c>DELETE /webhooks/{webhook_id}</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The webhook ID as payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateWebhookId(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var webhookId = FormValidation.ReadRouteSnowflake(request, "webhook_id", errors);
        return errors.IsEmpty ? RestValidation.Valid(webhookId) : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>Validates <c>GET</c> and <c>DELETE /webhooks/{webhook_id}/{webhook_token}</c>; the token is any string.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="WebhookRoute"/> payload, or <c>50035</c>.</returns>
    public static RestValidation ValidateTokenRoute(FakeRestRequest request)
    {
        var errors = new FormErrors();
        var webhookId = FormValidation.ReadRouteSnowflake(request, "webhook_id", errors);
        return errors.IsEmpty
            ? RestValidation.Valid(new WebhookRoute(webhookId, request.RouteParameters["webhook_token"], null))
            : DiscordError.InvalidFormBody(errors);
    }

    /// <summary>
    /// Reads the fields of <c>Execute Webhook</c> an incoming webhook adds to the message: <c>username</c>, <c>avatar_url</c>,
    /// <c>thread_name</c> and <c>applied_tags</c> (5 IDs at most; ignored without a <c>thread_name</c>, hypothesis).
    /// </summary>
    /// <param name="root">The message object.</param>
    /// <param name="message">The message part already read.</param>
    /// <param name="threadId">The <c>thread_id</c> of the query.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>The execution.</returns>
    public static ExecuteWebhookInput ReadExecution(
        JsonElement root,
        InteractionWebhookMessageInput message,
        ulong? threadId,
        FormErrors errors
    )
    {
        var username = FormValidation.ReadNullableString(root, "username", errors, out _);
        if (username is not null)
        {
            CheckName(username, "username", errors);
        }

        var avatarUrl = FormValidation.ReadNullableString(root, "avatar_url", errors, out _);
        string? avatarHash = null;
        if (!string.IsNullOrEmpty(avatarUrl) && FormValidation.CheckMaxLength(avatarUrl, "avatar_url", MaxAvatarUrlLength, errors))
        {
            if (
                Uri.TryCreate(avatarUrl, UriKind.Absolute, out var url)
                && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            )
            {
                avatarHash = WebhookWire.AvatarHashOfUrl(avatarUrl);
            }
            else
            {
                errors.Add("avatar_url", "URL_TYPE_INVALID_URL", "Not a well formed URL.");
            }
        }

        var threadName = FormValidation.ReadNullableString(root, "thread_name", errors, out _);
        if (threadName is not null)
        {
            FormValidation.CheckLength(threadName, "thread_name", 1, MaxThreadNameLength, errors);
        }

        var tags = FormValidation.ReadSnowflakeArray(root, "applied_tags", 0, FakeDiscordState.MaxAppliedTags, false, errors);
        return new ExecuteWebhookInput(message, username, avatarHash, threadName, threadId, EquatableArray<ulong>.From(tags ?? []));
    }

    private static RestValidation ValidateChange(FakeRestRequest request, bool withToken)
    {
        var errors = new FormErrors();
        var webhookId = FormValidation.ReadRouteSnowflake(request, "webhook_id", errors);
        if (!errors.IsEmpty)
        {
            return DiscordError.InvalidFormBody(errors);
        }

        if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
        {
            return error;
        }

        using (document)
        {
            var root = document.RootElement;
            var name = root.TryGetProperty("name", out _) ? ReadName(root, "name", errors) : null;
            var avatar = GuildValidators.ReadImage(root, "avatar", errors);
            ulong? channelId = null;
            // channel_id is nullable in the spec: null moves nothing, as when it is absent.
            if (!withToken && root.TryGetProperty("channel_id", out var channel) && channel.ValueKind != JsonValueKind.Null)
            {
                channelId = FormValidation.TryReadSnowflake(channel, "channel_id", errors, out var id) ? id : null;
            }

            return errors.IsEmpty
                ? RestValidation.Valid(
                    new ModifyWebhookRequest(
                        webhookId,
                        withToken ? request.RouteParameters["webhook_token"] : null,
                        new ModifyWebhookInput(name, avatar.IsSet, avatar.Value, channelId)
                    )
                )
                : DiscordError.InvalidFormBody(errors);
        }
    }

    // A name that is sent: a string (null is a bad type), within its length and without the forbidden words.
    private static string? ReadName(JsonElement root, string name, FormErrors errors)
    {
        var value = FormValidation.ReadOptionalString(root, name, errors);
        if (value is not null)
        {
            CheckName(value, name, errors);
        }

        return value;
    }

    private static void CheckName(string value, string path, FormErrors errors)
    {
        if (!FormValidation.CheckLength(value, path, 1, MaxNameLength, errors))
        {
            return;
        }

        foreach (var part in ForbiddenNameParts)
        {
            if (value.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(path, "USERNAME_INVALID_CONTAINS", $"Username cannot contain \"{part}\"");
                return;
            }
        }
    }
}
