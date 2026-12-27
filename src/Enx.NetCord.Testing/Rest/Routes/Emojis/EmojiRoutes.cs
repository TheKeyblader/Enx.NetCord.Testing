using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Emojis;

/// <summary>The handlers of the emoji resource: today the listing of a guild's emojis (M4-REST-04A).</summary>
/// <remarks>
/// The other routes of the guild and application emojis come with M4-REST-04, the <c>CREATE_GUILD_EXPRESSIONS</c> and
/// <c>MANAGE_GUILD_EXPRESSIONS</c> permissions with M4-REST-05: until then the bot may do everything and <c>user</c> is always written.
/// </remarks>
internal static class EmojiRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [RouteBinding.Of("GET /guilds/{guild_id}/emojis", ListGuildEmojis, scope: RouteScope.Guild(GuildAccessProfile.Denied))];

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
}
