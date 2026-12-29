using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The poll vote dispatches (<c>gateway-events.mdx</c>, « Message Poll Vote Add / Remove »), under <c>GUILD_MESSAGE_POLLS</c> in a guild and
/// <c>DIRECT_MESSAGE_POLLS</c> outside one (<see cref="EventIntents"/>). They carry IDs only, so <c>MESSAGE_CONTENT</c> changes nothing to
/// them (hypothesis, UR-233). The end of a poll has no event of its own: an edited message, then a created one
/// (<see cref="MessageDispatches"/>).
/// </summary>
internal static class PollDispatches
{
    /// <summary>The event of a vote.</summary>
    public const string MessagePollVoteAdd = "MESSAGE_POLL_VOTE_ADD";

    /// <summary>The event of a removed vote.</summary>
    public const string MessagePollVoteRemove = "MESSAGE_POLL_VOTE_REMOVE";

    /// <summary>Translates a vote.</summary>
    /// <param name="added">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch AddOf(PollVoteAdded added) =>
        VoteOf(MessagePollVoteAdd, added.GuildId, added.ChannelId, added.MessageId, added.UserId, added.AnswerId);

    /// <summary>Translates a removed vote.</summary>
    /// <param name="removed">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch RemoveOf(PollVoteRemoved removed) =>
        VoteOf(MessagePollVoteRemove, removed.GuildId, removed.ChannelId, removed.MessageId, removed.UserId, removed.AnswerId);

    // Both events have the same fields.
    private static GatewayDispatch VoteOf(string eventName, ulong? guildId, ulong channelId, ulong messageId, ulong userId, int answerId)
    {
        var payload = new PollVotePayload
        {
            UserId = DispatchJson.Id(userId),
            ChannelId = DispatchJson.Id(channelId),
            MessageId = DispatchJson.Id(messageId),
            GuildId = DispatchJson.OptionalId(guildId),
            AnswerId = answerId,
        };
        return new(eventName, guildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.PollVotePayload));
    }
}
