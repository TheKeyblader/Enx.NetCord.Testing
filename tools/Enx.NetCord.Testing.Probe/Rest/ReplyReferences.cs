using System.Text.Json;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>
/// What the answers of Discord say about replies (ADR 0015, amendment 15G): which message the run created as the bot, and which
/// messages of an answer reply to someone else. Pure: <see cref="TargetPolicy"/> keeps the state. It reads the answer as a
/// <see cref="JsonDocument"/>, so that every occurrence of a duplicated key is judged, and a name or a string that cannot be decoded
/// hides only itself; what cannot be read proves nothing. The file is reviewed line by line, like <see cref="TargetPolicy"/>.
/// </summary>
internal static class ReplyReferences
{
    /// <summary>The answer as a document, or <see langword="null"/> when it is not JSON.</summary>
    public static JsonElement? Read(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The ID of the message an answer of <c>POST /channels/{c}/messages</c> shows as written by the bot: one ID, every
    /// <c>author.id</c> the bot's, and no <c>webhook_id</c>. <see langword="null"/> when any of it is missing or differs.
    /// </summary>
    public static string? MessageOfTheBot(JsonElement answer, string bot)
    {
        if (answer.ValueKind != JsonValueKind.Object || Values(answer, "webhook_id").Count > 0)
        {
            return null;
        }

        var ids = Values(answer, "id").Select(Text).Distinct().ToList();
        var authors = Values(answer, "author");
        return ids is [{ } id] && authors.Count > 0 && authors.All(author => IsTheBot(author, bot)) ? id : null;
    }

    /// <summary>
    /// The IDs of every object of an answer, at any depth, that holds an <c>id</c> and a <c>message_reference</c> which does not
    /// target a message of the bot. The <c>type</c> is not looked at: a forward or a system message that cites counts too.
    /// </summary>
    /// <param name="answer">The answer.</param>
    /// <param name="channel">The channel of the route, when it has one.</param>
    /// <param name="isMessageOfTheBot">Whether the run created this message of this channel as the bot.</param>
    public static List<string> RepliesToOthers(JsonElement answer, string? channel, Func<string, string, bool> isMessageOfTheBot)
    {
        var found = new List<string>();
        Walk(answer, channel, isMessageOfTheBot, found);
        return found;
    }

    private static void Walk(JsonElement element, string? channel, Func<string, string, bool> isMessageOfTheBot, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (Values(element, "message_reference").Any(reference => !Targets(reference, channel, isMessageOfTheBot)))
                {
                    found.AddRange(Values(element, "id").Select(Text).OfType<string>());
                }

                foreach (var property in element.EnumerateObject())
                {
                    Walk(property.Value, channel, isMessageOfTheBot, found);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, channel, isMessageOfTheBot, found);
                }

                break;
        }
    }

    // Every message_id it holds is a message of the bot, in every channel_id it holds, else in the channel of the route.
    private static bool Targets(JsonElement reference, string? channel, Func<string, string, bool> isMessageOfTheBot)
    {
        if (reference.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var messages = Values(reference, "message_id").Select(Text).ToList();
        var channels = Values(reference, "channel_id").Select(Text).ToList();
        if (channels.Count == 0)
        {
            channels.Add(channel);
        }

        return messages.Count > 0 && messages.All(m => m is not null && channels.All(c => c is not null && isMessageOfTheBot(c, m)));
    }

    private static bool IsTheBot(JsonElement author, string bot)
    {
        if (author.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var ids = Values(author, "id");
        return ids.Count > 0 && ids.All(id => Text(id) == bot);
    }

    // Every occurrence of a key.
    private static List<JsonElement> Values(JsonElement element, string name)
    {
        var values = new List<JsonElement>();
        foreach (var property in element.EnumerateObject())
        {
            try
            {
                if (property.NameEquals(name))
                {
                    values.Add(property.Value);
                }
            }
            catch (InvalidOperationException)
            {
                // A name that cannot be decoded is none of the names looked for.
            }
        }

        return values;
    }

    // A string or a number, by its decimal text.
    private static string? Text(JsonElement value)
    {
        try
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
