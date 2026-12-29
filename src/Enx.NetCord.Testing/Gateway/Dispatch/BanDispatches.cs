using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The ban dispatches (<c>gateway-events.mdx</c>, « Guild Ban Add / Remove »), under <c>GUILD_MODERATION</c>: <c>guild_id</c> and the user. The
/// docs send them only to a bot with <c>BAN_MEMBERS</c> or <c>VIEW_AUDIT_LOG</c>: without one of them the state does not queue the fact
/// (ADR 0019, § 7), so nothing is judged here. A ban of a member comes after its <c>GUILD_MEMBER_REMOVE</c> and before the purge
/// (<c>MESSAGE_DELETE</c>, <c>MESSAGE_DELETE_BULK</c>), in the order of the facts (hypothesis, UR-027); a re-ban sends nothing.
/// </summary>
internal static class BanDispatches
{
    /// <summary>The event of a banned user.</summary>
    public const string GuildBanAdd = "GUILD_BAN_ADD";

    /// <summary>The event of a lifted ban.</summary>
    public const string GuildBanRemove = "GUILD_BAN_REMOVE";

    /// <summary>Translates a new ban.</summary>
    /// <param name="added">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch AddOf(BanAdded added) => Of(GuildBanAdd, added.Ban, added.User);

    /// <summary>Translates a lifted ban.</summary>
    /// <param name="removed">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveOf(BanRemoved removed) => Of(GuildBanRemove, removed.Ban, removed.User);

    private static GatewayDispatch Of(string eventName, BanSnapshot ban, UserSnapshot user)
    {
        var payload = new GuildUserEventPayload { GuildId = DispatchJson.Id(ban.GuildId), User = UserWire.ToUser(user) };
        return new(eventName, ban.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildUserEventPayload));
    }
}
