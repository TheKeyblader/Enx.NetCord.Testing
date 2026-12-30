using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.AuditLog;

/// <summary>The handler of <c>GET /guilds/{guild_id}/audit-logs</c> (ADR 0023).</summary>
/// <remarks>
/// It needs <c>VIEW_AUDIT_LOG</c>. The entries are written by the operations of the other families, each in its own commit.
/// </remarks>
internal static class AuditLogRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /guilds/{guild_id}/audit-logs",
            ListAuditLog,
            scope: RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.ViewAuditLog),
            queryReader: AuditLogValidators.ReadListQuery
        ),
    ];

    private static RestResult ListAuditLog(FakeRestRequest request)
    {
        var result = request.State.ListAuditLog(StateCaller.Bot, request.Scope.Id, request.GetQueryPayload<AuditLogQuery>());
        return result.TryGetValue(out var page)
            ? RestResult.Ok(AuditLogWire.ToAuditLog(page), FakeDiscordJsonContext.Default.GuildAuditLogResponse)
            : DiscordError.FromStateFailure(result.Failure);
    }
}
