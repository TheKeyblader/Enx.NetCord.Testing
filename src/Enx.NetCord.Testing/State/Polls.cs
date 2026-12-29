namespace Enx.NetCord.Testing.State;

// The facts of the polls (ADR 0021, § 4). Neither is a change of the message: no MessageEdited goes with a vote.

/// <summary>A user voted for an answer of a poll: <c>MESSAGE_POLL_VOTE_ADD</c>.</summary>
/// <param name="Number">The change number.</param>
/// <param name="ChannelId">The channel of the message.</param>
/// <param name="GuildId">The guild of the channel, or <see langword="null"/> outside a guild.</param>
/// <param name="MessageId">The message with the poll.</param>
/// <param name="UserId">The voter.</param>
/// <param name="AnswerId">The answer voted for.</param>
internal sealed record PollVoteAdded(long Number, ulong ChannelId, ulong? GuildId, ulong MessageId, ulong UserId, int AnswerId)
    : StateChange(Number);

/// <summary>A user removed a vote from an answer of a poll: <c>MESSAGE_POLL_VOTE_REMOVE</c>.</summary>
/// <param name="Number">The change number.</param>
/// <param name="ChannelId">The channel of the message.</param>
/// <param name="GuildId">The guild of the channel, or <see langword="null"/> outside a guild.</param>
/// <param name="MessageId">The message with the poll.</param>
/// <param name="UserId">The voter.</param>
/// <param name="AnswerId">The answer the vote was for.</param>
internal sealed record PollVoteRemoved(long Number, ulong ChannelId, ulong? GuildId, ulong MessageId, ulong UserId, int AnswerId)
    : StateChange(Number);
