using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// Keeps the personal data of accounts out of what is meant to be copied (the Markdown summary, the console). A user
/// object, recognised by its shape (a string <c>id</c> and a string <c>username</c>, wherever it sits: <c>recipients[]</c>,
/// <c>author</c>, <c>member.user</c>, <c>owner</c>…), is replaced by its alias alone (<c>$Operator</c>, <c>$BOT</c>) or, for an
/// account the configuration does not name, by <c>{user#n}</c> in order of first appearance. A presence (<c>user.id</c> and
/// <c>status</c> or <c>activities</c>) becomes <c>{presence of $alias}</c>; a member without its <c>user</c> (<c>joined_at</c> and
/// <c>roles</c>, as in <c>resolved.members</c> or <c>MESSAGE_CREATE.member</c>) becomes <c>{member of $alias}</c> when its key or a
/// neighbouring <c>author</c>/<c>user</c>/<c>user_id</c> says whose it is, <c>{member#n}</c> otherwise; a member that keeps its
/// <c>user</c> loses its <c>nick</c>, <c>avatar</c>, <c>banner</c> and <c>avatar_decoration_data</c>. The JSONL journal keeps the
/// full objects of the accounts the configuration names (third parties are left out before, <see cref="ThirdPartyFilter"/>):
/// this class is applied only to the copies made for reading.
/// </summary>
/// <remarks>
/// The alias alone is preferred to a reduced object: the profile fields (<c>username</c>, <c>global_name</c>, <c>avatar</c>,
/// <c>banner</c>, <c>clan</c>, <c>primary_guild</c>, <c>avatar_decoration_data</c>, <c>collectibles</c>,
/// <c>display_name_styles</c>…) are not what any point compares, and a list of reduced objects would have to be kept in step
/// with the fields Discord adds to a user. What the analysis compares (the shape of the channel, <c>type</c>, the absence of
/// <c>name</c>, the number of <c>recipients</c> and who they are) stays visible.
/// </remarks>
internal sealed partial class UserScrubber
{
    private readonly Dictionary<string, string> _aliasById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _anonymous = new(StringComparer.Ordinal);
    private int _members;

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
        node["id"] is JsonValue id
        && id.GetValueKind() == JsonValueKind.String
        && node["username"] is JsonValue name
        && name.GetValueKind() == JsonValueKind.String;

    /// <summary>
    /// True when the object has the shape of a guild member: a string <c>joined_at</c> and a <c>roles</c> array. A member carries
    /// a <c>nick</c>, an <c>avatar</c> and a <c>banner</c> of its own, with or without its <c>user</c>.
    /// </summary>
    public static bool IsMember(JsonObject node) =>
        node["joined_at"] is JsonValue joined && joined.GetValueKind() == JsonValueKind.String && node["roles"] is JsonArray;

    /// <summary>
    /// True when the object has the shape of a presence: a <c>user</c> with a string <c>id</c>, and a <c>status</c> or
    /// <c>activities</c> (a custom status or a game is personal).
    /// </summary>
    public static bool IsPresence(JsonObject node) =>
        node["user"] is JsonObject user
        && user["id"] is JsonValue id
        && id.GetValueKind() == JsonValueKind.String
        && ((node["status"] is JsonValue status && status.GetValueKind() == JsonValueKind.String) || node["activities"] is JsonArray);

    /// <summary>
    /// The accounts the configuration does not name, by ID, with the <c>{user#n}</c> they were given. The summary adds them to its
    /// aliases, so that the same ID elsewhere (<c>recipient_id</c>, <c>user_id</c>, a key of <c>resolved</c>) reads the same.
    /// </summary>
    public IReadOnlyDictionary<string, string> Anonymous => _anonymous;

