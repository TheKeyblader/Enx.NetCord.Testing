using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Threads;

/// <summary>
/// The handlers that create a thread (ADR 0020, § 2). A thread is read and deleted by the channel routes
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
}
