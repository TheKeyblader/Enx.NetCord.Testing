using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Polls;

/// <summary>The handlers of the <c>/channels/{channel_id}/polls/{message_id}</c> resource: the voters of an answer and the end of a poll.</summary>
/// <remarks>
/// Neither route takes a permission beyond the access to the channel (ADR 0019): an unknown channel is <c>10003</c>, a channel the bot cannot
/// access <c>50001</c>. Listing the voters of a message without a poll is <c>10008</c>; ending one is <c>520006</c>, then <c>50005</c> for the
/// poll of another author and <c>520001</c> for an ended one (hypotheses, UR-233).
/// </remarks>
internal static class PollRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}",
            ListVoters,
            PollValidators.ValidateVoters,
            scope: RouteScope.Channel(permissions: RoutePermissions.None),
            queryReader: PollValidators.ReadVotersWindow
        ),
        RouteBinding.Of(
            "POST /channels/{channel_id}/polls/{message_id}/expire",
            Expire,
            PollValidators.ValidateExpire,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
    ];

    private static RestResult ListVoters(FakeRestRequest request)
    {
        var query = request.GetPayload<PollVotersQuery>();
        var result = request.State.ListPollVoters(
            StateCaller.Bot,
            query.ChannelId,
            query.MessageId,
            query.Window.AnswerId,
            query.Window.After,
            query.Window.Limit
        );
        if (!result.TryGetValue(out var users))
        {
            return DiscordError.FromStateFailure(result.Failure);
        }

        var body = new PollVotersResponse { Users = [.. users.Select(UserWire.ToUser)] };
        return RestResult.Ok(body, FakeDiscordJsonContext.Default.PollVotersResponse);
    }

    private static RestResult Expire(FakeRestRequest request)
    {
        var route = request.GetPayload<PollRoute>();
        var result = request.State.EndPoll(StateCaller.Bot, route.ChannelId, route.MessageId);
        return result.TryGetValue(out var message)
            ? RestResult.Ok(MessageWire.ToRestResponse(message, request.State), FakeDiscordJsonContext.Default.MessageResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }
}
