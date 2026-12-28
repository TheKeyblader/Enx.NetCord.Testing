using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Stickers;

/// <summary>The handlers of the sticker resource: the stickers of a guild, a sticker by its ID, the sticker packs (M4-REST-04).</summary>
/// <remarks>
/// Creating a sticker takes <c>CREATE_GUILD_EXPRESSIONS</c>; changing and deleting one depend on who created it, which the state
/// operation judges (ADR 0019). Every route writes <c>user</c> (hypothesis, UR-080), the reads of a guild only when the bot's permissions
/// show it. The fake has no standard sticker and no pack.
/// </remarks>
internal static class StickerRoutes
{
    // The reads require nothing (they hide the creator instead); a change or a deletion is judged on the sticker, by the state operation.
    private static RouteScope Guild =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    private static RouteScope GuildCreation =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.CreateExpression);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/stickers", ListGuildStickers, scope: Guild),
        RouteBinding.Of(
            "POST /guilds/{guild_id}/stickers",
            CreateGuildSticker,
            StickerValidators.ValidateCreateGuildSticker,
            scope: GuildCreation
        ),
        RouteBinding.Of("GET /guilds/{guild_id}/stickers/{sticker_id}", GetGuildSticker, scope: Guild),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/stickers/{sticker_id}",
            ModifyGuildSticker,
            StickerValidators.ValidateModifyGuildSticker,
            scope: Guild
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/stickers/{sticker_id}", DeleteGuildSticker, scope: Guild),
        RouteBinding.Of("GET /stickers/{sticker_id}", GetSticker, StickerValidators.ValidateStickerRoute),
        RouteBinding.Of("GET /sticker-packs", ListStickerPacks),
        RouteBinding.Of("GET /sticker-packs/{pack_id}", GetStickerPack, StickerValidators.ValidatePackRoute),
    ];

    private static RestResult ListGuildStickers(FakeRestRequest request)
    {
        var result = request.State.ListGuildStickers(StateCaller.Bot, request.Scope.Id);
        return result.TryGetValue(out var stickers)
            ? RestResult.Ok(
                [.. stickers.Select(sticker => StickerWire.ToSticker(sticker, withUser: true))],
                FakeDiscordJsonContext.Default.ListGuildStickerResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult CreateGuildSticker(FakeRestRequest request)
    {
        var input = request.GetPayload<CreateGuildStickerInput>() with { CreatorId = request.Caller.UserId };
        return Render(request.State.CreateGuildSticker(StateCaller.Bot, input), HttpStatusCode.Created);
    }

    private static RestResult GetGuildSticker(FakeRestRequest request) =>
        Render(request.State.GetGuildSticker(StateCaller.Bot, request.Scope.Id, request.GetRouteId("sticker_id")), HttpStatusCode.OK);

    private static RestResult ModifyGuildSticker(FakeRestRequest request) =>
        Render(request.State.UpdateGuildSticker(StateCaller.Bot, request.GetPayload<UpdateGuildStickerInput>()), HttpStatusCode.OK);

    private static RestResult DeleteGuildSticker(FakeRestRequest request)
    {
        var result = request.State.DeleteGuildSticker(StateCaller.Bot, request.Scope.Id, request.GetRouteId("sticker_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult GetSticker(FakeRestRequest request) =>
        Render(request.State.GetSticker(StateCaller.Bot, request.GetPayload<ulong>()), HttpStatusCode.OK);

    private static RestResult ListStickerPacks(FakeRestRequest request) =>
        RestResult.Ok(
            new StickerPackCollectionResponse { StickerPacks = [] },
            FakeDiscordJsonContext.Default.StickerPackCollectionResponse
        );

    private static RestResult GetStickerPack(FakeRestRequest request) => DiscordError.UnknownStickerPack();

    private static RestResult Render(StateResult<StickerSnapshot> result, HttpStatusCode status) =>
        result.TryGetValue(out var sticker)
            ? RestResult.Json(status, StickerWire.ToSticker(sticker, withUser: true), FakeDiscordJsonContext.Default.GuildStickerResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
