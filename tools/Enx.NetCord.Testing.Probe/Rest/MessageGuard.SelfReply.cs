using System.Text.Json;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// The exception self-reply (ADR 0015, amendment 15G): rows 3.a to 3.e of the table, which replace row 3 and what follows for a
/// step that declares it. The bot may then notify the author of the message it cites, when that author is itself. The file is
/// reviewed line by line, like <see cref="TargetPolicy"/>; removing the exception removes this file.
/// </summary>
internal static partial class MessageGuard
{
    /// <summary>
    /// Whether every occurrence of <c>message_reference</c> in the body replies to a message the run created as the bot in this
    /// channel: at least one <c>message_id</c>, each of them such a message, every <c>channel_id</c> this channel and every
    /// <c>type</c> <c>0</c>.
    /// </summary>
    public static bool RepliesToItself(GuardPayload payload, string channel, Func<string, bool> isMessageOfTheBot)
    {
        if (payload.Root is not { ValueKind: JsonValueKind.Object } root)
        {
            return false;
        }

        var references = root.EnumerateObject().Where(p => p.NameEquals("message_reference")).Select(p => p.Value).ToList();
        return references.Count > 0 && references.All(reference => IsReply(reference, channel, isMessageOfTheBot));
    }

    private static bool IsReply(JsonElement reference, string channel, Func<string, bool> isMessageOfTheBot)
    {
        if (reference.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var cited = false;
        foreach (var property in reference.EnumerateObject())
        {
            var value = property.Value;
            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
            if (property.NameEquals("message_id"))
            {
                if (text is null || !isMessageOfTheBot(text))
                {
                    return false;
                }

                cited = true;
            }
            else if (property.NameEquals("channel_id") && text != channel)
            {
                return false;
            }
            else if (property.NameEquals("type") && (value.ValueKind != JsonValueKind.Number || text != "0"))
            {
                return false;
            }
        }

        return cited;
    }

    private static string? SelfReplyRefusal(IReadOnlyList<Message> messages, bool unreadable, MessageFacts? facts)
    {
        // Row 3.a.
        if (facts is not null && (unreadable || !facts.RepliesToItself))
        {
            return "the exception self-reply only replies to a message this scenario created as the bot";
        }

        // Row 3.b.
        if (messages.Any(m => m.Mentions.Count > 0))
        {
            return "a self-reply holds no mention in its text";
        }

        // Row 3.c, and no SUPPRESS_NOTIFICATIONS (amendment 15G, section 2).
        if (!messages.All(m => OnlyPingsTheRepliedUser(m.Body) && !HasSuppressFlag(m.Body)))
        {
            return "under the exception self-reply, allowed_mentions is absent or {\"parse\": [], \"replied_user\": true}, "
                + "and flags does not suppress the notifications";
        }

        // Row 3.d.
        if (facts is { ChannelIsTemporary: false })
        {
            return "the exception self-reply only writes in a temporary channel created by this run";
        }

        // Row 3.e.
        return null;
    }

    // Every occurrence of allowed_mentions, if there is one, is {"parse": [], "replied_user": true}.
    private static bool OnlyPingsTheRepliedUser(JsonElement body) =>
        body.EnumerateObject().Where(p => p.NameEquals("allowed_mentions")).All(p => IsRepliedUserOnly(p.Value));

    private static bool IsRepliedUserOnly(JsonElement allowed)
    {
        if (allowed.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var parse = false;
        var replied = false;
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
            else if (property.NameEquals("replied_user"))
            {
                if (value.ValueKind != JsonValueKind.True)
                {
                    return false;
                }

                replied = true;
            }
            else if (!(property.NameEquals("users") || property.NameEquals("roles")) || !(empty || value.ValueKind == JsonValueKind.Null))
            {
                return false;
            }
        }

        return parse && replied;
    }

    private static bool HasSuppressFlag(JsonElement body) =>
        body.EnumerateObject()
            .Where(p => p.NameEquals("flags"))
            .Any(p =>
                p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt64(out var flags) || (flags & SuppressNotifications) != 0
            );
}
