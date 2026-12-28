using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Users;

/// <summary>The handlers of the <c>/users</c> family: current user, user lookup and DM channels.</summary>
internal static class UserRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /users/@me", GetCurrentUser),
        RouteBinding.Of("PATCH /users/@me", ModifyCurrentUser, UserValidators.ValidateCurrentUserPatch),
        RouteBinding.Of("GET /users/{user_id}", GetUser, UserValidators.ValidateUserId),
        RouteBinding.Of("POST /users/@me/channels", CreateDm, UserValidators.ValidateCreateDm),
        RouteBinding.Of("GET /users/@me/guilds", ListMyGuilds, UserValidators.ValidateListMyGuilds),
        RouteBinding.Of("DELETE /users/@me/guilds/{guild_id}", LeaveGuild, UserValidators.ValidateLeaveGuild),
        // GET /users/@me/guilds/{guild_id}/member has no handler: the spec accepts only an OAuth2 token with the `guilds.members.read`
        // scope, and the fake has no Bearer identity, so the pipeline answers 401 to the bot before any handler (ADR 0005).
    ];

    private static RestResult GetCurrentUser(FakeRestRequest request) =>
        request.State.FindUser(request.Caller.UserId) is { } user
            ? RestResult.Ok(UserWire.ToCurrentUser(user), FakeDiscordJsonContext.Default.CurrentUserResponse)
            : DiscordError.Unauthorized();

    private static RestResult ModifyCurrentUser(FakeRestRequest request)
    {
        var patch = request.GetPayload<CurrentUserPatch>();
        var result = request.State.UpdateUser(
            new UpdateUserInput(
                request.Caller.UserId,
                patch.Username,
                patch.ChangeAvatar,
                patch.AvatarHash,
                patch.ChangeBanner,
                patch.BannerHash
            )
        );
        return result.TryGetValue(out var user)
            ? RestResult.Ok(UserWire.ToCurrentUser(user), FakeDiscordJsonContext.Default.CurrentUserResponse)
            : DiscordError.Unauthorized();
    }

    private static RestResult GetUser(FakeRestRequest request) =>
        request.State.FindUser(request.GetPayload<ulong>()) is { } user
            ? RestResult.Ok(UserWire.ToUser(user), FakeDiscordJsonContext.Default.UserResponse)
            : DiscordError.UnknownUser();

    private static RestResult ListMyGuilds(FakeRestRequest request)
    {
        var query = request.GetPayload<ListMyGuildsRequest>();
        var guilds = request.State.ListCurrentUserGuilds(StateCaller.Bot, query.Before, query.After, query.Limit);
        return RestResult.Ok(
            [.. guilds.Select(guild => UserWire.ToMyGuild(guild, query.WithCounts))],
            FakeDiscordJsonContext.Default.ListMyGuildResponse
        );
    }

    private static RestResult LeaveGuild(FakeRestRequest request)
    {
        var result = request.State.LeaveGuild(StateCaller.Bot, request.GetPayload<ulong>());
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult CreateDm(FakeRestRequest request)
    {
        var payload = request.GetPayload<CreateDmRequest>();
        if (payload.RecipientId is not { } recipientId)
        {
            // Group DM: Discord needs OAuth2 access tokens (scope gdm.join) granted by the users. The fake has no OAuth2
            // grants, so no token it could be given is valid: the answer observed for invalid tokens (UR-003).
            return DiscordError.InvalidRecipients();
        }

        var result = request.State.GetOrCreateDmChannel(new CreateDmChannelInput(recipientId));
        if (!result.TryGetValue(out var created))
        {
            // This route answers an unknown recipient with 50033, not 10013 (UR-003); a bot recipient is 50007.
            return result.Failure.Kind == StateFailureKind.UnknownUser
                ? DiscordError.InvalidRecipients()
                : DiscordError.FromStateFailure(result.Failure);
        }

        var recipients = created.Channel.RecipientIds.Select(request.State.FindUser).OfType<UserSnapshot>().ToList();
        return RestResult.Ok(UserWire.ToDmChannel(created.Channel, recipients), FakeDiscordJsonContext.Default.PrivateChannelResponse);
    }
}
