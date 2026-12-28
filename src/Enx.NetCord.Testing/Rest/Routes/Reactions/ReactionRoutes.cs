using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Reactions;

/// <summary>The handlers of the <c>/channels/{channel_id}/messages/{message_id}/reactions</c> resource: add, remove, list and clear.</summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B): an
/// unknown channel is <c>10003</c>, a channel of a guild the bot is not a member of or cannot access <c>50001</c>, an unknown message
/// <c>10008</c> (after the channel). Adding takes <c>READ_MESSAGE_HISTORY</c>, and <c>ADD_REACTIONS</c> for a first reaction with the
/// emoji; removing another user's reaction and clearing take <c>MANAGE_MESSAGES</c>; listing takes nothing (ADR 0019).
/// A new reaction with a custom emoji needs an emoji the bot can use (ADR 0017, § 4: 400 <c>10014</c>, observed for an unknown one,
/// UR-014); listing and removing do not look the emoji up, so an unknown <c>name:id</c> is an absent reaction. Removing a reaction that
/// is not there answers 204 (observed, UR-014). The state operations publish the <see cref="StateChange"/> facts, which the Gateway turns
/// into the <c>MESSAGE_REACTION_*</c> dispatches.
/// </remarks>
internal static class ReactionRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/messages/{message_id}/reactions",
            ClearAll,
            ReactionValidators.ValidateMessageRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.ModerateReactions)
        ),
        RouteBinding.Of(
            "GET /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}",
            ListUsers,
            ReactionValidators.ValidateList,
            scope: RouteScope.Channel(permissions: RoutePermissions.None),
            queryReader: ReactionValidators.ReadWindow
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}",
            ClearEmoji,
            ReactionValidators.ValidateEmojiRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.ModerateReactions)
        ),
        RouteBinding.Of(
            "PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me",
            AddOwn,
            ReactionValidators.ValidateEmojiRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.AddReaction)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me",
            RemoveOwn,
            ReactionValidators.ValidateEmojiRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}",
            RemoveUser,
            ReactionValidators.ValidateUserRoute,
            scope: RouteScope.Channel(permissions: RoutePermissions.ModerateReactions)
        ),
    ];

    private static RestResult AddOwn(FakeRestRequest request)
    {
        var route = request.GetPayload<ReactionEmojiRoute>();
        return NoContent(request.State.AddReaction(StateCaller.Bot, route.ChannelId, route.MessageId, route.Emoji, request.Caller.UserId));
    }

    private static RestResult RemoveOwn(FakeRestRequest request)
    {
        var route = request.GetPayload<ReactionEmojiRoute>();
        return NoContent(
            request.State.RemoveReaction(StateCaller.Bot, route.ChannelId, route.MessageId, route.Emoji, request.Caller.UserId)
        );
    }

    private static RestResult RemoveUser(FakeRestRequest request)
    {
        var route = request.GetPayload<ReactionUserRoute>();
        return NoContent(
            request.State.RemoveReaction(StateCaller.Bot, route.ChannelId, route.MessageId, route.Emoji, route.UserId, byUserId: true)
        );
    }

    private static RestResult ClearAll(FakeRestRequest request)
    {
        var route = request.GetPayload<ReactionsRoute>();
        return NoContent(request.State.ClearReactions(StateCaller.Bot, route.ChannelId, route.MessageId));
    }

    private static RestResult ClearEmoji(FakeRestRequest request)
    {
        var route = request.GetPayload<ReactionEmojiRoute>();
        return NoContent(request.State.ClearEmojiReactions(StateCaller.Bot, route.ChannelId, route.MessageId, route.Emoji));
    }

    private static RestResult ListUsers(FakeRestRequest request)
    {
        var query = request.GetPayload<ReactionListQuery>();
        var result = request.State.ListReactionUsers(
            StateCaller.Bot,
            query.ChannelId,
            query.MessageId,
            query.Emoji,
            query.Burst,
            query.After,
            query.Limit
        );
        if (!result.TryGetValue(out var users))
        {
            return ToError(result.Failure);
        }

        List<UserResponse> body = [.. users.Select(UserWire.ToUser)];
        return RestResult.Ok(body, FakeDiscordJsonContext.Default.ListUserResponse);
    }

    private static RestResult NoContent(StateResult<bool> result) => result.IsSuccess ? RestResult.NoContent() : ToError(result.Failure);

    // An unknown emoji is a 400 on a reaction route (observed, UR-014), not the 404 of the emoji resources.
    private static DiscordError ToError(StateFailure failure) =>
        failure.Kind == StateFailureKind.UnknownEmoji ? DiscordError.UnknownReactionEmoji() : DiscordError.FromStateFailure(failure);
}
