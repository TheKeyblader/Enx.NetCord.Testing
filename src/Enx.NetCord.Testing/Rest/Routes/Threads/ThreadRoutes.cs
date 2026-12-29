using System.Net;
using Enx.NetCord.Testing.Rest.Routes.Messages;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>
/// The handlers that create a thread (ADR 0020, § 2), manage its members (§ 3) and list the threads (§ 5). A thread is read, updated and
/// deleted by the channel routes (<c>GET</c>, <c>PATCH</c> and <c>DELETE /channels/{channel_id}</c>).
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
        RouteBinding.Of(
            "GET /guilds/{guild_id}/threads/active",
            ListActive,
            scope: RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None)
        ),
        RouteBinding.Of(
            "GET /channels/{channel_id}/threads/archived/public",
            ListPublicArchived,
            scope: RouteScope.Channel(permissions: RoutePermissions.ReadHistory),
            queryReader: ThreadValidators.ReadArchivedQuery
        ),
        RouteBinding.Of(
            "GET /channels/{channel_id}/threads/archived/private",
            ListPrivateArchived,
            scope: RouteScope.Channel(permissions: RoutePermissions.ListPrivateArchivedThreads),
            queryReader: ThreadValidators.ReadArchivedQuery
        ),
    ];

    private static RestResult ListActive(FakeRestRequest request)
    {
        var result = request.State.ListActiveThreads(StateCaller.Bot, request.Scope.Id);
        return result.TryGetValue(out var threads) ? Threads(threads, hasMore: false) : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ListPublicArchived(FakeRestRequest request) => ListArchived(request, isPrivate: false);

    private static RestResult ListPrivateArchived(FakeRestRequest request) => ListArchived(request, isPrivate: true);

    private static RestResult ListArchived(FakeRestRequest request, bool isPrivate)
    {
        var query = request.GetQueryPayload<ArchivedThreadsQuery>();
        var result = request.State.ListArchivedThreads(StateCaller.Bot, request.Scope.Id, isPrivate, query.Before, query.Limit);
        return result.TryGetValue(out var page) ? Threads(page.Threads, page.HasMore) : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Threads(IReadOnlyList<ChannelSnapshot> threads, bool hasMore) =>
        RestResult.Ok(ThreadWire.ToThreads(threads, hasMore), FakeDiscordJsonContext.Default.ThreadsResponse);

    private static RestResult CreateWithoutMessage(FakeRestRequest request) =>
        request.Scope.IsForumLike ? CreatePost(request) : Create(request);

    private static RestResult CreatePost(FakeRestRequest request)
    {
        var input = request.GetPayload<CreatePostInput>();
        var result = request.State.CreatePost(
            StateCaller.Bot,
            input with
            {
                Thread = input.Thread with { OwnerId = request.Caller.UserId },
            }
        );
        return result.TryGetValue(out var post)
            ? RestResult.Json(
                HttpStatusCode.Created,
                ThreadWire.ToPost(post.Thread, MessageWire.ToRestResponse(post.Message, request.State)),
                FakeDiscordJsonContext.Default.ThreadResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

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
