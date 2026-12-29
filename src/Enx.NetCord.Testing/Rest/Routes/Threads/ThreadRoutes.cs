using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>
/// The handlers that create a thread (ADR 0020, § 2) and manage its members (§ 3). A thread is read and deleted by the channel routes
/// (<c>GET</c> and <c>DELETE /channels/{channel_id}</c>).
/// </summary>
internal static class ThreadRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "POST /channels/{channel_id}/messages/{message_id}/threads",
            Create,
            ThreadValidators.ValidateCreateFromMessage,
            scope: RouteScope.Channel(permissions: RoutePermissions.CreatePublicThreads)
        ),
        // One binding for a public and a private thread: the permission depends on the body, so the state judges it.
        RouteBinding.Of(
            "POST /channels/{channel_id}/threads",
            CreateWithoutMessage,
            ThreadValidators.ValidateCreate,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "PUT /channels/{channel_id}/thread-members/@me",
            Join,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/thread-members/@me",
            Leave,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        // SEND_MESSAGES is read as SEND_MESSAGES_IN_THREADS in a thread.
        RouteBinding.Of(
            "PUT /channels/{channel_id}/thread-members/{user_id}",
            AddMember,
            scope: RouteScope.Channel(permissions: RoutePermissions.SendMessage)
        ),
        // MANAGE_THREADS, or the creator of a private thread: the state judges it.
        RouteBinding.Of(
            "DELETE /channels/{channel_id}/thread-members/{user_id}",
            RemoveMember,
            scope: RouteScope.Channel(permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "GET /channels/{channel_id}/thread-members/{user_id}",
            GetMember,
            scope: RouteScope.Channel(permissions: RoutePermissions.None),
            queryReader: ThreadValidators.ReadMemberQuery
        ),
        RouteBinding.Of(
            "GET /channels/{channel_id}/thread-members",
            ListMembers,
            scope: RouteScope.Channel(permissions: RoutePermissions.None),
            queryReader: ThreadValidators.ReadListMembersQuery
        ),
    ];

    private static RestResult CreateWithoutMessage(FakeRestRequest request) =>
        request.Scope.IsForumLike
            ? throw new NotSupportedException("The fake does not implement the creation of a post in a forum or media channel yet.")
            : Create(request);

    private static RestResult Create(FakeRestRequest request)
    {
        var input = request.GetPayload<CreateThreadInput>() with { OwnerId = request.Caller.UserId };
        var result = request.State.CreateThread(StateCaller.Bot, input);
        return result.TryGetValue(out var thread)
            ? RestResult.Json(HttpStatusCode.Created, ThreadWire.ToThread(thread), FakeDiscordJsonContext.Default.ThreadResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Join(FakeRestRequest request) =>
        NoContent(request.State.JoinThread(StateCaller.Bot, request.Scope.Id, request.Caller.UserId));

    private static RestResult Leave(FakeRestRequest request) =>
        NoContent(request.State.LeaveThread(StateCaller.Bot, request.Scope.Id, request.Caller.UserId));

    private static RestResult AddMember(FakeRestRequest request) =>
        NoContent(request.State.AddThreadMember(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id")));

    private static RestResult RemoveMember(FakeRestRequest request) =>
        NoContent(request.State.RemoveThreadMember(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id")));

    private static RestResult GetMember(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<ThreadMemberQuery>();
        var result = request.State.GetThreadMember(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id"));
        return result.TryGetValue(out var member)
            ? RestResult.Ok(ThreadWire.ToMember(member, query.WithMember), FakeDiscordJsonContext.Default.ThreadMemberResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ListMembers(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<ThreadMembersQuery>();
        var result = request.State.ListThreadMembers(StateCaller.Bot, request.Scope.Id, query.After, query.Limit);
        return result.TryGetValue(out var members)
            ? RestResult.Ok(
                [.. members.Select(member => ThreadWire.ToMember(member, query.WithMember))],
                FakeDiscordJsonContext.Default.ListThreadMemberResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    // A change that was already made succeeds as well: the routes answer 204 either way.
    private static RestResult NoContent(StateResult<bool> result) =>
        result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
}
