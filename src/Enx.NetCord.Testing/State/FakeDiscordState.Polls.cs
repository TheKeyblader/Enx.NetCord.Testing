using System.Collections.Immutable;
using System.Globalization;

namespace Enx.NetCord.Testing.State;

// Polls (ADR 0021): votes, end, the result message and the voters. A poll is part of its message (MessageEntity.Poll and PollVotes); the
// state only indexes those that have not ended, for the deadline pass (FakeDiscordState.Deadlines.cs).
internal sealed partial class FakeDiscordState
{
    // message.mdx, "Message Types": POLL_RESULT.
    private const int PollResultMessageType = 46;

    // The messages whose poll has not ended, by expiry then by message ID: the deadline pass reads the minimum only.
    private readonly SortedSet<(DateTimeOffset Expiry, ulong MessageId)> _openPolls = [];

    // Call for every new message once it is in _messages: without effect for a message without a poll. Call only under the lock.
    private void TrackPollUnderLock(MessageEntity message)
    {
        if (message.Poll is { Ended: false } poll)
        {
            _openPolls.Add((poll.Expiry, message.Id));
        }
    }

    // The only removal from _messages: a removed message is no open poll any more. The index of its channel is the caller's to update.
    // Call only under the lock.
    private void ForgetMessageUnderLock(ulong messageId)
    {
        if (_messages.Remove(messageId, out var message) && message.Poll is { } poll)
        {
            _openPolls.Remove((poll.Expiry, messageId));
        }
    }

    /// <summary>
    /// Records the vote of a user for an answer and publishes <see cref="PollVoteAdded"/>; <see langword="false"/>, with nothing written,
    /// when the user already voted for that answer. Refusals, in order: the channel, the message
    /// (<see cref="StateFailureKind.UnknownMessage"/>), a message without a poll (<see cref="StateFailureKind.NotAPollMessage"/>), an ended
    /// poll (<see cref="StateFailureKind.PollExpired"/>), an archived thread (<see cref="StateFailureKind.ThreadArchived"/>), an answer the
    /// poll does not have (<see cref="StateFailureKind.UnknownPollAnswer"/>), the user (<see cref="StateFailureKind.UnknownUser"/>, a bot
    /// <see cref="StateFailureKind.PollVoterIsBot"/>, one who may not act in the channel
    /// <see cref="StateFailureKind.NotChannelRecipient"/>), then a second answer of a single-choice poll
    /// (<see cref="StateFailureKind.PollSingleAnswer"/>). A vote is no activity of a thread and joins nobody to it.
    /// </summary>
    internal StateResult<bool> AddPollVote(StateCaller caller, ulong channelId, ulong messageId, int answerId, ulong userId)
    {
        lock (_gate)
        {
            var found = ResolvePollVoteUnderLock(caller, channelId, messageId, answerId, userId, adds: true);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (channel, message) = target;
            var votes = message.PollVotes!;
            if (votes[answerId - 1].Contains(userId))
            {
                return false;
            }

            if (!message.Poll!.AllowMultiselect && Array.FindIndex(votes, voters => voters.Contains(userId)) is >= 0 and var other)
            {
                return new StateFailure(StateFailureKind.PollSingleAnswer, messageId, Index: other + 1);
            }

            votes[answerId - 1].Add(userId);
            Publish(new PollVoteAdded(NextChangeNumber(), channel.Id, channel.GuildId, messageId, userId, answerId));
            return true;
        }
    }

    /// <summary>
    /// Removes the vote of a user from an answer and publishes <see cref="PollVoteRemoved"/>; <see langword="false"/>, with nothing written,
    /// when the user has no vote there. Refusals as <see cref="AddPollVote"/>, without the single choice, and with the rule of the removal of a
    /// reaction in a thread (<c>CheckThreadMessagesRemovableUnderLock</c>).
    /// </summary>
    internal StateResult<bool> RemovePollVote(StateCaller caller, ulong channelId, ulong messageId, int answerId, ulong userId)
    {
        lock (_gate)
        {
            var found = ResolvePollVoteUnderLock(caller, channelId, messageId, answerId, userId, adds: false);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (channel, message) = target;
            if (!message.PollVotes![answerId - 1].Remove(userId))
            {
                return false;
            }

            Publish(new PollVoteRemoved(NextChangeNumber(), channel.Id, channel.GuildId, messageId, userId, answerId));
            return true;
        }
    }

