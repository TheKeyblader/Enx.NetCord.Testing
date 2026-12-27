using Enx.NetCord.Testing.Rest.Routes.Roles;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The role dispatches (<c>gateway-events.mdx</c>, « Guild Role Create / Update / Delete »), under <c>GUILDS</c>. <c>_CREATE</c> and
/// <c>_UPDATE</c> carry <c>guild_id</c> and the role object of the REST routes (<see cref="RoleWire"/>); <c>_DELETE</c> carries the two IDs
/// only. Deleting a role sends no <c>GUILD_MEMBER_UPDATE</c> for the members that had it (the state publishes no <c>MemberUpdated</c>;
/// hypothesis, UR-024).
/// </summary>
internal static class RoleDispatches
{
    /// <summary>The event of a created role.</summary>
    public const string GuildRoleCreate = "GUILD_ROLE_CREATE";

    /// <summary>The event of a changed role.</summary>
    public const string GuildRoleUpdate = "GUILD_ROLE_UPDATE";

    /// <summary>The event of a deleted role.</summary>
    public const string GuildRoleDelete = "GUILD_ROLE_DELETE";

    /// <summary>Translates a created role.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(RoleCreated created) => Of(GuildRoleCreate, created.Role);

    /// <summary>Translates a changed role (settings or position: one dispatch per role moved).</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(RoleUpdated updated) => Of(GuildRoleUpdate, updated.Role);

    /// <summary>Translates a deleted role.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch DeleteOf(RoleDeleted deleted)
    {
        var payload = new GuildRoleDeletePayload
        {
            GuildId = DispatchJson.Id(deleted.Role.GuildId),
            RoleId = DispatchJson.Id(deleted.Role.Id),
        };
        return new(
            GuildRoleDelete,
            deleted.Role.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildRoleDeletePayload)
        );
    }

    private static GatewayDispatch Of(string eventName, RoleSnapshot role)
    {
        var payload = new GuildRoleEventPayload { GuildId = DispatchJson.Id(role.GuildId), Role = RoleWire.ToRole(role) };
        return new(eventName, role.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildRoleEventPayload));
    }
}
