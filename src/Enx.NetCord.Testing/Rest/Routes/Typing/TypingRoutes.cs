using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Typing;

/// <summary>The handler of <c>POST /channels/{channel_id}/typing</c>.</summary>
/// <remarks>
/// The docs answer <c>204</c> (the spec also lists a <c>200</c> with an empty object, which Discord does not send). The channel is
/// resolved with <see cref="StateCaller.Bot"/> (ADR 0004, amendment 04B). In a guild the bot needs <c>SEND_MESSAGES</c> (403 <c>50013</c>;
/// a hypothesis, ADR 0019). Every channel type is accepted (UR-017). The state publishes a <see cref="TypingStarted"/> fact, which the Gateway turns
/// into <c>TYPING_START</c>.
/// </remarks>
internal static class TypingRoutes
{
    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of(
            "POST /channels/{channel_id}/typing",
            Trigger,
            scope: RouteScope.Channel(permissions: RoutePermissions.TriggerTyping)
        ),
    ];

    private static RestResult Trigger(FakeRestRequest request)
    {
        var result = request.State.TriggerTyping(StateCaller.Bot, request.Scope.Id, request.Caller.UserId);
        return result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);
    }
}
