using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

internal sealed partial class FakeDiscordState
{
    /// <summary>The number of messages Discord allows to pin in one channel (<c>30003</c> beyond it; the docs give 250).</summary>
    internal const int MaxPinsPerChannel = 250;

    private const int ChannelPinnedMessageType = 6;

    // ----- Pins -----------------------------------------------------------------------------

    /// <summary>
    /// Pins a message; only a default message (type 0) or a reply (type 19) can be pinned, any other type is refused with
    /// <see cref="StateFailureKind.CannotExecuteOnSystemMessage"/> (<c>50021</c>; observed for the system message of a pin, UR-017, a
    /// hypothesis for the other types). Idempotent (observed, UR-017): an already pinned message succeeds, commits nothing and
    /// creates no system message. A new pin commits, in this order, a <see cref="MessageEdited"/> (the <c>pinned</c> flag changed, as
    /// Discord fires <c>MESSAGE_UPDATE</c>), a <see cref="ChannelPinsUpdated"/> and a <see cref="MessageCreated"/> for the
    /// <c>CHANNEL_PINNED_MESSAGE</c> system message (type 6) that points at the pinned one and is authored by <paramref name="userId"/>.
    /// The pin counts in the channel's <c>last_message_id</c> like any message. The bot needs
    /// <c>PIN_MESSAGES</c> (<see cref="RoutePermissions.PinMessage"/>), judged after its access and before the message. The other checks run in this order, as for <see cref="AddReaction"/>: the message and its type, the user
    /// (<see cref="StateFailureKind.UnknownUser"/>), the participants of a private channel (<see cref="StateFailureKind.NotChannelRecipient"/>),
    /// idempotence, then <see cref="StateFailureKind.MaxPins"/>. In a thread, after the message and before its type: an archived one refuses
    /// the pin (<see cref="StateFailureKind.ThreadArchived"/>), and so does a locked one to the bot without <c>MANAGE_THREADS</c>
    /// (<see cref="StateFailureKind.ThreadLocked"/>).
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message to pin.</param>
    /// <param name="userId">The user who pins, which must exist.</param>
    /// <returns><see langword="true"/> when the message is newly pinned, <see langword="false"/> when it already was.</returns>
    internal StateResult<bool> PinMessage(StateCaller caller, ulong channelId, ulong messageId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (
                !TryGetMessage(
                    caller,
                    channelId,
                    messageId,
                    ref instant,
                    out var channel,
                    out var message,
                    out var failure,
                    RoutePermissions.PinMessage
                )
            )
            {
                return failure;
            }

            if (CheckThreadMessagesWritableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            if (message.Type is not (0 or ReplyMessageType))
            {
                // Only a default message or a reply can be pinned: the system messages (join, pin, boost…) cannot (hypothesis, pending user review).
                return new StateFailure(StateFailureKind.CannotExecuteOnSystemMessage, message.Id);
            }

            if (!_users.TryGetValue(userId, out var pinner))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            if (!MayActIn(channel, userId))
            {
                // In a private channel only its participants act: the recipients, and the bot where it is part of it (ADR 0014, amendment
                // 14B). REST is always the bot and stops at the access check in a channel without it, so only the seed meets this.
                return new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
            }

            if (message.PinnedAt is not null)
            {
                return false;
            }

            if (CountPins(channel.Id) >= MaxPinsPerChannel)
            {
                return new StateFailure(StateFailureKind.MaxPins, channel.Id);
            }

            var now = instant ?? ReadClock();
            // Drawn before the first write: a generator which fails leaves the message unpinned and publishes nothing.
            var systemId = ResolveNewId(null, now);
            var entry = PreparePinAuditUnderLock(channel, message, AuditLogAction.MessagePin, now);
            var pinnedAt = NextPinTime(channel, now);
            message.PinnedAt = pinnedAt;
            channel.LastPinTimestamp = pinnedAt;

            PublishMessageEdited(channel, message);
            Publish(new ChannelPinsUpdated(NextChangeNumber(), channel.GuildId, channel.Id, pinnedAt));

            _assigned.Add(systemId);
            var system = new MessageEntity(systemId, channel.Id, pinner.Id, NextOrdinal())
            {
                Type = ChannelPinnedMessageType,
                Reference = new MessageReferenceValue(message.Id, channel.Id, channel.GuildId),
            };
            JoinAsAuthorUnderLock(channel, pinner.Id, now);
            _messages.Add(systemId, system);
            channel.MessageIds.Add(systemId);
            if (channel.LastMessageId is not { } lastId || systemId > lastId)
            {
                channel.LastMessageId = systemId;
            }

            channel.Thread?.LastActivityAt = now;
            Publish(
                new MessageCreated(
                    NextChangeNumber(),
                    Snapshot(system, channel.GuildId),
                    pinner.ToSnapshot(),
                    AuthorMemberOf(channel, pinner.Id)
                )
            );
            RecordAuditUnderLock(entry);
            return true;
        }
    }

