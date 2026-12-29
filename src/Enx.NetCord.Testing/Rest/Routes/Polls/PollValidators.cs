namespace Enx.NetCord.Testing.Rest.Routes.Polls;

/// <summary>The route parameters of <c>POST …/polls/{message_id}/expire</c>.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
internal sealed record PollRoute(ulong ChannelId, ulong MessageId);

/// <summary>The <c>answer_id</c> and the query of <c>GET …/polls/{message_id}/answers/{answer_id}</c>.</summary>
/// <param name="AnswerId">The answer, 1 to 10.</param>
/// <param name="After">The exclusive lower bound on the user ID, or <see langword="null"/>.</param>
/// <param name="Limit">The number of users, 1 to 100 (default 25).</param>
internal sealed record PollVotersWindow(int AnswerId, ulong? After, int Limit);

/// <summary>The validated route and query of <c>GET …/polls/{message_id}/answers/{answer_id}</c>.</summary>
/// <param name="ChannelId">The channel ID.</param>
/// <param name="MessageId">The message ID.</param>
/// <param name="Window">The answer and the page.</param>
internal sealed record PollVotersQuery(ulong ChannelId, ulong MessageId, PollVotersWindow Window);

/// <summary>Structural validators of the poll routes (ADR 0005, step 3): no state is read, and neither route has a body.</summary>
internal static class PollValidators
{
    internal const int DefaultLimit = 25;
    internal const int MaxLimit = 100;

    /// <summary>The largest <c>answer_id</c> the specification takes: a poll has at most ten answers.</summary>
    private const int MaxAnswerId = 10;

    /// <summary>Assembles the route of <c>POST …/expire</c>.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="PollRoute"/> payload.</returns>
    public static RestValidation ValidateExpire(FakeRestRequest request) =>
        RestValidation.Valid(new PollRoute(request.Scope.Id, request.GetRouteId("message_id")));

    /// <summary>Assembles the request of <c>GET …/answers/{answer_id}</c> from its route and what <see cref="ReadVotersWindow"/> parsed.</summary>
    /// <param name="request">The request.</param>
    /// <returns>A <see cref="PollVotersQuery"/> payload.</returns>
    public static RestValidation ValidateVoters(FakeRestRequest request) =>
        RestValidation.Valid(
            new PollVotersQuery(request.Scope.Id, request.GetRouteId("message_id"), request.GetQueryPayload<PollVotersWindow>())
        );

    /// <summary>
    /// Reads <c>answer_id</c>, an integer of the path, with the query (<c>after</c>, <c>limit</c>) of <c>GET …/answers/{answer_id}</c>, all
    /// judged before the channel and reported in one <c>50035</c>.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="errors">The collector.</param>
    /// <returns>A <see cref="PollVotersWindow"/>.</returns>
    public static object ReadVotersWindow(FakeRestRequest request, FormErrors errors)
    {
        var answerId = FormValidation.ReadRouteInteger(request, "answer_id", 1, MaxAnswerId, errors);
        var after = FormValidation.ReadQuerySnowflake(request, "after", errors);
        var limit = FormValidation.ReadQueryInteger(request, "limit", 1, MaxLimit, errors);
        return new PollVotersWindow(answerId ?? 0, after, limit ?? DefaultLimit);
    }
}
