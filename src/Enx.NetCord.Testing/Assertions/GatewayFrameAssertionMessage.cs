using System.Globalization;
using System.Text;
using System.Text.Json;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Assertions;

/// <summary>What an assertion on Gateway frames looks for: the dispatches of an event, or the frames of an opcode that a client sent.</summary>
/// <param name="EventName">The event name, for the dispatches written to a client; <see langword="null"/> for the frames of a client.</param>
/// <param name="Opcode">The opcode of the candidates: <see cref="GatewayOpcode.Dispatch"/> with an event name.</param>
internal readonly record struct GatewayFrameTarget(string? EventName, GatewayOpcode Opcode)
{
    /// <summary>The dispatches of an event.</summary>
    /// <param name="eventName">The name sent in <c>t</c>.</param>
    /// <returns>The target.</returns>
    public static GatewayFrameTarget Dispatched(string eventName) => new(eventName, GatewayOpcode.Dispatch);

    /// <summary>The frames of an opcode that a client sent.</summary>
    /// <param name="opcode">The opcode.</param>
    /// <returns>The target.</returns>
    public static GatewayFrameTarget Sent(GatewayOpcode opcode) => new(null, opcode);

    /// <summary>Gets a value indicating whether the target is the dispatches of an event.</summary>
    public bool IsDispatch => EventName is not null;

    /// <summary>Tells whether a frame is of the asserted kind, whatever the predicate says.</summary>
    /// <param name="frame">The frame.</param>
    /// <returns><see langword="true"/> for a candidate.</returns>
    public bool IsCandidate(RecordedGatewayFrame frame) =>
        frame.Direction == (IsDispatch ? GatewayFrameDirection.ToClient : GatewayFrameDirection.FromClient)
        && frame.Opcode == Opcode
        && (!IsDispatch || string.Equals(frame.EventName, EventName, StringComparison.Ordinal));
}

/// <summary>Builds the failure message of the Gateway frame assertions (ADR 0012, amendment 12D).</summary>
/// <remarks>
/// The text is not a compatibility contract. The data of a frame is that of the public record, tokens masked; the sequence number and the close
/// reason are the ones the fake kept.
/// </remarks>
internal static class GatewayFrameAssertionMessage
{
    private const string UnseenThreadNote =
        "The bot may not see the thread: it needs to see its parent channel and, for a private thread, to be in it or have MANAGE_THREADS.";

    /// <summary>Builds the message of a failed assertion.</summary>
    /// <param name="target">What the assertion looks for.</param>
    /// <param name="expectation">What the assertion expected.</param>
    /// <param name="predicateText">The source text of the predicate, or <see langword="null"/> when there is none.</param>
    /// <param name="examined">The examined frames, in order.</param>
    /// <param name="isMatch">For each examined frame, whether it is a candidate that satisfies the predicate.</param>
    /// <returns>The message, with lines separated by <c>\n</c>.</returns>
    public static string Build(
        GatewayFrameTarget target,
        RequestExpectation expectation,
        string? predicateText,
        IReadOnlyList<RecordedGatewayFrame> examined,
        IReadOnlyList<bool> isMatch
    )
    {
        var candidates = new List<int>();
        var others = new List<int>();
        var matches = new List<RecordedGatewayFrame>();
        for (var i = 0; i < examined.Count; i++)
        {
            (target.IsCandidate(examined[i]) ? candidates : others).Add(i);
            if (isMatch[i])
            {
                matches.Add(examined[i]);
            }
        }

        var builder = new StringBuilder();
        builder.Append(Sentence(target, expectation, predicateText, matches.Count));

        if (examined.Count == 0)
        {
            builder.Append("\n\nNo Gateway frame was recorded.");
        }

        if (candidates.Count > 0)
        {
            var title = target.IsDispatch ? $"Dispatches of {target.EventName}" : $"{Name(target.Opcode)} frames from a client";
            builder.Append(
                CultureInfo.InvariantCulture,
                $"\n\n{title} ({candidates.Count} of {examined.Count} frames examined; * = match):"
            );
            AppendLines(builder, candidates, examined, isMatch, withData: true);
        }

        if (expectation != RequestExpectation.None && others.Count > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"\n\nOther frames ({others.Count}):");
            AppendLines(builder, others, examined, isMatch, withData: false);
        }

