using System.Net;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Emojis;

/// <summary>The handlers of the emoji resource: the emojis of a guild (M4-REST-04A, M4-REST-04).</summary>
/// <remarks>
/// The <c>CREATE_GUILD_EXPRESSIONS</c> and <c>MANAGE_GUILD_EXPRESSIONS</c> permissions come with M4-REST-05: until then the bot may do
/// everything. The listing and the unit read write <c>user</c>; the creation and the change of a guild emoji do not (observed, UR-078).
/// </remarks>
internal static class EmojiRoutes
{
    private static RouteScope Guild => RouteScope.Guild(GuildAccessProfile.Denied);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /guilds/{guild_id}/emojis", ListGuildEmojis, scope: Guild),
        RouteBinding.Of("POST /guilds/{guild_id}/emojis", CreateGuildEmoji, EmojiValidators.ValidateCreateGuildEmoji, scope: Guild),
        RouteBinding.Of("GET /guilds/{guild_id}/emojis/{emoji_id}", GetGuildEmoji, scope: Guild),
        RouteBinding.Of(
            "PATCH /guilds/{guild_id}/emojis/{emoji_id}",
            ModifyGuildEmoji,
            EmojiValidators.ValidateModifyGuildEmoji,
            scope: Guild
        ),
        RouteBinding.Of("DELETE /guilds/{guild_id}/emojis/{emoji_id}", DeleteGuildEmoji, scope: Guild),
    ];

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
