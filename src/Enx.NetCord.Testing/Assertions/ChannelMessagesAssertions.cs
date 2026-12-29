using System.Globalization;
using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.Assertions;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Asserts on what the bot wrote in a channel; nothing waits here and nothing is read again from the fake.</summary>
/// <remarks>
/// <para>
/// An assertion reads <see cref="ChannelMessages.Sent"/> of the snapshot it receives at once: await
/// <see cref="FakeDiscordGateway.FlushAsync"/> before taking it, or wait with <see cref="FakeDiscordMessages.WaitForAsync"/> for a handler that
/// really suspends. The messages of others, system messages and deferred responses still loading are read with LINQ on
/// <see cref="ChannelMessages.All"/>.
/// </para>
/// <para>
/// A successful assertion returns the observed messages, which are the instances of the snapshot. A failure is a
/// <see cref="FakeDiscordAssertionException"/> that lists the messages of the channel and the refused requests. A predicate is a delegate called
/// once per message the bot wrote; an exception it throws is the test's own and is not wrapped.
/// </para>
/// </remarks>
public static class ChannelMessagesAssertions
{
    /// <summary>Asserts that at least one message the bot wrote satisfies the predicate.</summary>
    /// <param name="messages">The snapshot of the channel.</param>
    /// <param name="predicate">An optional condition on a message.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching messages, oldest first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The bot wrote no matching message in the channel.</exception>
    public static IReadOnlyList<RestMessage> ShouldHaveSent(
        this ChannelMessages messages,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        var (matches, found) = Examine(messages, predicate);
        if (found.Count == 0)
        {
            throw Fail(messages, "at least one message", predicate, predicateExpression, "but found none.", matches, positive: true);
        }

        return found.AsReadOnly();
    }

    /// <summary>Asserts that exactly one message the bot wrote satisfies the predicate.</summary>
    /// <param name="messages">The snapshot of the channel.</param>
    /// <param name="predicate">An optional condition on a message.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <returns>The matching message.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The bot wrote no matching message in the channel, or several.</exception>
    public static RestMessage ShouldHaveSentOnce(
        this ChannelMessages messages,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        var (matches, found) = Examine(messages, predicate);
        if (found.Count != 1)
        {
            var outcome = found.Count == 0 ? "but found none." : string.Create(CultureInfo.InvariantCulture, $"but found {found.Count}.");
            throw Fail(messages, "exactly one message", predicate, predicateExpression, outcome, matches, positive: true);
        }

        return found[0];
    }

    /// <summary>Asserts that no message the bot wrote satisfies the predicate.</summary>
    /// <param name="messages">The snapshot of the channel.</param>
    /// <param name="predicate">An optional condition on a message.</param>
    /// <param name="predicateExpression">The source text of <paramref name="predicate"/>, supplied by the compiler.</param>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The bot wrote a matching message in the channel.</exception>
    public static void ShouldNotHaveSent(
        this ChannelMessages messages,
        Func<RestMessage, bool>? predicate = null,
        [CallerArgumentExpression(nameof(predicate))] string? predicateExpression = null
    )
    {
        var (matches, found) = Examine(messages, predicate);
        if (found.Count != 0)
        {
            var outcome = string.Create(CultureInfo.InvariantCulture, $"but found {found.Count}.");
            throw Fail(messages, "no message", predicate, predicateExpression, outcome, matches, positive: false);
        }
    }

    private static (bool[] Matches, List<RestMessage> Found) Examine(ChannelMessages messages, Func<RestMessage, bool>? predicate)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var sent = messages.Sent;
        var matches = new bool[sent.Count];
        var found = new List<RestMessage>();
        for (var i = 0; i < sent.Count; i++)
        {
            if (predicate is null || predicate(sent[i]))
            {
                matches[i] = true;
                found.Add(sent[i]);
            }
        }

        return (matches, found);
    }

    private static FakeDiscordAssertionException Fail(
        ChannelMessages messages,
        string quantity,
        Func<RestMessage, bool>? predicate,
        string? predicateExpression,
        string outcome,
        bool[] matches,
        bool positive
    )
    {
        var where = predicate is null ? string.Empty : $" where {predicateExpression ?? "<predicate>"}";
        var expectation = string.Create(CultureInfo.InvariantCulture, $"{quantity} in channel {messages.ChannelId}{where}, {outcome}");
        return new FakeDiscordAssertionException(ChannelMessagesAssertionMessage.Build(messages, expectation, matches, positive));
    }
}
