using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Bans;

/// <summary>The handlers of <c>/guilds/{guild_id}/bans</c> and <c>/guilds/{guild_id}/bulk-ban</c> (M1-REST-09).</summary>
/// <remarks>
/// Every lookup goes through the access-controlled state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B): a
/// guild the bot is not a member of is <c>50001</c>, as for the sub-resources no probe observed. The state publishes the facts
/// (<see cref="MemberRemoved"/>, <see cref="BanAdded"/>, <see cref="BanRemoved"/>, <see cref="MessageDeleted"/>), which the Gateway translates.
/// Every route judges its body before the access (ADR 0005, amendment 05I).
/// Reading needs <c>BAN_MEMBERS</c> or <c>VIEW_AUDIT_LOG</c>, banning and unbanning <c>BAN_MEMBERS</c>, the bulk ban <c>MANAGE_GUILD</c>
/// too; the role hierarchy is judged by the state (ADR 0019, § 4).
/// </remarks>
internal static class BanRoutes
{
    private static RouteScope Guild(RequiredPermissions permissions) =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: permissions);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /guilds/{guild_id}/bans",
            ListBans,
            scope: Guild(RoutePermissions.ReadBans),
            queryReader: BanValidators.ReadListBansQuery
        ),
        RouteBinding.Of("GET /guilds/{guild_id}/bans/{user_id}", GetBan, scope: Guild(RoutePermissions.ReadBans)),
        RouteBinding.Of(
            "PUT /guilds/{guild_id}/bans/{user_id}",
            BanUser,
            BanValidators.ValidateBanUser,
            scope: Guild(RoutePermissions.BanMember)
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/bans/{user_id}", UnbanUser, scope: Guild(RoutePermissions.BanMember)),
        RouteBinding.Of("POST /guilds/{guild_id}/bulk-ban", BulkBan, BanValidators.ValidateBulkBan, scope: Guild(RoutePermissions.BulkBan)),
    ];

    private static RestResult ListBans(FakeRestRequest request)
    {
        var query = request.GetQueryPayload<ListBansQuery>();
        var result = request.State.ListGuildBans(StateCaller.Bot, request.Scope.Id, query.Limit, query.Before, query.After);
        return result.TryGetValue(out var bans)
            ? RestResult.Ok([.. bans.Select(BanWire.ToBan)], FakeDiscordJsonContext.Default.ListGuildBanResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetBan(FakeRestRequest request)
    {
        var result = request.State.GetGuildBan(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id"));
        return result.TryGetValue(out var ban)
            ? RestResult.Json(HttpStatusCode.OK, BanWire.ToBan(ban), FakeDiscordJsonContext.Default.GuildBanResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult BanUser(FakeRestRequest request)
    {
        var result = request.State.BanGuildUser(StateCaller.Bot, request.GetPayload<BanUserInput>());
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult UnbanUser(FakeRestRequest request)
    {
        var result = request.State.UnbanGuildUser(StateCaller.Bot, request.Scope.Id, request.GetRouteId("user_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult BulkBan(FakeRestRequest request)
    {
        var result = request.State.BulkBanGuildUsers(StateCaller.Bot, request.GetPayload<BulkBanInput>());
        return result.TryGetValue(out var banned)
            ? RestResult.Ok(BanWire.ToBulkBan(banned), FakeDiscordJsonContext.Default.BulkBanUsersResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }
}
