using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Roles;

/// <summary>The handlers of <c>/guilds/{guild_id}/roles</c> (M1-REST-08).</summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B). In a
/// guild the bot is not a member of, listing the roles answers <c>10004</c> (observed, UR-001); the other operations, not observed, answer
/// <c>50001</c>. Every change needs <c>MANAGE_ROLES</c>; the role hierarchy and "only grant what you have" are judged by the state
/// (ADR 0019, § 4). The bot's managed role cannot be deleted (403 <c>50013</c>).
/// </remarks>
internal static class RoleRoutes
{
    // The profile is the one of the state operation of the route; every route judges its body before the access (amendment 05I).
    private static RouteScope Manage =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.ManageRoles);

    // Reading roles requires no permission.
    private static RouteScope HiddenRead =>
        RouteScope.Guild(GuildAccessProfile.Hidden, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    private static RouteScope DeniedRead =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/roles", ListRoles, scope: HiddenRead),
        RouteBinding.Of("POST /guilds/{guild_id}/roles", CreateRole, RoleValidators.ValidateCreateRole, scope: Manage),
        RouteBinding.Of("PATCH /guilds/{guild_id}/roles", ModifyRolePositions, RoleValidators.ValidateRolePositions, scope: Manage),
        RouteBinding.Of("GET /guilds/{guild_id}/roles/{role_id}", GetRole, scope: DeniedRead),
        RouteBinding.Of("PATCH /guilds/{guild_id}/roles/{role_id}", ModifyRole, RoleValidators.ValidateModifyRole, scope: Manage),
        RouteBinding.Of("DELETE /guilds/{guild_id}/roles/{role_id}", DeleteRole, scope: Manage),
    ];

    private static RestResult ListRoles(FakeRestRequest request)
    {
        var result = request.State.ListGuildRoles(StateCaller.Bot, request.Scope.Id);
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

    private static RestResult GetRole(FakeRestRequest request) =>
        Render(request.State.GetGuildRole(StateCaller.Bot, request.Scope.Id, request.GetRouteId("role_id")));

    private static RestResult ModifyRole(FakeRestRequest request) =>
        Render(request.State.UpdateGuildRole(StateCaller.Bot, request.GetPayload<UpdateRoleInput>()));

    private static RestResult DeleteRole(FakeRestRequest request)
    {
        var result = request.State.DeleteGuildRole(StateCaller.Bot, request.Scope.Id, request.GetRouteId("role_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(StateResult<RoleSnapshot> result) =>
        result.TryGetValue(out var role)
            ? RestResult.Json(HttpStatusCode.OK, RoleWire.ToRole(role), FakeDiscordJsonContext.Default.GuildRoleResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
