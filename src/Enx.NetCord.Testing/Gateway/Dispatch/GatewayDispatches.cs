using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// Translates a committed fact into zero, one or more dispatches (ADR 0009, § 5, step 2): a pure function, which reads
/// only the fact. One <c>&lt;Domain&gt;Dispatches.cs</c> file per domain: guilds (<see cref="GuildDispatches"/>, M3-02), channels, pins and
/// typing (<see cref="ChannelDispatches"/>), messages (<see cref="MessageDispatches"/>), reactions (<see cref="ReactionDispatches"/>) and the
/// current user (<see cref="UserDispatches"/>, M3-03A). The other facts wait for M3-03B.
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

            // Channels: guild channels and group DMs; a 1:1 DM produces nothing, nor does a recipient leaving a group DM (ADR 0014, § 5).
            ChannelCreated created => ChannelDispatches.CreateOf(created),
            ChannelUpdated updated => ChannelDispatches.UpdateOf(updated),
            ChannelDeleted deleted => ChannelDispatches.DeleteOf(deleted),
            ChannelPinsUpdated pins => [ChannelDispatches.PinsUpdateOf(pins)],
            TypingStarted typing => [ChannelDispatches.TypingStartOf(typing)],

            // Messages, ephemeral ones included (to the bot, without guild).
            MessageCreated created => [MessageDispatches.CreateOf(created)],
            MessageEdited edited => [MessageDispatches.UpdateOf(edited)],
            MessageDeleted deleted => [MessageDispatches.DeleteOf(deleted)],
            MessagesBulkDeleted deleted => [MessageDispatches.DeleteBulkOf(deleted)],

            ReactionAdded added => [ReactionDispatches.AddOf(added)],
            ReactionRemoved removed => [ReactionDispatches.RemoveOf(removed)],
            ReactionsCleared cleared => [ReactionDispatches.RemoveAllOf(cleared)],
            ReactionEmojiCleared cleared => [ReactionDispatches.RemoveEmojiOf(cleared)],

            UserUpdated updated => [UserDispatches.UpdateOf(updated)],
            _ => [],
        };
    }
}
