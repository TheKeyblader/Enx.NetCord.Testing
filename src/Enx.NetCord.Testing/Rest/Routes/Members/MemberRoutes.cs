using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Members;

/// <summary>The handlers of <c>/guilds/{guild_id}/members</c> (M1-REST-07).</summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B). In a
/// guild the bot is not a member of, reading, updating, adding and searching members and giving a role answer <c>10004</c> (observed,
/// UR-001, UR-019); the other operations, not observed, answer <c>50001</c>. A route that changes a member needs its permission
/// (<c>KICK_MEMBERS</c>, <c>MANAGE_ROLES</c>, <c>CREATE_INSTANT_INVITE</c>; per field for the two <c>PATCH</c>) and the role hierarchy,
/// judged by the state (ADR 0019); the bot's managed role is protected (403 <c>50013</c>).
/// </remarks>
internal static class MemberRoutes
{
    // The profile is the one of the state operation of the route; every route judges its body before the access (amendment 05I).
    // The permissions of the two PATCH depend on the fields sent: the state judges them, and the scope requires none.
    private static RouteScope Scope(GuildAccessProfile profile, RequiredPermissions permissions) =>
        RouteScope.Guild(profile, RouteScopeOrder.AfterValidation, permissions: permissions);

    // Reading members requires no permission.
    private static RouteScope HiddenRead =>
        RouteScope.Guild(GuildAccessProfile.Hidden, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    private static RouteScope DeniedRead =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /guilds/{guild_id}/members",
            ListMembers,
            scope: DeniedRead,
            queryReader: MemberValidators.ReadListMembersQuery
        ),
        RouteBinding.Of(
            "GET /guilds/{guild_id}/members/search",
            SearchMembers,
            scope: HiddenRead,
            queryReader: MemberValidators.ReadSearchMembersQuery
        ),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/members/@me",
            ModifyCurrentMember,
            MemberValidators.ValidateModifyCurrentMember,
            scope: Scope(GuildAccessProfile.Denied, RoutePermissions.None)
        ),
        RouteBinding.Of(
            "POST /guilds/{guild_id}/members-search",
            SearchMemberInfos,
            MemberSearchValidators.ValidateSearch,
            scope: DeniedRead
        ),
        RouteBinding.Of("GET /guilds/{guild_id}/members/{user_id}", GetMember, scope: HiddenRead, precondition: RequireUser),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/members/{user_id}",
            ModifyMember,
            MemberValidators.ValidateModifyMember,
            scope: Scope(GuildAccessProfile.Hidden, RoutePermissions.None),
            precondition: RequireUser
        ),
        RouteBinding.Of(
            "PUT /guilds/{guild_id}/members/{user_id}",
            AddMember,
            MemberValidators.ValidateAddMember,
            scope: Scope(GuildAccessProfile.Hidden, RoutePermissions.AddMember)
        ),
        RouteBinding.Of(
            "DELETE /guilds/{guild_id}/members/{user_id}",
            RemoveMember,
            scope: Scope(GuildAccessProfile.Denied, RoutePermissions.KickMember)
        ),
        RouteBinding.Of(
            "PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}",
            AddMemberRole,
            scope: Scope(GuildAccessProfile.Hidden, RoutePermissions.ManageRoles)
        ),
        RouteBinding.Of(
            "DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}",
            RemoveMemberRole,
            scope: Scope(GuildAccessProfile.Denied, RoutePermissions.ManageRoles)
        ),
    ];

    // Observed (UR-019): reading or modifying a member answers 10013 for a user that does not exist before the guild and before the body.
    // The member itself (10007) stays judged by the operation, after the access. No other member route was observed so.
    private static DiscordError? RequireUser(FakeRestRequest request) =>
        request.State.FindUser(request.GetRouteId("user_id")) is null ? DiscordError.UnknownUser() : null;

    private static RestResult ListMembers(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<ListMembersQuery>();
        var result = request.State.ListGuildMembersPage(StateCaller.Bot, request.Scope.Id, query.Limit, query.After);
        return result.TryGetValue(out var members)
            ? RestResult.Ok([.. members.Select(MemberWire.ToMember)], FakeDiscordJsonContext.Default.ListGuildMemberResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult SearchMembers(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<SearchMembersQuery>();
        var result = request.State.SearchGuildMembers(StateCaller.Bot, request.Scope.Id, query.Query, query.Limit);
        return result.TryGetValue(out var members)
            ? RestResult.Ok([.. members.Select(MemberWire.ToMember)], FakeDiscordJsonContext.Default.ListGuildMemberResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult SearchMemberInfos(FakeRestRequest request)
    {
        var search = request.GetPayload<SearchMembersInput>();
        var result = request.State.SearchGuildMembersPage(StateCaller.Bot, search);
        return result.TryGetValue(out var page)
            ? RestResult.Ok(MemberWire.ToSearchResponse(search.GuildId, page), FakeDiscordJsonContext.Default.GuildMembersSearchResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetMember(FakeRestRequest request) =>
        Render(request.State.GetGuildMember(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id")));

    private static RestResult ModifyMember(FakeRestRequest request) =>
        Render(request.State.UpdateGuildMember(StateCaller.Bot, request.GetPayload<UpdateMemberInput>()));

    private static RestResult ModifyCurrentMember(FakeRestRequest request) =>
        Render(request.State.UpdateGuildMember(StateCaller.Bot, request.GetPayload<UpdateMemberInput>()));

    private static RestResult AddMember(FakeRestRequest request)
    {
        // Discord adds the user named by an OAuth2 access token granted with `guilds.join`, or answers 204 when they are already a
        // member (guild.mdx), but it reads the token first (observed, UR-019). The fake has no OAuth2 grants, so no token it could be
        // given is valid: neither success can happen.
        var check = request.State.CheckGuildMemberAdd(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id"));
        return check.IsSuccess ? DiscordError.InvalidOAuth2AccessToken() : DiscordError.FromStateFailure(check.Failure);
    }

    private static RestResult RemoveMember(FakeRestRequest request)
    {
        var result = request.State.RemoveGuildMember(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult AddMemberRole(FakeRestRequest request)
    {
        var result = request.State.AddMemberRole(
            StateCaller.Bot,
            request.Scope.Id,
            request.GetRouteId("user_id"),
            request.GetRouteId("role_id")
        );
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult RemoveMemberRole(FakeRestRequest request)
    {
        var result = request.State.RemoveMemberRole(
            StateCaller.Bot,
            request.Scope.Id,
            request.GetRouteId("user_id"),
            request.GetRouteId("role_id")
        );
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(StateResult<MemberDetails> result) =>
        result.TryGetValue(out var member)
            ? RestResult.Json(HttpStatusCode.OK, MemberWire.ToMember(member), FakeDiscordJsonContext.Default.GuildMemberResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
