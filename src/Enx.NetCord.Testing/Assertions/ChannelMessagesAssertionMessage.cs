using System.Globalization;
using System.Text;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Assertions;

/// <summary>
/// Builds the failure message of the assertions on a <see cref="ChannelMessages"/>, and the state a canceled wait on a channel reports
/// (ADR 0012, amendment 12E).
/// </summary>
/// <remarks>The text is not a compatibility contract: it is written for the person reading a failing test.</remarks>
internal static class ChannelMessagesAssertionMessage
{
    private const string NothingNote =
        "Nothing the bot wrote is in this channel. An ephemeral response is in no channel (read the InteractionResult), a deleted message is gone "
        + "(Recorded keeps its requests), and a reply sent elsewhere (a DM, a thread) is in that channel.";
    private const string DeferNote =
        "A deferred response is still loading: it is not a message the bot sent until a followup or an edit completes it. Wait for it with "
        + "discord.Messages.WaitForAsync.";
    private const string SnapshotNote =
        "The assertion reads this snapshot only: await discord.Gateway.FlushAsync() before taking it; for a handler that really suspends, wait "
        + "with discord.Messages.WaitForAsync.";

    /// <summary>Builds the message of a failed assertion: the sentence, the state of the channel, then the notes.</summary>
    /// <param name="messages">The snapshot the assertion read.</param>
    /// <param name="expectation">What was expected, after "Expected the bot to have sent ".</param>
    /// <param name="matches">For each message of <see cref="ChannelMessages.Sent"/>, whether the assertion retained it.</param>
    /// <param name="positive">Whether the assertion expected messages: a positive one without any gets the notes.</param>
    /// <returns>The message, with lines separated by <c>\n</c>.</returns>
    public static string Build(ChannelMessages messages, string expectation, IReadOnlyList<bool> matches, bool positive)
    {
        var builder = new StringBuilder();
        builder.Append("Expected the bot to have sent ").Append(expectation).Append('\n');
        AppendState(builder, messages, matches);

        if (positive && !matches.Contains(true))
        {
            builder.Append("\n\n");
            if (messages.All.Any(static message => message.Flags.HasFlag(MessageFlags.Loading)))
            {
                builder.Append(DeferNote).Append('\n');
            }
            else if (messages.Sent.Count == 0)
            {
                builder.Append(NothingNote).Append('\n');
            }

            builder.Append(SnapshotNote);
        }

        return builder.ToString();
    }

    /// <summary>Builds the message of a canceled wait: what happened, then the state of the channel.</summary>
    /// <param name="messages">The snapshot taken at the cancellation.</param>
    /// <returns>The message, with lines separated by <c>\n</c>.</returns>
    public static string Canceled(ChannelMessages messages)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"The wait on channel {messages.ChannelId} was canceled before its condition held.\n");
        AppendState(builder, messages, matches: null);
        return builder.ToString();
    }

    // The three sections, always present, each after a line break; the first one follows an empty line.
    private static void AppendState(StringBuilder builder, ChannelMessages messages, IReadOnlyList<bool>? matches)
    {
        var sent = new List<(int Rank, RestMessage Message, bool Matched)>(messages.Sent.Count);
        var others = new List<(int Rank, RestMessage Message)>();
        for (var i = 0; i < messages.All.Count; i++)
        {
            var message = messages.All[i];

            // Sent holds instances of All, in the same order.
            if (sent.Count < messages.Sent.Count && ReferenceEquals(messages.Sent[sent.Count], message))
            {
                sent.Add((i + 1, message, matches is not null && matches[sent.Count]));
            }
            else
            {
                others.Add((i + 1, message));
            }
        }

        builder.Append("\nMessages of the bot");
        if (sent.Count == 0)
        {
            builder.Append(": none");
        }
        else
        {
            builder.Append(CultureInfo.InvariantCulture, $" ({sent.Count}{(matches is null ? string.Empty : "; * = match")}):");
            foreach (var (rank, message, matched) in sent.Skip(AppendEarlier(builder, sent.Count)))
            {
                builder.Append('\n').Append(matched ? "* " : "  ");
                AppendBotMessage(builder, rank, message);
            }
        }

        builder.Append("\nOther messages");
        if (others.Count == 0)
        {
            builder.Append(": none");
        }
        else
        {
            builder.Append(CultureInfo.InvariantCulture, $" ({others.Count}):");
            foreach (var (rank, message) in others.Skip(AppendEarlier(builder, others.Count)))
            {
                builder.Append("\n  ");
                AppendOtherMessage(builder, rank, message);
            }
        }

        var refused = messages.RefusedRequests;
        builder.Append("\nRefused requests");
        if (refused.Count == 0)
        {
            builder.Append(": none");
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $" ({refused.Count}):");
        for (var i = AppendEarlier(builder, refused.Count); i < refused.Count; i++)
        {
            builder.Append("\n  ");
            AssertionMessage.AppendRequest(builder, i + 1, refused[i], withBody: true);
        }
    }

    // In a channel the end matters: only the last lines of a section are written. Returns how many are left out.
    private static int AppendEarlier(StringBuilder builder, int count)
    {
        var earlier = count - AssertionMessage.MaxLinesPerSection;
        if (earlier <= 0)
        {
            return 0;
        }

        builder.Append(CultureInfo.InvariantCulture, $"\n  … and {earlier} earlier");
        return earlier;
    }

    private static void AppendBotMessage(StringBuilder builder, int rank, RestMessage message)
    {
        builder.Append(CultureInfo.InvariantCulture, $"#{rank} {message.Id}");

        // An incoming webhook is the author of its messages. The message of an interaction names the application as webhook, and the application
        // has the ID of the bot, its author: it is told apart by that application ID.
        if (message.WebhookId == message.Author.Id && message.WebhookId != message.ApplicationId)
        {
            builder.Append(CultureInfo.InvariantCulture, $" by webhook {message.Author.Username} ({message.WebhookId})");
        }

        if (message.Type == MessageType.Reply && message.MessageReference is { } reference)
        {
            builder.Append(CultureInfo.InvariantCulture, $" reply to {reference.MessageId}");
        }

        if (message.EditedAt is not null)
        {
            builder.Append(" [edited]");
        }

        builder.Append("  ").Append(InteractionAssertionMessage.ContentAndCounts(message));
    }

    private static void AppendOtherMessage(StringBuilder builder, int rank, RestMessage message)
    {
        builder.Append(CultureInfo.InvariantCulture, $"#{rank} {message.Id} by {message.Author.Username} ({message.Author.Id})");
        if (message.Type is not (MessageType.Default or MessageType.Reply))
        {
            builder.Append(CultureInfo.InvariantCulture, $" type {(int)message.Type}");
        }

        if (message.Flags.HasFlag(MessageFlags.Loading))
        {
            builder.Append(" [loading]");
        }

        builder.Append("  ").Append(InteractionAssertionMessage.Content(message));
    }
}
