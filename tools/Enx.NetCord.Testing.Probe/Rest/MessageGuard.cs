using System.Text.Json;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>What only the run knows about the target of a message request (rows 3.a, 3.d, 6, 8 and 11 of the table).</summary>
/// <param name="ChannelIsTemporary">The channel of the route was created before the first step of the scenario.</param>
/// <param name="MessageIsExempted">The edited message was created under <c>real-mentions</c>.</param>
/// <param name="MessageHasMention">The edited message had a mention in its sent text, or replies to someone else.</param>
/// <param name="RepliesToItself">The body replies to a message the run created as the bot (amendment 15G).</param>
internal sealed record MessageFacts(bool ChannelIsTemporary, bool MessageIsExempted, bool MessageHasMention, bool RepliesToItself = false);

/// <summary>
/// The decision table of the mentions (ADR 0015, amendments 15F and 15G; docs/technical/probe.md). Pure: the plan applies it without
/// the facts of a run, <see cref="TargetPolicy"/> with them. The rows are numbered as in the table; the first refusal wins.
/// </summary>
internal static partial class MessageGuard
{
    /// <summary><c>SUPPRESS_NOTIFICATIONS</c>.</summary>
    public const long SuppressNotifications = 1 << 12;

    private const string Everyone = "@everyone";
    private const string Here = "@here";

    private enum AllowedMentions
    {
        Absent,
        Inert,
        Live,
    }

    /// <summary>One mention found in a string: a user ID, or <see langword="null"/> for everyone, here and a role.</summary>
    private readonly record struct Mention(string? UserId);

    private sealed record Message(JsonElement Body, AllowedMentions Allowed, IReadOnlyList<Mention> Mentions);

    /// <summary>Whether the text of the message the request sends holds a mention.</summary>
    public static bool CarriesMention(MessageRoute route, GuardPayload payload) =>
        Read(route, payload, out _).Any(m => m.Mentions.Count > 0);

    /// <summary>Whether the request is a callback that edits the message of the component (type 7).</summary>
    public static bool UpdatesMessage(MessageRoute route, GuardPayload payload) =>
        route.Kind == MessageRouteKind.InteractionCallback
        && payload.Root is { ValueKind: JsonValueKind.Object } root
        && root.EnumerateObject().Any(p => p.NameEquals("type") && p.Value.ToString() == "7");

    /// <summary>Why the request must not be sent, or <see langword="null"/>.</summary>
    /// <param name="route">The message route.</param>
    /// <param name="payload">The body as it leaves.</param>
    /// <param name="mentionable">
    /// The IDs a <see cref="GuardExceptionKind.RealMentions"/> exception allows, or <see langword="null"/> when the request has none.
    /// </param>
    /// <param name="facts">
    /// What the run knows, or <see langword="null"/> when judged from a plan (rows 3.a, 3.d, 6, 8 and 11 are then skipped).
    /// </param>
    /// <param name="selfReply">Whether the request has a <see cref="GuardExceptionKind.SelfReply"/> exception (rows 3.a to 3.e).</param>
    public static string? Refusal(
        MessageRoute route,
        GuardPayload payload,
        IReadOnlySet<string>? mentionable,
        MessageFacts? facts,
        bool selfReply = false
    )
    {
        var messages = Read(route, payload, out var unreadable);

        // Row 1 (row 2: an unreadable body without any of these texts leaves, and Discord refuses it).
        if (unreadable && payload.MayHide(Everyone, Here, "<@"))
        {
            return "the body cannot be read and may hold a mention";
        }

        if (selfReply)
        {
            return SelfReplyRefusal(messages, unreadable, facts);
        }

        // Row 3: a reply mentions the author of the message it cites.
        if (messages.Any(m => m.Allowed != AllowedMentions.Inert && m.Body.EnumerateObject().Any(p => p.NameEquals("message_reference"))))
        {
            return "a reply needs allowed_mentions {\"parse\": []}";
        }

        var edit = route.IsEdit || UpdatesMessage(route, payload);
        if (mentionable is not null)
        {
            // Row 4.
            if (messages.Any(m => m.Mentions.Any(mention => mention.UserId is not { } id || !mentionable.Contains(id))))
            {
                return "the exception real-mentions only allows the mention of the accounts of its list, never @everyone, @here or a role";
            }

            // Row 5.
            if (messages.Any(m => m.Allowed == AllowedMentions.Live))
            {
                return "under the exception real-mentions, allowed_mentions is absent or {\"parse\": []}";
            }

            // Row 6.
            if (facts is { ChannelIsTemporary: false })
            {
                return "the exception real-mentions only writes in a temporary channel created by this run";
            }

            // Row 7.
            if (!edit && (messages.Count == 0 || !messages.All(m => Suppresses(m.Body))))
            {
                return "under the exception real-mentions, a message is created with SUPPRESS_NOTIFICATIONS (flags 4096)";
            }

            // Row 8.
            if (edit && facts is { MessageIsExempted: false })
            {
                return "the exception real-mentions only edits a message it created in this scenario";
            }

            // Row 9: with or without a mention in the body.
            return null;
        }

        // Row 10.
        if (messages.Any(m => m.Mentions.Count > 0 && m.Allowed != AllowedMentions.Inert))
        {
            return "a message with a mention needs allowed_mentions {\"parse\": []} or a named exception (ADR 0015, amendment 15F)";
        }

        // Row 11: Discord could read again the text it already stores. A body that is absent or unreadable is not inert.
        var inert = !unreadable && !(route.ObjectKey is null && payload.IsAbsent) && messages.All(m => m.Allowed == AllowedMentions.Inert);
        if (edit && facts is { MessageHasMention: true } && !inert)
        {
            return "the edit of a message whose sent text had a mention, or of a reply to someone else, "
                + "needs allowed_mentions {\"parse\": []}, even without a mention";
        }

        // Row 12.
        return null;
    }

