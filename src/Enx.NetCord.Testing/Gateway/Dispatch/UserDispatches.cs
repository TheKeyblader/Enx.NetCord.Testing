using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The user dispatches (<c>gateway-events.mdx</c>, « User Update »): <c>USER_UPDATE</c> carries the current user, as
/// <c>GET /users/@me</c> renders it, and needs no intent.
/// </summary>
internal static class UserDispatches
{
    /// <summary>The event of a change of the current user.</summary>
    public const string UserUpdate = "USER_UPDATE";

    /// <summary>
    /// Translates a changed user. Only the bot's own profile changes in the fake (<c>PATCH /users/@me</c>), which is what the event is about
    /// (« Sent when properties about the current bot's user change »).
    /// </summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch, without guild (shard 0).</returns>
    public static GatewayDispatch UpdateOf(UserUpdated updated) =>
        new(
            UserUpdate,
            null,
            JsonSerializer.SerializeToUtf8Bytes(UserWire.ToCurrentUser(updated.User), FakeDiscordJsonContext.Default.CurrentUserResponse)
        );
}
