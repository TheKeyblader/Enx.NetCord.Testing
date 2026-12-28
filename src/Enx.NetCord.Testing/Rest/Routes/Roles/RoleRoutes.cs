using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Roles;

/// <summary>The handlers of <c>/guilds/{guild_id}/roles</c> (M1-REST-08).</summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B). In a
/// guild the bot is not a member of, listing the roles answers <c>10004</c> (observed, UR-001); the other operations, not observed, answer
/// <c>50001</c>. The <c>MANAGE_ROLES</c> permission and the role hierarchy (a bot can only edit, move or delete roles below its highest
/// one) are not computed yet (M4-REST-05).
/// </remarks>
internal static class RoleRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/roles", ListRoles, RoleValidators.ValidateGuildId),
        RouteBinding.Of("POST /guilds/{guild_id}/roles", CreateRole, RoleValidators.ValidateCreateRole),
        RouteBinding.Of("PATCH /guilds/{guild_id}/roles", ModifyRolePositions, RoleValidators.ValidateRolePositions),
        RouteBinding.Of("GET /guilds/{guild_id}/roles/{role_id}", GetRole, RoleValidators.ValidateRoleRoute),
        RouteBinding.Of("PATCH /guilds/{guild_id}/roles/{role_id}", ModifyRole, RoleValidators.ValidateModifyRole),
        RouteBinding.Of("DELETE /guilds/{guild_id}/roles/{role_id}", DeleteRole, RoleValidators.ValidateRoleRoute),
    ];

    private static RestResult ListRoles(FakeRestRequest request)
    {
        var result = request.State.ListGuildRoles(StateCaller.Bot, request.GetPayload<ulong>());
        return result.TryGetValue(out var roles)
            ? RestResult.Ok([.. roles.Select(RoleWire.ToRole)], FakeDiscordJsonContext.Default.ListGuildRoleResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult CreateRole(FakeRestRequest request)
    {
        // Discord answers 200 with the new role (the spec lists no 201 for this operation).
        var result = request.State.CreateRole(StateCaller.Bot, request.GetPayload<CreateRoleInput>());
        return Render(result);
    }

    private static RestResult ModifyRolePositions(FakeRestRequest request)
    {
        var batch = request.GetPayload<RolePositionsRequest>();
        var result = request.State.UpdateRolePositions(StateCaller.Bot, batch.GuildId, batch.Placements);
        return result.TryGetValue(out var roles)
            ? RestResult.Ok([.. roles.Select(RoleWire.ToRole)], FakeDiscordJsonContext.Default.ListGuildRoleResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetRole(FakeRestRequest request)
    {
        var route = request.GetPayload<RoleRoute>();
        return Render(request.State.GetGuildRole(StateCaller.Bot, route.GuildId, route.RoleId));
    }

    private static RestResult ModifyRole(FakeRestRequest request) =>
        Render(request.State.UpdateGuildRole(StateCaller.Bot, request.GetPayload<UpdateRoleInput>()));

    private static RestResult DeleteRole(FakeRestRequest request)
    {
        var route = request.GetPayload<RoleRoute>();
        var result = request.State.DeleteGuildRole(StateCaller.Bot, route.GuildId, route.RoleId);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(StateResult<RoleSnapshot> result) =>
        result.TryGetValue(out var role)
            ? RestResult.Json(HttpStatusCode.OK, RoleWire.ToRole(role), FakeDiscordJsonContext.Default.GuildRoleResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
