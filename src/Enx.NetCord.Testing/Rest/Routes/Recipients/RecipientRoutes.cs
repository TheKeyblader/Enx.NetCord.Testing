using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Recipients;

/// <summary>
/// The handlers of <c>/channels/{channel_id}/recipients/{user_id}</c> (ADR 0014, § 4): both only mean something for a group DM. Every lookup goes through
/// the access-controlled state operations with <see cref="StateCaller.Bot"/>.
/// </summary>
internal static class RecipientRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "PUT /channels/{channel_id}/recipients/{user_id}",
            AddRecipient,
            RecipientValidators.ValidateAddRecipient,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/recipients/{user_id}",
            RemoveRecipient,
            RecipientValidators.ValidateRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
    ];

    private static RestResult AddRecipient(FakeRestRequest request)
    {
        // Discord adds the user an OAuth2 access token (scope `gdm.join`) names. The fake has no OAuth2 grant, so no token is valid: once the
        // state has checked the channel (visible, a group DM) and the user (known), in that order, the answer is 50025 whatever the body says.
        var route = request.GetPayload<RecipientRoute>();
        var checks = request.State.CheckGroupDmRecipientAdd(StateCaller.Bot, route.ChannelId, route.UserId);
        return checks.IsSuccess ? DiscordError.InvalidOAuth2AccessToken() : DiscordError.FromStateFailure(checks.Failure);
    }

    private static RestResult RemoveRecipient(FakeRestRequest request)
    {
        var route = request.GetPayload<RecipientRoute>();
        var result = request.State.RemoveGroupDmRecipient(StateCaller.Bot, route.ChannelId, route.UserId);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }
}
