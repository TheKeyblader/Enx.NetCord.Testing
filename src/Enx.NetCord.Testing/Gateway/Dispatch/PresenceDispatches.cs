using System.Diagnostics;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The presence dispatches (ADR 0004, amendment 04O): <c>PRESENCE_UPDATE</c> (<c>gateway-events.mdx</c>, « Presence Update »), under the privileged
/// <c>GUILD_PRESENCES</c>, and the partial presences of <c>GUILD_CREATE</c> and <c>GUILD_MEMBERS_CHUNK</c>. Only users other than the bot have one:
/// the bot is not told about its own presence (hypothesis, UR-144). The docs only guarantee the <c>id</c> of <c>user</c>: the shape is a
/// hypothesis (UR-150).
/// </summary>
internal static class PresenceDispatches
{
    /// <summary>The event of a user whose presence changed, sent for each guild of the user.</summary>
    public const string PresenceUpdate = "PRESENCE_UPDATE";

    private const string Offline = "offline";

    /// <summary>Translates a changed presence, for one guild of the user.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(PresenceUpdated updated) =>
        new(
            PresenceUpdate,
            updated.GuildId,
            GatewayFrames.Serialize(PayloadOf(updated.Presence, updated.GuildId), GatewayJsonContext.Default.PresencePayload)
        );

    /// <summary>Projects a presence of <c>GUILD_CREATE</c> or <c>GUILD_MEMBERS_CHUNK</c>: the same object without <c>guild_id</c> (hypothesis, UR-150).</summary>
    /// <param name="presence">The presence.</param>
    /// <returns>The payload.</returns>
    public static PresencePayload PartialOf(PresenceSnapshot presence) => PayloadOf(presence, guildId: null);

    private static PresencePayload PayloadOf(PresenceSnapshot snapshot, ulong? guildId)
    {
        var presence = snapshot.Presence;
        var status = presence is null ? Offline : NameOf(presence.Status);
        return new()
        {
            User = new() { Id = DispatchJson.Id(snapshot.UserId) },
            GuildId = DispatchJson.OptionalId(guildId),
            Status = status,
            Activities = presence is null ? [] : [.. presence.Activities.Select(ActivityOf)],
            ClientStatus = new()
            {
                Desktop = StatusOn(PresencePlatform.Desktop),
                Mobile = StatusOn(PresencePlatform.Mobile),
                Web = StatusOn(PresencePlatform.Web),
            },
        };

        // Every active client has the status of the presence: a status per client is not modeled.
        string? StatusOn(PresencePlatform platform) => presence is not null && presence.Platforms.Contains(platform) ? status : null;
    }

    private static ActivityPayload ActivityOf(ActivityValue activity) =>
        new()
        {
            Name = activity.Name,
            Type = activity.Type,
            CreatedAt = activity.CreatedAt.ToUnixTimeMilliseconds(),
            State = activity.State,
            Details = activity.Details,
            Url = activity.Url,
        };

    private static string NameOf(PresenceStatus status) =>
        status switch
        {
            PresenceStatus.Online => "online",
            PresenceStatus.Idle => "idle",
            PresenceStatus.DoNotDisturb => "dnd",
            _ => throw new UnreachableException($"The status {status} is not modeled."),
        };
}