    /// <summary>
    /// Unpins a message; the system message of the pin stays. Both cases succeed and commit two facts, in the order of one observation of
    /// Discord (which does not keep a stable order, UR-017). Unpinning a pinned message commits a <see cref="ChannelPinsUpdated"/> then a
    /// <see cref="MessageEdited"/>; unpinning a message that is not pinned commits a <see cref="MessageEdited"/> then a
    /// <see cref="ChannelPinsUpdated"/>. Both compute the channel's <c>last_pin_timestamp</c> again from the pins that remain (observed as the
    /// value of the dispatch, UR-143; that a message which was not pinned also changes the stored value is an extrapolation). Neither touches
    /// <c>edited_timestamp</c>. An archived or locked thread refuses it as it refuses a pin (hypothesis). Only the unpin of a pinned message
    /// writes an audit log entry: the other changes nothing.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message to unpin.</param>
    /// <returns><see langword="true"/> when the message was pinned, <see langword="false"/> when it was not.</returns>
    internal StateResult<bool> UnpinMessage(StateCaller caller, ulong channelId, ulong messageId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            if (
                !TryGetMessage(
                    caller,
                    channelId,
                    messageId,
                    ref instant,
                    out var channel,
                    out var message,
                    out var failure,
                    RoutePermissions.PinMessage
                )
            )
            {
                return failure;
            }

            if (CheckThreadMessagesWritableUnderLock(caller, channel) is { } closed)
            {
                return closed;
            }

            if (message.PinnedAt is null)
            {
                PublishMessageEdited(channel, message);
                RefreshLastPinTimestamp(channel);
                Publish(new ChannelPinsUpdated(NextChangeNumber(), channel.GuildId, channel.Id, channel.LastPinTimestamp));
                return false;
            }

            var entry = PreparePinAuditUnderLock(channel, message, AuditLogAction.MessageUnpin, instant);
            message.PinnedAt = null;
            RefreshLastPinTimestamp(channel);

            Publish(new ChannelPinsUpdated(NextChangeNumber(), channel.GuildId, channel.Id, channel.LastPinTimestamp));
            PublishMessageEdited(channel, message);
            RecordAuditUnderLock(entry);
            return true;
        }
    }

    // The MESSAGE_PIN or MESSAGE_UNPIN entry of a pin that changes, none in a DM. The target is the author of the message (hypothesis,
    // UR-244). Call only under the lock.
    private AuditDraft? PreparePinAuditUnderLock(ChannelEntity channel, MessageEntity message, int action, DateTimeOffset? instant) =>
        channel.GuildId is { } guildId
            ? PrepareAuditUnderLock(_guilds[guildId], action, message.AuthorId, instant, new(ChannelId: channel.Id, MessageId: message.Id))
            : null;

    // The most recent pin still in the channel, or null: call under the lock, from an unpin only. Deleting a pinned message leaves the stored
    // date as it is (observed, UR-143), so it may be newer than every remaining pin until the next unpin.
    private void RefreshLastPinTimestamp(ChannelEntity channel) =>
        channel.LastPinTimestamp = channel.MessageIds.Select(id => _messages[id].PinnedAt).Max();

    // The message as it is now, for a change of its pinned flag: call under the lock.
    private void PublishMessageEdited(ChannelEntity channel, MessageEntity message) =>
        Publish(
            new MessageEdited(
                NextChangeNumber(),
                Snapshot(message, channel.GuildId),
                AuthorOf(message),
                AuthorMemberOf(channel, message.AuthorId)
            )
        );

    /// <summary>
    /// Lists the pins of a channel, newest pin first (by pin time, then by message ID). <paramref name="before"/> is exclusive.
    /// A channel without chat (a category, a forum) has no message, so it answers an empty page (observed, UR-017; a media channel by
    /// extrapolation). In a guild, the <see cref="StateCaller.Bot"/> caller without <c>READ_MESSAGE_HISTORY</c> gets an empty page
    /// (<c>message.mdx</c>, "no pins will be returned"): a rule of this operation, not a refusal.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="before">The exclusive upper bound on the pin time, or <see langword="null"/>.</param>
    /// <param name="limit">The maximum number of pins.</param>
    /// <returns>The page.</returns>
    internal StateResult<PinPage> ListPins(StateCaller caller, ulong channelId, DateTimeOffset? before, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ReadHistory) is not null)
            {
                return new PinPage([], false);
            }

            var pins = channel
                .MessageIds.Select(id => _messages[id])
                .Where(message => message.PinnedAt is { } at && (before is not { } bound || at < bound))
                .OrderByDescending(message => message.PinnedAt)
                .ThenByDescending(message => message.Id)
                .ToList();

            var items = pins.Take(limit)
                .Select(message => new PinnedMessageSnapshot(message.PinnedAt!.Value, Snapshot(message, channel.GuildId)))
                .ToImmutableArray();
            return new PinPage(items, pins.Count > limit);
        }
    }

    private int CountPins(ulong channelId) =>
        _channels.TryGetValue(channelId, out var channel) ? channel.MessageIds.Count(id => _messages[id].PinnedAt is not null) : 0;

    /// <summary>
    /// The time of a new pin: the clock cut to the second, and at least one second after the channel's <c>last_pin_timestamp</c>. Whole
    /// seconds, strictly increasing, because NetCord pages <c>GET …/messages/pins</c> with <c>before</c> written to the second and
    /// Discord compares it exclusively: two pins in one second (always the case with a frozen virtual clock) would be skipped.
    /// </summary>
    private static DateTimeOffset NextPinTime(ChannelEntity channel, DateTimeOffset now)
    {
        var at = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        return channel.LastPinTimestamp is { } last && at <= last ? last.AddSeconds(1) : at;
    }
}