    /// <summary>
    /// Scrubs a tree in place and returns the node to keep in its parent: the same node, or the alias that replaces it when the
    /// node itself is a user, a presence or a member without its <c>user</c>.
    /// </summary>
    public JsonNode? Scrub(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject presence when IsPresence(presence):
                return JsonValue.Create("{presence of " + AliasOf(presence["user"]!["id"]!.GetValue<string>()) + "}");
            case JsonObject user when IsUser(user):
                return JsonValue.Create(AliasOf(user["id"]!.GetValue<string>()));
            case JsonObject member when IsMember(member) && member["user"] is null:
                return MemberAlias(null, null);
            case JsonObject obj:
                if (IsMember(obj))
                {
                    // A member with its user: the user becomes an alias below; its own profile fields go.
                    foreach (var field in MemberProfileFields)
                    {
                        obj.Remove(field);
                    }
                }

                var neighbour = NeighbourId(obj);
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[key];
                    var replacement =
                        child is JsonObject member && IsMember(member) && member["user"] is null
                            ? MemberAlias(key, neighbour)
                            : Scrub(child);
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
        text = ScrubProfilePaths(text);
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

    /// <summary>
    /// The value to show for a scalar read on <paramref name="path"/> (<c>avatar</c>, <c>recipients[0].username</c>): the field
    /// name alone when it is part of an account's profile. <see langword="null"/> means the value is kept: the path is not a
    /// profile field, the value is not a string or a number, or it identifies nobody (<c>absent</c>, the discriminator <c>0</c>).
    /// </summary>
    public static string? ProfileMask(string path, JsonNode? value)
    {
        var leaf = ProfilePath().Match(path);
        if (!leaf.Success || value is not JsonValue scalar)
        {
            return null;
        }

        var text = scalar.GetValueKind() == JsonValueKind.String ? scalar.GetValue<string>() : scalar.ToJsonString();
        var harmless =
            scalar.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number)
            || text is "absent" or ""
            || (leaf.Groups["leaf"].Value == "discriminator" && text == "0");
        return harmless ? null : Placeholder(leaf.Groups["leaf"].Value);
    }

    /// <summary>
    /// Masks the profile values that a line quotes by their path, in the two forms the evaluator writes: the observation
    /// (<c>avatar = "…"</c>) and the reason of a mismatch (<c>body avatar: "…" instead of …</c>).
    /// </summary>
    private static string ScrubProfilePaths(string text) =>
        QuotedProfileValue()
            .Replace(text, match =>
            {
                var path = match.Groups["path"].Value;
                string? mask;
                try
                {
                    mask = ProfileMask(path, JsonNode.Parse(match.Groups["value"].Value));
                }
                catch (Exception exception) when (exception is JsonException or InvalidOperationException)
                {
                    // Quoted like a value but not JSON ("C:\d", a raw line break, 007): it cannot be judged, so it is masked.
                    mask = Placeholder(ProfilePath().Match(path).Groups["leaf"].Value);
                }

                return mask is null ? match.Value : match.Groups["before"].Value + path + match.Groups["separator"].Value + mask;
            });

    private static string Placeholder(string field) => "<profile " + field + ">";

    private const string ProfileFields = "username|global_name|discriminator|avatar|banner|accent_color|email|nick|display_name";

    [GeneratedRegex(@"(?:^|\.)(?<leaf>" + ProfileFields + @")$")]
    private static partial Regex ProfilePath();

    [GeneratedRegex(
        @"(?<before>^|, |body )(?<path>(?:[A-Za-z0-9_\[\]]+\.)*(?:"
            + ProfileFields
            + @"))(?<separator> = |: )(?<value>""(?:[^""\\]|\\.)*""|-?\d+(?![\w.]))"
    )]
    private static partial Regex QuotedProfileValue();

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

    private static bool ContainsUser(JsonNode node) =>
        node switch
        {
            JsonObject obj => IsUser(obj) || IsMember(obj) || IsPresence(obj) || obj.Any(p => p.Value is not null && ContainsUser(p.Value)),
            JsonArray array => array.Any(n => n is not null && ContainsUser(n)),
            _ => false,
        };

    private static readonly string[] MemberProfileFields = ["nick", "avatar", "banner", "avatar_decoration_data"];

    /// <summary>The ID of the account a neighbouring field of <paramref name="obj"/> names (<c>author</c>, <c>user</c>, <c>user_id</c>), if any.</summary>
    private static string? NeighbourId(JsonObject obj)
    {
        foreach (var name in new[] { "author", "user" })
        {
            if (obj[name] is JsonObject account && account["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String)
            {
                return id.GetValue<string>();
            }
        }

        return obj["user_id"] is JsonValue userId && userId.GetValueKind() == JsonValueKind.String ? userId.GetValue<string>() : null;
    }

    /// <summary>
    /// A member without its <c>user</c>: <c>{member of $Operator}</c> when its key in a map of IDs (<c>resolved.members</c>) or a
    /// neighbouring field says whose it is, otherwise <c>{member#n}</c>.
    /// </summary>
    private JsonNode MemberAlias(string? key, string? neighbourId)
    {
        if (key is { Length: >= 15 } && key.All(char.IsAsciiDigit))
        {
            return JsonValue.Create("{member of " + AliasOf(key) + "}");
        }

        if (neighbourId is not null)
        {
            return JsonValue.Create("{member of " + AliasOf(neighbourId) + "}");
        }

        _members++;
        return JsonValue.Create("{member#" + _members.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
    }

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
