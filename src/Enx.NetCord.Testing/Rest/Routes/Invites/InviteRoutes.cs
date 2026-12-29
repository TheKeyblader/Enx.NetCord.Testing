using System.Collections.Immutable;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Invites;

/// <summary>The handlers of the invite resource: <c>/channels/{channel_id}/invites</c>, <c>/guilds/{guild_id}/invites</c> and <c>/invites/{code}</c> (M4-REST-03).</summary>
/// <remarks>
/// Every lookup goes through the state operations with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B): the routes under a channel or a
/// guild resolve it, access included (amendments 05C and 05I of ADR 0005, <c>10003</c>/<c>10004</c>/<c>50001</c>), and judge the permission
/// their binding declares (ADR 0019, <c>50013</c>); <c>GET /invites/{code}</c> is public and <c>DELETE /invites/{code}</c> needs the bot to be
/// a member of the guild of the invite with <c>MANAGE_CHANNELS</c> in its channel or <c>MANAGE_GUILD</c>. The state publishes
/// <see cref="InviteCreated"/> and <see cref="InviteDeleted"/>, which the Gateway translates. The <c>/invites/{code}/target-users</c> routes
/// are not served yet.
/// </remarks>
internal static class InviteRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "GET /channels/{channel_id}/invites",
            ListChannelInvites,
            InviteValidators.ValidateScopeId,
            scope: RouteScope.Channel(permissions: RoutePermissions.ManageChannels)
        ),
        RouteBinding.Of(
            "POST /channels/{channel_id}/invites",
            CreateChannelInvite,
            InviteValidators.ValidateCreateInvite,
            scope: RouteScope.Channel(permissions: RoutePermissions.CreateInvite)
        ),
        RouteBinding.Of(
            "GET /guilds/{guild_id}/invites",
            ListGuildInvites,
            scope: RouteScope.Guild(
                GuildAccessProfile.Denied,
                RouteScopeOrder.AfterValidation,
                permissions: RoutePermissions.ListGuildInvites
            )
        ),
        RouteBinding.Of("GET /invites/{code}", GetInvite, InviteValidators.ValidateGetInvite),
        RouteBinding.Of("DELETE /invites/{code}", DeleteInvite, InviteValidators.ValidateDeleteInvite),
    ];

    private static RestResult ListChannelInvites(FakeRestRequest request) =>
        RenderList(request.State.ListChannelInvites(StateCaller.Bot, request.GetPayload<ulong>()));

    private static RestResult ListGuildInvites(FakeRestRequest request) =>
        RenderList(request.State.ListGuildInvites(StateCaller.Bot, request.Scope.Id));

    private static RestResult CreateChannelInvite(FakeRestRequest request)
    {
        var result = request.State.CreateChannelInvite(StateCaller.Bot, request.GetPayload<CreateInviteInput>());
        return result.TryGetValue(out var details)
            ? RestResult.Ok(
                InviteWire.ToInvite(details, withMetadata: true, withCounts: false),
                FakeDiscordJsonContext.Default.GuildInviteResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    // GET /invites/{code} is the one read that does not carry the metadata (uses, max_uses, temporary, created_at): hypothesis, UR to confirm.
    private static RestResult GetInvite(FakeRestRequest request)
    {
        var query = request.GetPayload<GetInviteRequest>();
        var result = request.State.GetInvite(StateCaller.Bot, query.Code);
        return result.TryGetValue(out var details)
            ? RestResult.Ok(
                InviteWire.ToInvite(details, withMetadata: false, withCounts: query.WithCounts),
                FakeDiscordJsonContext.Default.GuildInviteResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult DeleteInvite(FakeRestRequest request)
    {
        var result = request.State.DeleteInvite(StateCaller.Bot, request.GetPayload<string>());
        return result.TryGetValue(out var details)
            ? RestResult.Ok(
                InviteWire.ToInvite(details, withMetadata: true, withCounts: false),
                FakeDiscordJsonContext.Default.GuildInviteResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult RenderList(StateResult<ImmutableArray<InviteDetails>> result) =>
        result.TryGetValue(out var invites)
            ? RestResult.Ok(
                [.. invites.Select(invite => InviteWire.ToInvite(invite, withMetadata: !invite.MetadataHidden, withCounts: false))],
                FakeDiscordJsonContext.Default.ListGuildInviteResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
}
