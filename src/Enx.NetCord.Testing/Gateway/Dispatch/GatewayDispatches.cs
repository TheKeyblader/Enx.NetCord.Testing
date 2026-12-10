using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// Translates a committed fact into zero, one or more dispatches (ADR 0009, § 5, step 2): a pure function, which reads
/// only the fact. M3-02 translates the arrival of the bot in a guild (<c>GUILD_CREATE</c>, <see cref="GuildDispatches"/>);
/// M3-03 adds the other events, one <c>&lt;Domain&gt;Dispatches.cs</c> file per domain.
/// </summary>
internal static class GatewayDispatches
{
    /// <summary>Translates a fact.</summary>
    /// <param name="change">The committed fact.</param>
    /// <returns>The dispatches, in the order they are sent; empty for a fact without Discord event.</returns>
    public static IReadOnlyList<GatewayDispatch> Translate(StateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return change switch
        {
            // The bot joins a guild: created with it, or added later. Its MemberAdded produces nothing (hypothesis, UR-002).
            GuildCreated { Projection: { } guild } => [GuildDispatches.GuildCreateOf(guild)],
            BotJoinedGuild joined => [GuildDispatches.GuildCreateOf(joined.Guild)],
            _ => [],
        };
    }
}
