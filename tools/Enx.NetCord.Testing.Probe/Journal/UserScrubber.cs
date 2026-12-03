using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// Keeps the personal data of accounts out of what is meant to be copied (the Markdown summary, the console). A user
/// object, recognised by its shape (a string <c>id</c> and a string <c>username</c>, wherever it sits: <c>recipients[]</c>,
/// <c>author</c>, <c>member.user</c>, <c>owner</c>…), is replaced by its alias alone (<c>$Operator</c>, <c>$BOT</c>) or, for an
/// account the configuration does not name, by <c>{user#n}</c> in order of first appearance. The JSONL journal keeps the full
/// objects: this class is applied only to the copies made for reading.
/// </summary>
/// <remarks>
/// The alias alone is preferred to a reduced object: the profile fields (<c>username</c>, <c>global_name</c>, <c>avatar</c>,
/// <c>banner</c>, <c>clan</c>, <c>primary_guild</c>, <c>avatar_decoration_data</c>, <c>collectibles</c>,
/// <c>display_name_styles</c>…) are not what any point compares, and a list of reduced objects would have to be kept in step
/// with the fields Discord adds to a user. What the analysis compares (the shape of the channel, <c>type</c>, the absence of
/// <c>name</c>, the number of <c>recipients</c> and who they are) stays visible.
/// </remarks>
internal sealed class UserScrubber
{
    private readonly Dictionary<string, string> _aliasById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _anonymous = new(StringComparer.Ordinal);

    /// <summary>Creates a scrubber that knows the accounts of the run by their alias.</summary>
    /// <param name="aliasById">ID to alias (<c>$Operator</c>).</param>
    public UserScrubber(IEnumerable<KeyValuePair<string, string>>? aliasById = null)
    {
        foreach (var (id, alias) in aliasById ?? [])
        {
            Know(id, alias);
        }
    }

    /// <summary>Declares the alias of an account.</summary>
    public void Know(string id, string alias)
    {
        if (id.Length > 0)
        {
            _aliasById[id] = alias;
        }
    }

    /// <summary>True when the object has the shape of a user: a string <c>id</c> and a string <c>username</c>.</summary>
    public static bool IsUser(JsonObject node) =>
        node["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String
        && node["username"] is JsonValue name && name.GetValueKind() == JsonValueKind.String;

    /// <summary>
    /// Scrubs a tree in place and returns the node to keep in its parent: the same node, or the alias that replaces it when the
    /// node itself is a user.
    /// </summary>
    public JsonNode? Scrub(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject user when IsUser(user):
                return JsonValue.Create(AliasOf(user["id"]!.GetValue<string>()));
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    var replacement = Scrub(child);
                    if (!ReferenceEquals(child, replacement))
                    {
                        obj[key] = replacement;
                    }
                }

                return obj;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    var child = array[i];
                    var replacement = Scrub(child);
                    if (!ReferenceEquals(child, replacement))
                    {
                        array[i] = replacement;
                    }
                }

                return array;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                var text = value.GetValue<string>();
                var scrubbed = ScrubText(text);
                return ReferenceEquals(text, scrubbed) || text == scrubbed ? value : JsonValue.Create(scrubbed);
            default:
                return node;
        }
    }

    /// <summary>
    /// Scrubs a line of text that may embed JSON (an observed body, a mismatch reason): every balanced <c>{…}</c> or
    /// <c>[…]</c> that parses is scrubbed and, only when it held a user, written back in compact form. Other text is untouched.
    /// </summary>
    public string ScrubText(string text)
    {
        if (text.IndexOf('{', StringComparison.Ordinal) < 0 && text.IndexOf('[', StringComparison.Ordinal) < 0)
        {
            return text;
        }

        var result = new StringBuilder();
        var changed = false;
        var i = 0;
        while (i < text.Length)
        {
            var end = text[i] is '{' or '[' ? MatchingEnd(text, i) : -1;
            if (end > i)
            {
                var segment = text[i..(end + 1)];
                if (TryScrubSegment(segment, out var scrubbed))
                {
                    result.Append(scrubbed);
                    changed = true;
                    i = end + 1;
                    continue;
                }
            }

            result.Append(text[i]);
            i++;
        }

        return changed ? result.ToString() : text;
    }

    private bool TryScrubSegment(string segment, out string scrubbed)
    {
        scrubbed = segment;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(segment);
        }
        catch (JsonException)
        {
            return false;
        }

        if (node is null || !ContainsUser(node))
        {
            return false;
        }

        scrubbed = Scrub(node)?.ToJsonString() ?? segment;
        return true;
    }

    private static bool ContainsUser(JsonNode node) => node switch
    {
        JsonObject obj => IsUser(obj) || obj.Any(p => p.Value is not null && ContainsUser(p.Value)),
        JsonArray array => array.Any(n => n is not null && ContainsUser(n)),
        _ => false,
    };

    private string AliasOf(string id)
    {
        if (_aliasById.TryGetValue(id, out var alias))
        {
            return alias;
        }

        if (!_anonymous.TryGetValue(id, out var anonymous))
        {
            anonymous = "{user#" + (_anonymous.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
            _anonymous[id] = anonymous;
        }

        return anonymous;
    }

    /// <summary>The index of the bracket that closes the one at <paramref name="start"/>, strings and escapes respected, or -1.</summary>
    private static int MatchingEnd(string text, int start)
    {
        var depth = 0;
        var inString = false;
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '{' or '[':
                    depth++;
                    break;
                case '}' or ']':
                    depth--;
                    if (depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return -1;
    }
}