        AppendNotes(builder, target, expectation, examined, matches);
        return builder.ToString();
    }

    private static string Sentence(GatewayFrameTarget target, RequestExpectation expectation, string? predicateText, int found)
    {
        var what = target.IsDispatch ? $"dispatch of {target.EventName}" : $"{Name(target.Opcode)} frame from a client";
        var subject = predicateText is null ? what : $"{what} where {predicateText}";
        return expectation switch
        {
            RequestExpectation.AtLeastOne => $"Expected at least one {subject}, but found none.",
            RequestExpectation.ExactlyOne when found == 0 => $"Expected exactly one {subject}, but found none.",
            RequestExpectation.ExactlyOne => string.Create(
                CultureInfo.InvariantCulture,
                $"Expected exactly one {subject}, but found {found}."
            ),
            _ => string.Create(CultureInfo.InvariantCulture, $"Expected no {subject}, but found {found}."),
        };
    }

    /// <summary>Writes an opcode as <c>Name (n)</c>, or <c>opcode n</c> when NetCord does not name it.</summary>
    /// <param name="opcode">The opcode.</param>
    /// <returns>The text.</returns>
    internal static string Name(GatewayOpcode opcode) =>
        Enum.IsDefined(opcode)
            ? string.Create(CultureInfo.InvariantCulture, $"{opcode} ({(int)opcode})")
            : string.Create(CultureInfo.InvariantCulture, $"opcode {(int)opcode}");

    private static void AppendLines(
        StringBuilder builder,
        List<int> indexes,
        IReadOnlyList<RecordedGatewayFrame> examined,
        IReadOnlyList<bool> isMatch,
        bool withData
    )
    {
        foreach (var index in indexes.Take(AssertionMessage.MaxLinesPerSection))
        {
            builder.Append('\n').Append(isMatch[index] ? "* " : "  ");
            AppendFrame(builder, index + 1, examined[index], withData);
        }

        if (indexes.Count > AssertionMessage.MaxLinesPerSection)
        {
            builder.Append(CultureInfo.InvariantCulture, $"\n  … and {indexes.Count - AssertionMessage.MaxLinesPerSection} more");
        }
    }

    private static void AppendFrame(StringBuilder builder, int rank, RecordedGatewayFrame frame, bool withData)
    {
        var arrow = frame.Direction == GatewayFrameDirection.ToClient ? "->" : "<-";
        builder.Append(CultureInfo.InvariantCulture, $"#{rank} c{frame.ConnectionNumber} {arrow} ");

        if (frame.EventName is { } eventName)
        {
            // Gateway.Dispatch takes any name, line breaks included.
            builder.Append(AssertionMessage.Shorten(eventName));
            if (frame.Sequence is { } sequence)
            {
                builder.Append(CultureInfo.InvariantCulture, $" s={sequence}");
            }

            if (frame.IsReplay)
            {
                builder.Append(" (replay)");
            }
        }
        else if (frame.Opcode is { } opcode)
        {
            builder.Append(Name(opcode));
        }
        else if (frame.CloseCode is { } closeCode)
        {
            builder.Append(CultureInfo.InvariantCulture, $"close {closeCode}");
            if (!string.IsNullOrEmpty(frame.CloseDescription))
            {
                builder.Append(" \"").Append(AssertionMessage.Shorten(frame.CloseDescription)).Append('"');
            }
        }
        else
        {
            builder.Append("unreadable message");
        }

        if (withData && frame.Data is { } data)
        {
            builder.Append("  ").Append(DataText(data));
        }
    }

    // A client may put bytes that are not UTF-8 in a string: the parser accepts them, and only the transcoding to text fails.
    private static string DataText(JsonElement data)
    {
        try
        {
            return AssertionMessage.Shorten(data.GetRawText());
        }
        catch (InvalidOperationException)
        {
            return "(unreadable data)";
        }
    }

    private static void AppendNotes(
        StringBuilder builder,
        GatewayFrameTarget target,
        RequestExpectation expectation,
        IReadOnlyList<RecordedGatewayFrame> examined,
        List<RecordedGatewayFrame> matches
    )
    {
        if (target.IsDispatch && expectation == RequestExpectation.ExactlyOne && matches.Count > 1)
        {
            if (matches.Any(static f => f.IsReplay))
            {
                builder.Append(
                    "\n\nA frame marked (replay) was sent again by a RESUME: filter with f => !f.IsReplay to count each event once."
                );
            }
            // Sessions, not connections: a resumed session changes connection, and two sessions may follow each other on one.
            else if (
                matches.Select(static f => f.SessionId).OfType<string>().Distinct(StringComparer.Ordinal).Count() is var sessions
                && sessions > 1
            )
            {
                builder.Append(
                    CultureInfo.InvariantCulture,
                    $"\n\nThe matches were written to {sessions} sessions: every session that receives an event gets its own frame; filter with f => f.SessionId == client.SessionId."
                );
            }
        }

        // What follows explains an absence: never for ShouldNot…, whose failure is a presence.
        if (expectation == RequestExpectation.None || matches.Count > 0)
        {
            return;
        }

        if (target.IsDispatch && !examined.Any(static f => f.Direction == GatewayFrameDirection.ToClient))
        {
            builder.Append(
                "\n\nNo frame was written to a client: a dispatch exists only for a connected session, and only for an event its intents allow."
            );
        }

        // Whether or not other frames were written. The snapshot does not tell what the bot may see: "may" only.
        if (PermissionNote(target.EventName) is { } note)
        {
            builder.Append("\n\n").Append(note);
        }

        builder.Append(
            "\n\nThe assertion reads this snapshot only: await discord.Gateway.FlushAsync() before taking it, so that what the test caused has been dispatched and handled; a handler that really suspends needs the test's own signal."
        );
    }

    // The events FakeDiscordState withholds from a bot for lack of a permission or of the view (ADR 0019, § 7; ADR 0020, § 8; ADR 0022;
    // ADR 0023, § 7); null for the others and for a client's frames. THREAD_LIST_SYNC is not one: it is published on a gain of access, never
    // withheld. The audit log note also names the other cause of a missing entry, a seed gesture that nobody signs.
    private static string? PermissionNote(string? eventName) =>
        eventName switch
        {
            "MESSAGE_CREATE"
            or "MESSAGE_UPDATE"
            or "MESSAGE_DELETE"
            or "MESSAGE_DELETE_BULK"
            or "MESSAGE_REACTION_ADD"
            or "MESSAGE_REACTION_REMOVE"
            or "MESSAGE_REACTION_REMOVE_ALL"
            or "MESSAGE_REACTION_REMOVE_EMOJI"
            or "MESSAGE_POLL_VOTE_ADD"
            or "MESSAGE_POLL_VOTE_REMOVE"
            or "CHANNEL_PINS_UPDATE"
            or "TYPING_START" => "The bot may not see the channel: the content of a guild channel it cannot view is not sent to it.",
            "THREAD_CREATE" or "THREAD_UPDATE" or "THREAD_DELETE" => UnseenThreadNote,
            "THREAD_MEMBER_UPDATE" => UnseenThreadNote + " It is sent only when a thread the bot is in is unarchived.",
            "THREAD_MEMBERS_UPDATE" => UnseenThreadNote
                + " About members other than the bot, it also needs the GUILD_MEMBERS intent (GatewayIntents.GuildUsers).",
            "GUILD_BAN_ADD" or "GUILD_BAN_REMOVE" =>
                "The bot may lack a permission: this event needs BAN_MEMBERS or VIEW_AUDIT_LOG in the guild.",
            "INVITE_CREATE" or "INVITE_DELETE" =>
                "The bot may lack a permission: this event needs MANAGE_CHANNELS in the channel of the invite.",
            "GUILD_SCHEDULED_EVENT_CREATE"
            or "GUILD_SCHEDULED_EVENT_UPDATE"
            or "GUILD_SCHEDULED_EVENT_DELETE"
            or "GUILD_SCHEDULED_EVENT_USER_ADD"
            or "GUILD_SCHEDULED_EVENT_USER_REMOVE" =>
                "The bot may not see the scheduled event: an event in a channel it cannot view, and its subscriptions, are not sent to it.",
            "AUTO_MODERATION_RULE_CREATE"
            or "AUTO_MODERATION_RULE_UPDATE"
            or "AUTO_MODERATION_RULE_DELETE"
            or "AUTO_MODERATION_ACTION_EXECUTION" => "The bot may lack a permission: this event needs MANAGE_GUILD in the guild.",
            "GUILD_AUDIT_LOG_ENTRY_CREATE" => "The bot may lack a permission: this event needs VIEW_AUDIT_LOG in the guild. "
                + "A gesture of the seed writes an audit log entry only when it names its author, such as with moderatorId.",
            _ => null,
        };
}
