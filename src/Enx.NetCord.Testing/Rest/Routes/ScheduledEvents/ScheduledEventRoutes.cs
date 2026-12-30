using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;

/// <summary>The handlers of <c>/guilds/{guild_id}/scheduled-events</c> (M4-REST-07A, ADR 0022).</summary>
/// <remarks>
/// A guild the bot is not a member of is <c>50001</c>, and every route judges its body before the access (ADR 0005, amendment 05I). The
/// routes declare no permission: what they take depends on the type of the event and on its channel, so the state judges all of it, after
/// the event (<c>10070</c>) and what the bot sees of it (<c>50001</c>). The state publishes the facts
/// (<see cref="ScheduledEventCreated"/>, <see cref="ScheduledEventUpdated"/>, <see cref="ScheduledEventDeleted"/>).
/// </remarks>
internal static class ScheduledEventRoutes
{
    private static RouteScope Guild() =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /guilds/{guild_id}/scheduled-events",
            List,
            scope: Guild(),
            queryReader: ScheduledEventValidators.ReadCountQuery
        ),
        RouteBinding.Of("POST /guilds/{guild_id}/scheduled-events", Create, ScheduledEventValidators.ValidateCreate, scope: Guild()),
        RouteBinding.Of(
            "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}",
            Get,
            scope: Guild(),
            queryReader: ScheduledEventValidators.ReadCountQuery
        ),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}",
            Modify,
            ScheduledEventValidators.ValidateUpdate,
            scope: Guild()
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}", Delete, scope: Guild()),
        RouteBinding.Of(
            "GET /guilds/{guild_id}/scheduled-events/{guild_scheduled_event_id}/users",
            ListUsers,
            scope: Guild(),
            queryReader: ScheduledEventValidators.ReadUsersQuery
        ),
    ];

    private static RestResult List(FakeRestRequest request)
    {
        var withUserCount = request.GetQueryPayload<ScheduledEventCountQuery>().WithUserCount;
        var result = request.State.ListScheduledEvents(StateCaller.Bot, request.GetRouteId("guild_id"));
        return result.TryGetValue(out var events)
            ? RestResult.Ok(
                [.. events.Select(snapshot => ScheduledEventWire.ToEvent(snapshot, withUserCount))],
                FakeDiscordJsonContext.Default.ListScheduledEventResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Create(FakeRestRequest request) =>
        Event(
            request.State.CreateScheduledEvent(StateCaller.Bot, request.GetRouteId("guild_id"), request.GetPayload<ScheduledEventInput>()),
            withUserCount: false
        );

    private static RestResult Get(FakeRestRequest request) =>
        Event(
            request.State.GetScheduledEvent(
                StateCaller.Bot,
                request.GetRouteId("guild_id"),
                request.GetRouteId("guild_scheduled_event_id")
            ),
            request.GetQueryPayload<ScheduledEventCountQuery>().WithUserCount
        );

    private static RestResult Modify(FakeRestRequest request)
    {
        var patch = request.GetPayload<ScheduledEventPatch>();
        return Event(
            request.State.UpdateScheduledEvent(StateCaller.Bot, request.GetRouteId("guild_id"), patch.EventId, patch.Update),
            withUserCount: false
        );
    }

    private static RestResult Delete(FakeRestRequest request)
    {
        var result = request.State.DeleteScheduledEvent(
            StateCaller.Bot,
            request.GetRouteId("guild_id"),
            request.GetRouteId("guild_scheduled_event_id")
        );
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ListUsers(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<ScheduledEventUsersQuery>();
        var eventId = request.GetRouteId("guild_scheduled_event_id");
        var result = request.State.ListScheduledEventUsers(
            StateCaller.Bot,
            request.GetRouteId("guild_id"),
            eventId,
            query.Before,
            query.After,
            query.Limit
        );
        return result.TryGetValue(out var users)
            ? RestResult.Ok(
                [.. users.Select(user => ScheduledEventWire.ToUser(eventId, user, query.WithMember))],
                FakeDiscordJsonContext.Default.ListScheduledEventUserResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Event(StateResult<ScheduledEventSnapshot> result, bool withUserCount) =>
        result.TryGetValue(out var snapshot)
            ? RestResult.Json(
                HttpStatusCode.OK,
                ScheduledEventWire.ToEvent(snapshot, withUserCount),
                FakeDiscordJsonContext.Default.ScheduledEventResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
}
