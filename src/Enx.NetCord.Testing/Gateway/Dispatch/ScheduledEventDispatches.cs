using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The scheduled event dispatches (<c>gateway-events.mdx</c>, « Guild Scheduled Events »), under <c>GUILD_SCHEDULED_EVENTS</c>. The start, the
/// end and the cancellation of an event are updates. An event in a channel the bot does not see is not told: the state does not queue its
/// facts (ADR 0022, § 8; hypothesis, UR-239), so nothing is judged here. The stage that goes with an event is told on its own
/// (<see cref="StageInstanceDispatches"/>), in the order of the facts.
/// </summary>
internal static class ScheduledEventDispatches
{
    /// <summary>The event of a created scheduled event.</summary>
    public const string GuildScheduledEventCreate = "GUILD_SCHEDULED_EVENT_CREATE";

    /// <summary>The event of a modified, started, completed or canceled scheduled event.</summary>
    public const string GuildScheduledEventUpdate = "GUILD_SCHEDULED_EVENT_UPDATE";

    /// <summary>The event of a deleted scheduled event.</summary>
    public const string GuildScheduledEventDelete = "GUILD_SCHEDULED_EVENT_DELETE";

    /// <summary>The event of a user who becomes interested in a scheduled event.</summary>
    public const string GuildScheduledEventUserAdd = "GUILD_SCHEDULED_EVENT_USER_ADD";

    /// <summary>The event of a user who is no longer interested in a scheduled event.</summary>
    public const string GuildScheduledEventUserRemove = "GUILD_SCHEDULED_EVENT_USER_REMOVE";

    /// <summary>Translates a created event.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(ScheduledEventCreated created) =>
        EventOf(GuildScheduledEventCreate, created.GuildId, created.Event);

    /// <summary>Translates a modified, started, completed or canceled event.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(ScheduledEventUpdated updated) =>
        EventOf(GuildScheduledEventUpdate, updated.GuildId, updated.Event);

    /// <summary>Translates a deleted event: the event as it was.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(ScheduledEventDeleted deleted) =>
        EventOf(GuildScheduledEventDelete, deleted.GuildId, deleted.Event);

    /// <summary>Translates a user who becomes interested.</summary>
    /// <param name="added">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UserAddOf(ScheduledEventUserAdded added) =>
        UserOf(GuildScheduledEventUserAdd, added.GuildId, added.EventId, added.UserId);

    /// <summary>Translates a user who is no longer interested.</summary>
    /// <param name="removed">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UserRemoveOf(ScheduledEventUserRemoved removed) =>
        UserOf(GuildScheduledEventUserRemove, removed.GuildId, removed.EventId, removed.UserId);

    /// <summary>
    /// The scheduled event of a dispatch and of <c>GUILD_CREATE</c>: the object of the route without <c>user_count</c>, which a request has to
    /// ask for (hypothesis, UR-239).
    /// </summary>
    /// <param name="snapshot">The event.</param>
    /// <returns>The DTO.</returns>
    public static ScheduledEventResponse ObjectOf(ScheduledEventSnapshot snapshot) =>
        ScheduledEventWire.ToEvent(snapshot, withUserCount: false);

    private static GatewayDispatch EventOf(string eventName, ulong guildId, ScheduledEventSnapshot snapshot) =>
        new(
            eventName,
            guildId,
            JsonSerializer.SerializeToUtf8Bytes(ObjectOf(snapshot), FakeDiscordJsonContext.Default.ScheduledEventResponse)
        );

    // Both events have the same fields.
    private static GatewayDispatch UserOf(string eventName, ulong guildId, ulong eventId, ulong userId)
    {
        var payload = new ScheduledEventUserPayload
        {
            GuildScheduledEventId = DispatchJson.Id(eventId),
            UserId = DispatchJson.Id(userId),
            GuildId = DispatchJson.Id(guildId),
        };
        return new(eventName, guildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.ScheduledEventUserPayload));
    }
}