    // The objects that are the message: the body, or every occurrence of "message" or "data". None when the key is absent.
    private static List<Message> Read(MessageRoute route, GuardPayload payload, out bool unreadable)
    {
        var messages = new List<Message>();
        unreadable = false;
        if (payload.IsAbsent)
        {
            return messages;
        }

        if (payload.Root is not { ValueKind: JsonValueKind.Object } root)
        {
            unreadable = true;
            return messages;
        }

        if (route.ObjectKey is not { } key)
        {
            messages.Add(Of(root));
            return messages;
        }

        foreach (var property in root.EnumerateObject().Where(p => p.NameEquals(key)))
        {
            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                messages.Add(Of(property.Value));
            }
            else
            {
                unreadable = true;
            }
        }

        return messages;
    }

    private static Message Of(JsonElement body)
    {
        var mentions = new List<Mention>();
        Find(body, mentions);
        return new(body, AllowedOf(body), mentions);
    }

    // Inert only if every occurrence is: {"parse": []} without users, roles or replied_user.
    private static AllowedMentions AllowedOf(JsonElement body)
    {
        var state = AllowedMentions.Absent;
        foreach (var property in body.EnumerateObject().Where(p => p.NameEquals("allowed_mentions")))
        {
            if (!IsInert(property.Value))
            {
                return AllowedMentions.Live;
            }

            state = AllowedMentions.Inert;
        }

        return state;
    }

    private static bool IsInert(JsonElement allowed)
    {
        if (allowed.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var parse = false;
        foreach (var property in allowed.EnumerateObject())
        {
            var value = property.Value;
            var empty = value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;
            if (property.NameEquals("parse"))
            {
                if (!empty)
                {
                    return false;
                }

                parse = true;
            }
            else if (property.NameEquals("users") || property.NameEquals("roles"))
            {
                if (!empty && value.ValueKind != JsonValueKind.Null)
                {
                    return false;
                }
            }
            else if (property.NameEquals("replied_user") && value.ValueKind is not (JsonValueKind.False or JsonValueKind.Null))
            {
                return false;
            }
        }

        return parse;
    }

    private static bool Suppresses(JsonElement body)
    {
        var found = false;
        foreach (var property in body.EnumerateObject().Where(p => p.NameEquals("flags")))
        {
            if (
                property.Value.ValueKind != JsonValueKind.Number
                || !property.Value.TryGetInt64(out var flags)
                || (flags & SuppressNotifications) == 0
            )
            {
                return false;
            }

            found = true;
        }

        return found;
    }

    private static void Find(JsonElement element, List<Mention> mentions)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Find(property.Value, mentions);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Find(item, mentions);
                }

                break;
            case JsonValueKind.String:
                foreach (Match match in MentionText().Matches(element.GetString()!))
                {
                    var user = match.Groups["user"];
                    mentions.Add(new(user.Success ? user.Value : null));
                }

                break;
        }
    }

    [GeneratedRegex(@"@everyone|@here|<@&\d+>|<@!?(?<user>\d+)>", RegexOptions.CultureInvariant)]
    private static partial Regex MentionText();
}
