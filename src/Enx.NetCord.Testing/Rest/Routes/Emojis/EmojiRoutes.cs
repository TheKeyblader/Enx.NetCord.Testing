using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Emojis;

/// <summary>The handlers of the emoji resource: the emojis of a guild and of the application (M4-REST-04A, M4-REST-04).</summary>
/// <remarks>
/// Creating a guild emoji takes <c>CREATE_GUILD_EXPRESSIONS</c>; changing and deleting one depend on who created it, which the state
/// operation judges (ADR 0019). The listing and the unit read write <c>user</c> when the bot's permissions show it; the creations and the
/// changes do not (observed for the guild emojis, UR-078, and the creation of an application emoji, UR-079; extrapolated to its change).
/// </remarks>
internal static class EmojiRoutes
{
    // The reads require nothing (they hide the creator instead); a change or a deletion is judged on the emoji, by the state operation.
    private static RouteScope Guild =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.None);

    private static RouteScope GuildCreation =>
        RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, permissions: RoutePermissions.CreateExpression);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/emojis", ListGuildEmojis, scope: Guild),
        RouteBinding.Of("POST /guilds/{guild_id}/emojis", CreateGuildEmoji, EmojiValidators.ValidateCreateGuildEmoji, scope: GuildCreation),
        RouteBinding.Of("GET /guilds/{guild_id}/emojis/{emoji_id}", GetGuildEmoji, scope: Guild),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/emojis/{emoji_id}",
            ModifyGuildEmoji,
            EmojiValidators.ValidateModifyGuildEmoji,
            scope: Guild
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/emojis/{emoji_id}", DeleteGuildEmoji, scope: Guild),
        RouteBinding.Of("GET /applications/{application_id}/emojis", ListApplicationEmojis, EmojiValidators.ValidateApplicationRoute),
        RouteBinding.Of(
            "POST /applications/{application_id}/emojis",
            CreateApplicationEmoji,
            EmojiValidators.ValidateCreateApplicationEmoji
        ),
        RouteBinding.Of(
            "GET /applications/{application_id}/emojis/{emoji_id}",
            GetApplicationEmoji,
            EmojiValidators.ValidateApplicationEmojiRoute
        ),
        RouteBinding.Of(
            "PATCH /applications/{application_id}/emojis/{emoji_id}",
            ModifyApplicationEmoji,
            EmojiValidators.ValidateModifyApplicationEmoji
        ),
        RouteBinding.Of(
            "DELETE /applications/{application_id}/emojis/{emoji_id}",
            DeleteApplicationEmoji,
            EmojiValidators.ValidateApplicationEmojiRoute
        ),
    ];

    private static RestResult ListApplicationEmojis(FakeRestRequest request)
    {
        var result = request.State.ListApplicationEmojis(StateCaller.Bot, request.GetPayload<ulong>());
        return result.TryGetValue(out var emojis)
            ? RestResult.Ok(
                new ApplicationEmojiListResponse { Items = [.. emojis.Select(emoji => EmojiWire.ToEmoji(emoji, withUser: true))] },
                FakeDiscordJsonContext.Default.ApplicationEmojiListResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult CreateApplicationEmoji(FakeRestRequest request)
    {
        var input = request.GetPayload<CreateApplicationEmojiInput>() with { CreatorId = request.Caller.UserId };
        return Render(request.State.CreateApplicationEmoji(StateCaller.Bot, input), HttpStatusCode.Created, withUser: false);
    }

    private static RestResult GetApplicationEmoji(FakeRestRequest request)
    {
        var route = request.GetPayload<ApplicationEmojiRoute>();
        return Render(
            request.State.GetApplicationEmoji(StateCaller.Bot, route.ApplicationId, route.EmojiId),
            HttpStatusCode.OK,
            withUser: true
        );
    }

    private static RestResult ModifyApplicationEmoji(FakeRestRequest request) =>
        Render(
            request.State.UpdateApplicationEmoji(StateCaller.Bot, request.GetPayload<UpdateApplicationEmojiInput>()),
            HttpStatusCode.OK,
            withUser: false
        );

    private static RestResult DeleteApplicationEmoji(FakeRestRequest request)
    {
        var route = request.GetPayload<ApplicationEmojiRoute>();
        var result = request.State.DeleteApplicationEmoji(StateCaller.Bot, route.ApplicationId, route.EmojiId);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult ListGuildEmojis(FakeRestRequest request)
    {
        var result = request.State.ListGuildEmojis(StateCaller.Bot, request.Scope.Id);
        return result.TryGetValue(out var emojis)
            ? RestResult.Ok(
                [.. emojis.Select(emoji => EmojiWire.ToEmoji(emoji, withUser: true))],
                FakeDiscordJsonContext.Default.ListEmojiResponse
            )
            : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult CreateGuildEmoji(FakeRestRequest request)
    {
        var input = request.GetPayload<CreateGuildEmojiInput>() with { CreatorId = request.Caller.UserId };
        return Render(request.State.CreateGuildEmoji(StateCaller.Bot, input), HttpStatusCode.Created, withUser: false);
    }

    private static RestResult GetGuildEmoji(FakeRestRequest request) =>
        Render(
            request.State.GetGuildEmoji(StateCaller.Bot, request.Scope.Id, request.GetRouteId("emoji_id")),
            HttpStatusCode.OK,
            withUser: true
        );

    private static RestResult ModifyGuildEmoji(FakeRestRequest request) =>
        Render(
            request.State.UpdateGuildEmoji(StateCaller.Bot, request.GetPayload<UpdateGuildEmojiInput>()),
            HttpStatusCode.OK,
            withUser: false
        );

    private static RestResult DeleteGuildEmoji(FakeRestRequest request)
    {
        var result = request.State.DeleteGuildEmoji(StateCaller.Bot, request.Scope.Id, request.GetRouteId("emoji_id"));
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }

    private static RestResult Render(StateResult<EmojiSnapshot> result, HttpStatusCode status, bool withUser) =>
        result.TryGetValue(out var emoji)
            ? RestResult.Json(status, EmojiWire.ToEmoji(emoji, withUser), FakeDiscordJsonContext.Default.EmojiResponse)
            : DiscordError.FromStateFailure(result.Failure);
}
