using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The read of a channel by the test (ADR 0012, amendment 12E): no caller, so no access check, and a signal of the next change for its waits.
internal sealed partial class FakeDiscordState
{
    // Completed by the next fact, whatever it is: a waiter re-evaluates its condition. Replaced only once armed, so a fact nobody waits for
    // allocates nothing.
    private TaskCompletionSource _factSignal = NewFactSignal();
    private bool _factSignalArmed;

    private static TaskCompletionSource NewFactSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Call only under the lock, from the head of Publish.
    private void SignalFactUnderLock()
    {
        if (!_factSignalArmed)
        {
            return;
        }

        var completed = _factSignal;
        _factSignal = NewFactSignal();
        _factSignalArmed = false;
        completed.TrySetResult();
    }

    /// <summary>
    /// Reads every message of a channel, as a user would see them, and arms the signal of the next change under the same lock. For the test
    /// (<c>discord.Messages</c>), never for a handler of <c>Rest/</c>: no access check, so a guild without the bot, a channel it cannot view
    /// and a private channel it is not part of are read too; ephemeral messages are in no channel. Not a pure read: the due polls end first,
    /// and in a guild the due threads are archived, which publishes their facts.
    /// </summary>
    /// <param name="channelId">The channel.</param>
    /// <param name="changed">
    /// Completed by the next fact published after the signal was armed, under the lock of its commit and without running its continuations.
    /// </param>
    /// <returns>The messages, oldest first, or why the channel cannot be read.</returns>
    internal ChannelMessagesView GetChannelMessages(ulong channelId, out Task changed)
    {
        lock (_gate)
        {
            // Armed before the passes: a read that ends a poll or archives a thread wakes its own waiter once, and never misses a change.
            _factSignalArmed = true;
            changed = _factSignal.Task;

            if (!_channels.TryGetValue(channelId, out var channel))
            {
                return new([], StateFailureKind.UnknownChannel, default);
            }

            if (!ChannelTraits.Of(channel.Kind).IsMessageable)
            {
                return new([], StateFailureKind.CannotSendInNonTextChannel, channel.Kind);
            }

            DateTimeOffset? now = null;
            RunDeadlinesOfChannelUnderLock(channelId, ref now);

            var botId = _botId ?? 0;
            var starter = channel.Thread is { StartedFromMessage: true };
            var index = starter ? channel.MessageIds.With(channel.Id) : channel.MessageIds.All;
            var messages = ImmutableArray.CreateBuilder<ChannelMessageView>(index.Count);
            foreach (var id in index)
            {
                var message = starter && id == channel.Id ? StarterMessageUnderLock(channel) : Snapshot(_messages[id], channel.GuildId);
                var written =
                    IsUserMessageType(message.Type)
                    && MessageContentAccess.IsAuthoredBy(message, botId)
                    && (message.Flags & LoadingFlag) == 0;
                messages.Add(new ChannelMessageView(message, written));
            }

            return new(messages.ToImmutable(), Failure: null, channel.Kind);
        }
    }
}