    /// <summary>
    /// Ends a poll now: <c>expiry</c> becomes the current instant, the message is announced as edited (its <c>edited_timestamp</c> does not
    /// move) and a poll result message follows. Returns the message after its end. Refusals, in order: the channel, the message
    /// (<see cref="StateFailureKind.UnknownMessage"/>), a message without a poll (<see cref="StateFailureKind.NotAPollMessage"/>), the
    /// <see cref="StateCaller.Bot"/> caller on a message it did not write, a webhook message included
    /// (<see cref="StateFailureKind.CannotEditOtherAuthor"/>), then an ended poll (<see cref="StateFailureKind.PollExpired"/>). No permission
    /// is judged, and an archived or locked thread refuses nothing (hypothesis, UR-233).
    /// </summary>
    internal StateResult<MessageSnapshot> EndPoll(StateCaller caller, ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (!TryGetMessage(caller, channelId, messageId, ref instant, out var channel, out var message, out var failure))
            {
                return AsMissingPoll(failure);
            }

            if (message.Poll is not { } poll)
            {
                return new StateFailure(StateFailureKind.NotAPollMessage, messageId);
            }

            if (caller == StateCaller.Bot && message.AuthorId != _botId)
            {
                return new StateFailure(StateFailureKind.CannotEditOtherAuthor, messageId);
            }

            if (poll.Ended)
            {
                return new StateFailure(StateFailureKind.PollExpired, messageId);
            }

            EndPollUnderLock(message, instant ?? ReadClock(), early: true);
            return Snapshot(message, channel.GuildId);
        }
    }

    /// <summary>
    /// The voters of an answer, by ascending user ID, strictly after <paramref name="after"/> (<c>GET …/polls/…/answers/…</c>); empty for an
    /// answer the poll does not have. A message without a poll is an unknown message (<see cref="StateFailureKind.UnknownMessage"/>).
    /// </summary>
    internal StateResult<ImmutableArray<UserSnapshot>> ListPollVoters(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        int answerId,
        ulong? after,
        int limit
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            if (!TryGetMessage(caller, channelId, messageId, out _, out var message, out var failure))
            {
                return AsMissingPoll(failure) is var missing && missing.Kind == StateFailureKind.NotAPollMessage
                    ? new StateFailure(StateFailureKind.UnknownMessage, messageId)
                    : failure;
            }

            if (message.PollVotes is not { } votes)
            {
                return new StateFailure(StateFailureKind.UnknownMessage, messageId);
            }

            if (answerId < 1 || answerId > votes.Length)
            {
                return ImmutableArray<UserSnapshot>.Empty;
            }

            return votes[answerId - 1]
                .Where(id => after is not { } floor || id > floor)
                .Take(limit)
                .Select(id => _users[id].ToSnapshot())
                .ToImmutableArray();
        }
    }

    /// <summary>The messages whose poll has not ended, by expiry then by ID: the index the deadline pass reads. Runs no pass.</summary>
    internal ImmutableArray<ulong> FindOpenPolls()
    {
        lock (_gate)
        {
            return [.. _openPolls.Select(open => open.MessageId)];
        }
    }

    // The starter message of a thread, which the lookup refuses as a system message, exists and has no poll.
    private static StateFailure AsMissingPoll(StateFailure failure) =>
        failure.Kind == StateFailureKind.CannotExecuteOnSystemMessage ? failure with { Kind = StateFailureKind.NotAPollMessage } : failure;

    // Everything a vote and its removal check before they write. Call only under the lock.
    private StateResult<(ChannelEntity Channel, MessageEntity Message)> ResolvePollVoteUnderLock(
        StateCaller caller,
        ulong channelId,
        ulong messageId,
        int answerId,
        ulong userId,
        bool adds
    )
    {
        if (!TryGetMessage(caller, channelId, messageId, out var channel, out var message, out var failure))
        {
            return AsMissingPoll(failure);
        }

        if (message.Poll is not { } poll)
        {
            return new StateFailure(StateFailureKind.NotAPollMessage, messageId);
        }

        if (poll.Ended)
        {
            return new StateFailure(StateFailureKind.PollExpired, messageId);
        }

        // The rule of the reactions (ADR 0020, § 5): no new vote in an archived thread, and a removal is closed only once it is locked too.
        if ((adds ? CheckThreadNotArchived(channel) : CheckThreadMessagesRemovableUnderLock(caller, channel)) is { } closed)
        {
            return closed;
        }

        if (answerId < 1 || answerId > poll.Answers.Length)
        {
            return new StateFailure(StateFailureKind.UnknownPollAnswer, messageId, Limit: poll.Answers.Length);
        }

        if (!_users.TryGetValue(userId, out var user))
        {
            return new StateFailure(StateFailureKind.UnknownUser, userId);
        }

        if (user.IsBot)
        {
            return new StateFailure(StateFailureKind.PollVoterIsBot, userId);
        }

        if (!MayActIn(channel, userId))
        {
            return new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
        }

        return (channel, message);
    }

    // The end of a poll, shared by the expire route, the seed and the deadline pass: the message is edited, then its result is created. The ID
    // of the result is allocated before anything is written. Call only under the lock, with a poll that has not ended.
    private void EndPollUnderLock(MessageEntity pollMessage, DateTimeOffset now, bool early)
    {
        var channel = _channels[pollMessage.ChannelId];
        var poll = pollMessage.Poll!;
        var resultId = ResolveNewId(null, now);
        _assigned.Add(resultId);

        _openPolls.Remove((poll.Expiry, pollMessage.Id));
        pollMessage.Poll = poll with { Ended = true, Expiry = early ? now : poll.Expiry };
        Publish(
            new MessageEdited(
                NextChangeNumber(),
                Snapshot(pollMessage, channel.GuildId),
                AuthorOf(pollMessage),
                AuthorMemberOf(channel, pollMessage.AuthorId)
            )
        );

        // Not CreateMessage: no author is checked, and in a thread the result joins nobody, unarchives nothing and is no activity.
        var result = new MessageEntity(resultId, channel.Id, pollMessage.AuthorId, NextOrdinal())
        {
            Type = PollResultMessageType,
            Reference = new MessageReferenceValue(pollMessage.Id, channel.Id, channel.GuildId),

            // The identity the poll was sent with, whatever became of the webhook since.
            Webhook = pollMessage.Webhook,
        };
        result.Embeds.Add(PollResultEmbed(pollMessage));
        if (pollMessage.Webhook is null)
        {
            result.MentionUserIds.Add(pollMessage.AuthorId);
        }

        IndexMessageUnderLock(channel, result);
        Publish(
            new MessageCreated(
                NextChangeNumber(),
                Snapshot(result, channel.GuildId),
                AuthorOf(result),
                result.Webhook is null ? AuthorMemberOf(channel, result.AuthorId) : null
            )
        );
    }

    // The poll_result embed (message.mdx, "Poll Result Embed Fields"): the victor fields only when one answer alone has the most votes.
    private static EmbedValue PollResultEmbed(MessageEntity pollMessage)
    {
        var poll = pollMessage.Poll!;
        var counts = pollMessage.PollVotes!.Select(voters => voters.Count).ToArray();
        var most = counts.Max();
        var fields = ImmutableArray.CreateBuilder<EmbedFieldValue>();
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                fields.Add(new EmbedFieldValue(name, value, Inline: false));
            }
        }

        Add("poll_question_text", poll.Question);
        Add("victor_answer_votes", most.ToString(CultureInfo.InvariantCulture));
        Add("total_votes", counts.Sum().ToString(CultureInfo.InvariantCulture));
        if (most > 0 && counts.Count(count => count == most) == 1)
        {
            var victor = poll.Answers[Array.IndexOf(counts, most)];
            Add("victor_answer_id", victor.AnswerId.ToString(CultureInfo.InvariantCulture));
            Add("victor_answer_text", victor.Text);
            Add("victor_answer_emoji_id", victor.Emoji?.Id?.ToString(CultureInfo.InvariantCulture));
            Add("victor_answer_emoji_name", victor.Emoji?.Name);
            Add("victor_answer_emoji_animated", victor.Emoji is { Animated: true } ? "true" : null);
        }

        return new EmbedValue(null, null, null, null, null, null, null, null, null, fields.ToImmutable()) { Type = "poll_result" };
    }

    // The pass of the polls: every due one ends, by expiry then by message ID. The clock is read only when a poll is open. It does not run
    // while a BotViewCommit is open: it ran when the commit opened, and the facts of an end must not wait for the view of after the commit.
    // Call only under the lock.
    private void EndDuePollsUnderLock(ref DateTimeOffset? now)
    {
        if (_botViewCommit is not null || _openPolls.Count == 0)
        {
            return;
        }

        var instant = now ??= ReadClock();
        while (_openPolls.Count > 0 && _openPolls.Min.Expiry <= instant)
        {
            EndPollUnderLock(_messages[_openPolls.Min.MessageId], instant, early: false);
        }
    }
}
