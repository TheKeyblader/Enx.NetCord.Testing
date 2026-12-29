using System.Globalization;
using Enx.NetCord.Testing.Assertions;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Reads the messages of a channel of one fake, as a user would see them.</summary>
/// <remarks>
/// <para>
/// The test observes: no permission of the bot is checked (a channel it cannot view, a guild it is not in and a private channel without it are
/// read too), the content is whole whatever its intents, and nothing is added to <see cref="FakeDiscord.Recorded"/>. Every channel that takes
/// messages is accepted: text, announcement, voice, stage, thread (a forum or media post is its thread), DM and group DM.
/// </para>
/// <para>
/// Reading is not passive: as by any operation there, the polls that have expired end first and, in a guild, the threads whose auto-archive delay
/// has elapsed are archived, which publishes their Gateway events.
/// </para>
/// </remarks>
public sealed class FakeDiscordMessages
{
    private readonly FakeDiscord _fake;
    private readonly Lock _clientGate = new();
    private readonly CancellationTokenSource _disposal = new();
    private RestClient? _client;
    private bool _closed;

    internal FakeDiscordMessages(FakeDiscord fake) => _fake = fake;

    /// <summary>Takes a detached snapshot of the messages of a channel.</summary>
    /// <remarks>It may be read from a gateway handler.</remarks>
    /// <param name="channelId">The channel.</param>
    /// <returns>A new snapshot; an earlier one never changes.</returns>
    /// <exception cref="InvalidOperationException">
    /// No channel of this fake has this ID, or it is a category, a forum or a media channel, which hold no message.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ChannelMessages In(ulong channelId) => Take(channelId, out _, waiting: false);

    /// <summary>Completes when the condition holds; it is reevaluated after each committed change. Pass the test's token.</summary>
    /// <remarks>
    /// <para>
    /// The condition is evaluated on a first snapshot (see <see cref="In"/>), then on a new one after every change committed in the fake, by
    /// whoever makes it; no change is missed. It runs outside any lock of the fake, never on the thread of the change, of the fake's disposal or
    /// of the cancellation, and an exception it throws is rethrown unchanged.
    /// </para>
    /// <para>
    /// For a handler that only awaits the fake, <see cref="FakeDiscordGateway.FlushAsync"/> then an assertion on <see cref="In"/> is enough and
    /// fails at once; wait only for a handler that really suspends (a database, an HTTP call). Its limits:
    /// </para>
    /// <list type="bullet">
    /// <item><description>no timer guards the wait: pass the test's token;</description></item>
    /// <item><description>
    /// advancing the clock of the fake publishes nothing: a wait for a deadline (an archived thread, an ended poll) only wakes at the next
    /// operation on the fake. Advance the clock before waiting, since the first snapshot applies what is due, or read again with <see cref="In"/>;
    /// </description></item>
    /// <item><description>an exception of a handler of the bot is not rethrown;</description></item>
    /// <item><description>
    /// the snapshot returned may precede the Gateway events of its own messages: await <see cref="FakeDiscordGateway.FlushAsync"/> before reading
    /// the frames or the cache of the client;
    /// </description></item>
    /// <item><description>awaited from a gateway handler, it suspends the handler, and the barrier no longer waits for it.</description></item>
    /// </list>
    /// </remarks>
    /// <param name="channelId">The channel.</param>
    /// <param name="condition">The condition on a snapshot.</param>
    /// <param name="cancellationToken">Abandons the wait; nothing else is interrupted.</param>
    /// <returns>The first snapshot that satisfies the condition.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="condition"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// No channel of this fake has this ID, or it holds no message (thrown by the call); or the channel was deleted while the wait was pending.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake is disposed, or was disposed while waiting.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled; the message describes the channel at that moment.
    /// </exception>
    public Task<ChannelMessages> WaitForAsync(
        ulong channelId,
        Func<ChannelMessages, bool> condition,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(condition);

        // Taken by the call, so that a wrong channel ID fails it rather than the returned task.
        var first = Take(channelId, out var changed, waiting: false);
        return WaitCoreAsync(first, changed, condition, cancellationToken);
    }

