using System.Collections.Immutable;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Webhooks;

/// <summary>
/// The handlers of the webhook resource (M4-REST-02): <c>/channels/{channel_id}/webhooks</c>, <c>/guilds/{guild_id}/webhooks</c>,
/// <c>/webhooks/{webhook_id}</c> with the bot token and <c>/webhooks/{webhook_id}/{webhook_token}</c> without any; and
/// <c>/channels/{channel_id}/followers</c>, which creates a follower webhook (M4-REST-02C).
/// </summary>
/// <remarks>
/// The routes of the bot go through the state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B): under a channel or a
/// guild they resolve it, access included (amendments 05C and 05I of ADR 0005), and <c>/webhooks/{webhook_id}</c> needs the bot to be a
/// member of the guild of the webhook. The routes of the token take no <see cref="StateCaller"/> and omit <c>user</c>. The state publishes
/// <see cref="WebhooksUpdated"/>. The routes of the bot take <c>MANAGE_WEBHOOKS</c>, except the read of one webhook, which the application
/// that owns it is excused from (<c>webhook.mdx</c>): the incoming webhooks of the fake are its own, the followers are nobody's. Following
/// takes it in the target channel, not in the channel of the route (<c>channel.mdx</c>). An application ID has no webhook resource here,
/// so these routes answer it <c>10015</c>, an interaction token included (hypothesis).
/// </remarks>
internal static class WebhookResourceRoutes
{
    private const string IdTemplate = "/webhooks/{webhook_id}";
    private const string TokenTemplate = "/webhooks/{webhook_id}/{webhook_token}";

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /channels/{channel_id}/webhooks",
            ListChannelWebhooks,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageWebhooks)
        ),
        RouteBinding.Of(
            "POST /channels/{channel_id}/webhooks",
            CreateWebhook,
            WebhookResourceValidators.ValidateCreate,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageWebhooks)
        ),
        // The route's channel is the followed one: the permission is that of the target channel, judged by the operation.
        RouteBinding.Of(
            "POST /channels/{channel_id}/followers",
            FollowChannel,
            WebhookResourceValidators.ValidateFollow,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "GET /guilds/{guild_id}/webhooks",
            ListGuildWebhooks,
            scope: RouteScope.Guild(
                GuildAccessProfile.Denied,
                RouteScopeOrder.AfterValidation,
                permissions: RoutePermissions.ManageWebhooks
            )
        ),
        RouteBinding.Of("GET " + IdTemplate, GetWebhook, WebhookResourceValidators.ValidateWebhookId),
        RouteBinding.Of("PATCH " + IdTemplate, ModifyWebhook, WebhookResourceValidators.ValidateModify),
        RouteBinding.Of("DELETE " + IdTemplate, DeleteWebhook, WebhookResourceValidators.ValidateWebhookId),
        RouteBinding.Of("GET " + TokenTemplate, GetWebhookByToken, WebhookResourceValidators.ValidateTokenRoute),
        RouteBinding.Of("PATCH " + TokenTemplate, ModifyWebhookByToken, WebhookResourceValidators.ValidateModifyWithToken),
        RouteBinding.Of("DELETE " + TokenTemplate, DeleteWebhookByToken, WebhookResourceValidators.ValidateTokenRoute),
    ];

    private static RestResult ListChannelWebhooks(FakeRestRequest request) =>
        RenderList(request.State.ListChannelWebhooks(StateCaller.Bot, request.Scope.Id));

    private static RestResult ListGuildWebhooks(FakeRestRequest request) =>
        RenderList(request.State.ListGuildWebhooks(StateCaller.Bot, request.Scope.Id));

    private static RestResult CreateWebhook(FakeRestRequest request) =>
        Render(request.State.CreateWebhook(StateCaller.Bot, request.GetPayload<CreateWebhookInput>()), withUser: true);

    private static RestResult FollowChannel(FakeRestRequest request)
    {
        var result = request.State.FollowChannel(StateCaller.Bot, request.GetPayload<FollowChannelInput>());
        return result.TryGetValue(out var details)
            ? RestResult.Ok(WebhookWire.ToFollowedChannel(details), FakeDiscordJsonContext.Default.FollowedChannelResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetWebhook(FakeRestRequest request) =>
        Render(request.State.GetWebhook(StateCaller.Bot, request.GetPayload<ulong>()), withUser: true);

    private static RestResult ModifyWebhook(FakeRestRequest request)
    {
        var payload = request.GetPayload<ModifyWebhookRequest>();
        return Render(request.State.ModifyWebhook(StateCaller.Bot, payload.WebhookId, payload.Change), withUser: true);
    }

    private static RestResult DeleteWebhook(FakeRestRequest request)
    {
        var result = request.State.DeleteWebhook(StateCaller.Bot, request.GetPayload<ulong>());
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetWebhookByToken(FakeRestRequest request)
    {
        var route = request.GetPayload<WebhookRoute>();
        return Render(request.State.GetWebhookByToken(route.WebhookId, route.Token), withUser: false);
    }

    private static RestResult ModifyWebhookByToken(FakeRestRequest request)
    {
        var payload = request.GetPayload<ModifyWebhookRequest>();
        return Render(request.State.ModifyWebhookByToken(payload.WebhookId, payload.Token!, payload.Change), withUser: false);
    }

    private static RestResult DeleteWebhookByToken(FakeRestRequest request)
    {
        var route = request.GetPayload<WebhookRoute>();
        var result = request.State.DeleteWebhookByToken(route.WebhookId, route.Token);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(StateResult<WebhookDetails> result, bool withUser) =>
        result.TryGetValue(out var details)
            ? RestResult.Ok(WebhookWire.ToWebhook(details, withUser), FakeDiscordJsonContext.Default.WebhookResponse)
            : DiscordError.FromStateFailure(result.Failure);

    private static RestResult RenderList(StateResult<ImmutableArray<WebhookDetails>> result) =>
        result.TryGetValue(out var webhooks)
            ? RestResult.Ok(
                [.. webhooks.Select(webhook => WebhookWire.ToWebhook(webhook, withUser: true))],
                FakeDiscordJsonContext.Default.ListWebhookResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
}
