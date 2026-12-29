using System.Globalization;
using System.Net;
using System.Text;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Assertions;

/// <summary>Extra lines of the failure message of an interaction assertion.</summary>
[Flags]
internal enum InteractionNotes
{
    /// <summary>No note.</summary>
    None = 0,

    /// <summary>The assertion read a snapshot: work the handler does not await needs a later one.</summary>
    Snapshot = 1,

    /// <summary>The first followup after a deferred response completes it instead of creating a message.</summary>
    Defer = 2,
}

/// <summary>Marks the followups a predicate retained, for the failure message.</summary>
/// <param name="Matches">For each followup, whether the predicate retained it.</param>
internal sealed record FollowupMarks(IReadOnlyList<bool> Matches);

/// <summary>Builds the failure message of the assertions on an <see cref="InteractionResult"/> (ADR 0012, amendment 12B).</summary>
/// <remarks>The text is not a compatibility contract: it is written for the person reading a failing test.</remarks>
internal static class InteractionAssertionMessage
{
    private const string SnapshotNote =
        "The assertion reads this snapshot only: for work the handler does not await, take a later one with Interactions.WaitForAsync.";
    private const string DeferNote =
        "The first followup after a deferred response completes the original response instead of creating a message: read it with ShouldHaveRespondedWithMessage.";

    /// <summary>Writes a callback type as <c>Message (4)</c>, or as the number alone when it is outside the enumeration.</summary>
    /// <param name="type">The callback type.</param>
    /// <returns>The text.</returns>
    public static string TypeName(InteractionCallbackType type) =>
        Enum.IsDefined(type)
            ? string.Create(CultureInfo.InvariantCulture, $"{type} ({(int)type})")
            : ((int)type).ToString(CultureInfo.InvariantCulture);

    /// <summary>Describes why the initial response the assertion looked for is not there.</summary>
    /// <param name="result">The snapshot.</param>
    /// <returns>A clause to follow "but ".</returns>
    public static string Absent(InteractionResult result)
    {
        if (result.Callback is { } callback)
        {
            return $"it responded with {TypeName(callback.Type)}";
        }

        return result.RejectedCallbacks.Count == 0
            ? "it has no initial response"
            : string.Create(CultureInfo.InvariantCulture, $"every attempt was refused ({result.RejectedCallbacks.Count})");
    }