    /// <summary>Fails the pending waits with <see cref="ObjectDisposedException"/> and disposes the client the messages keep.</summary>
    /// <remarks>Called once by <see cref="FakeDiscord.DisposeAsync"/>, after the fake is marked disposed.</remarks>
    internal void Close()
    {
        RestClient? client;
        lock (_clientGate)
        {
            _closed = true;
            client = _client;
            _client = null;
        }

        // The source is never disposed: a wait still linking to it after the disposal must see it canceled.
        _disposal.Cancel();
        client?.Dispose();
    }

    private async Task<ChannelMessages> WaitCoreAsync(
        ChannelMessages messages,
        Task changed,
        Func<ChannelMessages, bool> condition,
        CancellationToken cancellationToken
    )
    {
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                throw Canceled(messages, cancellationToken);
            }

            _fake.ThrowIfDisposed();
            if (condition(messages))
            {
                return messages;
            }

            try
            {
                await SignalWait.WaitAsync(changed, otherSignal: null, _disposal.Token, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw Canceled(messages, cancellationToken);
            }

            messages = Take(messages.ChannelId, out changed, waiting: true);
        }
    }

    // The state at the cancellation, not the last one the condition read: a refused request changes nothing in the state, so it wakes no wait.
    private OperationCanceledException Canceled(ChannelMessages last, CancellationToken cancellationToken)
    {
        var messages = last;
        try
        {
            messages = Take(last.ChannelId, out _, waiting: true);
        }
        catch (InvalidOperationException)
        {
            // The channel was deleted or the fake disposed (ObjectDisposedException derives from it): the last snapshot is what there is.
        }

        return new OperationCanceledException(ChannelMessagesAssertionMessage.Canceled(messages), cancellationToken);
    }

    private ChannelMessages Take(ulong channelId, out Task changed, bool waiting)
    {
        _fake.ThrowIfDisposed();

        // The journal first: a request it shows has already left its effect in the state read next.
        var refused = _fake.Recorded.RefusedRequests();
        var view = _fake.State.GetChannelMessages(channelId, out changed);
        if (view.Failure is { } failure)
        {
            throw Unreadable(channelId, failure, view.Kind, waiting);
        }

        var client = OwnedClient();
        var all = new RestMessage[view.Messages.Length];
        var sent = new List<RestMessage>();
        for (var i = 0; i < all.Length; i++)
        {
            var (message, isWrittenByBot) = view.Messages[i];
            all[i] = RestMessageProjection.ToRestMessage(message, _fake.State, client);
            if (isWrittenByBot)
            {
                sent.Add(all[i]);
            }
        }

        return new ChannelMessages(channelId, Array.AsReadOnly(all), sent.AsReadOnly(), refused);
    }

    private static InvalidOperationException Unreadable(ulong channelId, StateFailureKind failure, ChannelKind kind, bool waiting)
    {
        if (failure == StateFailureKind.UnknownChannel)
        {
            var deleted = waiting ? " It was deleted while the wait was pending." : string.Empty;
            return new InvalidOperationException(
                string.Create(CultureInfo.InvariantCulture, $"No channel of this fake has the ID {channelId}.{deleted}")
            );
        }

        var name = kind switch
        {
            ChannelKind.GuildCategory => "category",
            ChannelKind.GuildForum => "forum channel",
            _ => "media channel",
        };
        return new InvalidOperationException(
            string.Create(
                CultureInfo.InvariantCulture,
                $"Channel {channelId} is a {name} and holds no message. For a forum or media channel, pass the ID of a post, which is a thread."
            )
        );
    }

    private RestClient OwnedClient()
    {
        lock (_clientGate)
        {
            // Closed only by the fake's disposal: report it as the fake's.
            ObjectDisposedException.ThrowIf(_closed, RestPipelineContext.DisposedObjectName);
            return _client ??= _fake.CreateRestClient();
        }
    }
}