    /// <summary>Builds the message: the sentence, the state of the snapshot, then the notes.</summary>
    /// <param name="result">The snapshot the assertion read.</param>
    /// <param name="expectation">What was expected, after "Expected interaction &lt;id&gt; to ".</param>
    /// <param name="notes">The notes to add.</param>
    /// <param name="followups">Which followups the predicate retained, or <see langword="null"/> when none is shown as examined.</param>
    /// <returns>The message, with lines separated by <c>\n</c>.</returns>
    public static string Build(InteractionResult result, string expectation, InteractionNotes notes, FollowupMarks? followups = null)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"Expected interaction {result.InteractionId} to {expectation}\n");

        AppendInitialResponse(builder, result.Callback);
        AppendRejected(builder, result.RejectedCallbacks);
        builder.Append("\nResponse message: ").Append(result.Response is null ? "none" : MessageLine(result.Response));
        AppendFollowups(builder, result.Followups, followups);
        AppendModal(builder, result.Modal);
        AppendChoices(builder, result.AutocompleteChoices);
        AppendRequests(builder, result.Requests);

        if (notes.HasFlag(InteractionNotes.Defer))
        {
            builder.Append("\n\n").Append(DeferNote);
        }

        if (notes.HasFlag(InteractionNotes.Snapshot))
        {
            builder.Append(notes.HasFlag(InteractionNotes.Defer) ? "\n" : "\n\n").Append(SnapshotNote);
        }

        return builder.ToString();
    }

    private static void AppendInitialResponse(StringBuilder builder, InteractionCallbackSnapshot? callback)
    {
        builder.Append("\nInitial response: ");
        if (callback is null)
        {
            builder.Append("none");
            return;
        }

        builder.Append(TypeName(callback.Type));
        if (callback.IsDeferred)
        {
            builder.Append(", deferred");
        }

        if (callback.IsEphemeral)
        {
            builder.Append(", ephemeral");
        }

        builder.Append(callback.Entry == InteractionCallbackEntry.Inline ? ", via Inline" : ", via Rest");
    }

    private static void AppendRejected(StringBuilder builder, IReadOnlyList<RejectedInteractionCallback> rejected)
    {
        if (rejected.Count == 0)
        {
            builder.Append("\nRejected callbacks: none");
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $"\nRejected callbacks ({rejected.Count}):");
        for (var i = 0; i < Math.Min(rejected.Count, AssertionMessage.MaxLinesPerSection); i++)
        {
            var refusal = rejected[i];
            builder
                .Append(CultureInfo.InvariantCulture, $"\n  #{i + 1} ")
                .Append(refusal.Type is { } type ? TypeName(type) : "unknown type")
                .Append(refusal.Entry == InteractionCallbackEntry.Inline ? " via Inline" : " via Rest")
                .Append(CultureInfo.InvariantCulture, $" -> {(int)refusal.StatusCode}");
            if (refusal.ErrorCode != 0)
            {
                builder.Append(CultureInfo.InvariantCulture, $" ({refusal.ErrorCode})");
            }

            builder.Append(
                CultureInfo.InvariantCulture,
                $" after {refusal.Elapsed.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} s"
            );
        }

        AppendMore(builder, rejected.Count);
    }

    private static void AppendFollowups(StringBuilder builder, IReadOnlyList<RestMessage> followups, FollowupMarks? marks)
    {
        if (followups.Count == 0)
        {
            builder.Append("\nFollowups: none");
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $"\nFollowups ({followups.Count}{(marks is null ? string.Empty : "; * = match")}):");
        for (var i = 0; i < Math.Min(followups.Count, AssertionMessage.MaxLinesPerSection); i++)
        {
            var matched = marks is not null && i < marks.Matches.Count && marks.Matches[i];
            builder
                .Append('\n')
                .Append(matched ? "* " : "  ")
                .Append(CultureInfo.InvariantCulture, $"#{i + 1} ")
                .Append(MessageLine(followups[i]));
        }

        AppendMore(builder, followups.Count);
    }

    private static void AppendModal(StringBuilder builder, InteractionModal? modal)
    {
        builder.Append("\nModal: ");
        if (modal is null)
        {
            builder.Append("none");
            return;
        }

        builder.Append('\'').Append(modal.CustomId).Append("' \"").Append(modal.Title).Append('"');
    }

    private static void AppendChoices(StringBuilder builder, IReadOnlyList<ApplicationCommandOptionChoice>? choices)
    {
        builder.Append("\nAutocomplete choices: ");
        if (choices is null)
        {
            builder.Append("none");
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $"({choices.Count})");
        if (choices.Count == 0)
        {
            return;
        }

        builder.Append(": ").AppendJoin(", ", choices.Take(AssertionMessage.MaxLinesPerSection).Select(static c => $"\"{c.Name}\""));
        if (choices.Count > AssertionMessage.MaxLinesPerSection)
        {
            builder.Append(CultureInfo.InvariantCulture, $", … and {choices.Count - AssertionMessage.MaxLinesPerSection} more");
        }
    }

    private static void AppendRequests(StringBuilder builder, IReadOnlyList<RecordedRestRequest> requests)
    {
        if (requests.Count == 0)
        {
            builder.Append("\nRequests attached to the interaction: none");
            return;
        }

        builder.Append(CultureInfo.InvariantCulture, $"\nRequests attached to the interaction ({requests.Count}):");
        for (var i = 0; i < Math.Min(requests.Count, AssertionMessage.MaxLinesPerSection); i++)
        {
            builder.Append("\n  ");
            AssertionMessage.AppendRequest(builder, i + 1, requests[i], withBody: requests[i].StatusCode is >= HttpStatusCode.BadRequest);
        }

        AppendMore(builder, requests.Count);
    }

    private static void AppendMore(StringBuilder builder, int count)
    {
        if (count > AssertionMessage.MaxLinesPerSection)
        {
            builder.Append(CultureInfo.InvariantCulture, $"\n  … and {count - AssertionMessage.MaxLinesPerSection} more");
        }
    }

    private static string MessageLine(RestMessage message)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"{message.Id}");
        if (message.Flags.HasFlag(MessageFlags.Ephemeral))
        {
            builder.Append(" [ephemeral]");
        }

        if (message.Flags.HasFlag(MessageFlags.Loading))
        {
            builder.Append(" [loading]");
        }

        builder.Append("  ").Append(ContentAndCounts(message));
        return builder.ToString();
    }

    /// <summary>Writes the content of a message on one line, shortened, or <c>(no content)</c>.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The text.</returns>
    internal static string Content(RestMessage message) =>
        string.IsNullOrEmpty(message.Content) ? "(no content)" : AssertionMessage.Shorten(message.Content);

    /// <summary>Writes the end of a message line: its content, then the counts of embeds, components and attachments that are not zero.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The text.</returns>
    internal static string ContentAndCounts(RestMessage message)
    {
        var builder = new StringBuilder(Content(message));
        AppendCount(builder, "embeds", message.Embeds.Count);
        AppendCount(builder, "components", message.Components.Count);
        AppendCount(builder, "attachments", message.Attachments.Count);
        return builder.ToString();
    }

    private static void AppendCount(StringBuilder builder, string label, int count)
    {
        if (count > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"; {label}: {count}");
        }
    }
}
