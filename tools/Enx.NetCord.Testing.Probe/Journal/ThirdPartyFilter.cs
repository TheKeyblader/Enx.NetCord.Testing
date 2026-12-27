using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Journal;

/// <summary>
/// Keeps the data of third parties out of everything that is written (ADR 0015 amendment 15E, reinforced by MP-01T): an
/// object about an account that is neither the bot nor a configured one is replaced by
/// <c>{"dropped":"third-party","ref":"third-party#n"}</c>, and a field that only refers to such an account by the ref.
/// Lists keep their length and order, and the same account keeps the same ref for the whole run.
/// </summary>
/// <remarks>
/// The rules read shapes, not event or route names, so that a payload nothing foresaw fails closed. It works on a copy: the
/// expectations are judged on what Discord answered, held in memory.
/// </remarks>
internal sealed class ThirdPartyFilter
{
    /// <summary>The value of <c>dropped</c>, and the prefix of the refs.</summary>
    public const string Marker = "third-party";

    // The keys whose object is an account even without a username (a partial user).
    private static readonly HashSet<string> UserKeys = new(StringComparer.Ordinal)
    {
        "user",
        "author",
        "recipients",
        "mentions",
        "inviter",
        "target_user",
        "creator",
        "users",
        "nicks",
    };

    // The fields that refer to accounts beside the ones GatewayFramePrivacy already knows.
    private static readonly HashSet<string> OtherReferenceFields = new(StringComparer.Ordinal)
    {
        "creator_id",
        "not_found",
        "removed_member_ids",
        "participants",
        "bot_id",
    };

    // The audit log events (action_type) whose target_id is not an account: a guild, channel, role, invite, webhook, emoji,
    // integration, sticker, event, thread, command, sound, rule or onboarding prompt. Any other one, a new one included, is.
    private static readonly HashSet<int> ActionsOnNoAccount =
    [
        1,
        10,
        11,
        12,
        13,
        14,
        15,
        16,
        30,
        31,
        32,
        33,
        40,
        41,
        42,
        50,
        51,
        52,
        60,
        61,
        62,
        73,
        80,
        81,
        82,
        83,
        84,
        85,
        90,
        91,
        92,
        100,
        101,
        102,
        110,
        111,
        112,
        121,
        130,
        131,
        132,
        140,
        141,
        142,
        163,
        164,
        165,
        166,
        167,
        190,
        191,
        192,
        193,
    ];

    // What a dropped object keeps: where it happened and what it was, never who. A message also keeps what identifies the message;
    // a member keeps its join date, by which UR-028 orders the members, and a search result how the member joined.
    private static readonly string[] Context =
    [
        "guild_id",
        "channel_id",
        "message_id",
        "type",
        "guild_scheduled_event_id",
        "joined_at",
        "join_source_type",
    ];

    // A forwarded message (message_snapshots[].message) names no author: nothing says whose words it holds.
    private static readonly string[] SnapshotContext = ["type", "timestamp", "edited_timestamp", "flags"];

    private static readonly string[] MessageContext =
    [
        "id",
        "type",
        "channel_id",
        "guild_id",
        "timestamp",
        "edited_timestamp",
        "pinned",
        "flags",
    ];

    private readonly HashSet<string> _known;
    private readonly Dictionary<string, string> _refs = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    /// <summary>Creates the filter of a run: the configured accounts and applications are known.</summary>
    public ThirdPartyFilter(ProbeConfiguration configuration)
    {
        _known = new HashSet<string>(configuration.ConfiguredUsers, StringComparer.Ordinal) { TargetPolicy.Sentinel };
        foreach (var id in new[] { configuration.ApplicationId, configuration.Get("SecondBot:ApplicationId") })
        {
            if (id is not null)
            {
                _known.Add(id);
            }
        }
    }

    /// <summary>Declares an account that is not a third party's: the bot, once known.</summary>
    public void Trust(string id)
    {
        lock (_lock)
        {
            _known.Add(id);
        }
    }

    /// <summary>A copy of <paramref name="node"/> without the data of third parties.</summary>
    /// <param name="node">The value to copy.</param>
    /// <param name="removed">How many objects were replaced and references rewritten.</param>
    /// <param name="key">The name of the property the value sits under, when it is known: it says what a bare ID is.</param>
    public JsonNode? Filter(JsonNode? node, out int removed, string? key = null)
    {
        lock (_lock)
        {
            var count = 0;
            var result = Walk(node?.DeepClone(), key, null, ref count);
            // Then every ref learned so far, wherever its ID shows as text: a path, a query, a capture, a property name.
            result = Sweep(result);
            removed = count;
            return result;
        }
    }

    /// <summary>A copy of <paramref name="node"/> without the data of third parties.</summary>
    public JsonNode? Filter(JsonNode? node) => Filter(node, out _);

    /// <summary>True for the trace a dropped object leaves.</summary>
    public static bool IsDropped(JsonNode? node) =>
        node is JsonObject obj && obj["dropped"] is JsonValue value && value.TryGetValue<string>(out var text) && text == Marker;

    private JsonNode? Walk(JsonNode? node, string? key, string? owner, ref int count)
    {
        switch (node)
        {
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    Replace(array, i, Walk(array[i], key, owner, ref count));
                }

                return array;
            case JsonObject obj:
                if (SubjectOf(obj, key, owner) is { } subject)
                {
                    count++;
                    return TraceOf(obj, subject);
                }

                // A permission overwrite or a command permission of a member: the object stays, its ID is an account's.
                if (IsAccountPermission(obj))
                {
                    Refer(obj, "id", ref count);
                }

                // The user who installed the application: {"1": <user id>} beside {"0": <guild id>}.
                if (key == "authorizing_integration_owners")
                {
                    Refer(obj, "1", ref count);
                }

                AuditEntry(obj, ref count);

                // A forwarded message, and the personal account behind an integration: no ID says whose they are.
                if (key == "message_snapshots" && obj["message"] is JsonObject snapshot)
                {
                    count++;
                    obj["message"] = Trace(snapshot, string.Empty, SnapshotContext);
                }

                if (key == "account" && obj["name"] is not null)
                {
                    count++;
                    return Trace(obj, string.Empty, Context);
                }

                // Whose a member without its user is: the user, author or user_id beside it.
                var account = Id(obj["author"] is JsonObject author ? author["id"] : null)
                    ?? Id(obj["user"] is JsonObject user ? user["id"] : null)
                    ?? Id(obj["user_id"])
                    ?? (obj["username"] is not null ? Id(obj["id"]) : null);
                foreach (var name in obj.Select(p => p.Key).ToList())
                {
                    var child = obj[name];
                    var replacement = Walk(child, name, account, ref count);
                    if (!ReferenceEquals(child, replacement))
                    {
                        obj[name] = replacement;
                    }
                }

                return obj;
            default:
                if (key is not null && IsReference(key) && Id(node) is { } id && IsThirdParty(id))
                {
                    count++;
                    return JsonValue.Create(RefOf(id));
                }

                return node;
        }
    }

    // The account the object is about, when it is a third party: "" when nothing says which account it is. Null keeps the object.
    private string? SubjectOf(JsonObject obj, string? key, string? owner)
    {
        // A user object, full or partial. A profile whose ID cannot be read is nobody's we know.
        var isProfile = obj["username"] is JsonValue;
        if (isProfile || (key is not null && UserKeys.Contains(key)))
        {
            if (Id(obj["id"]) is { } id)
            {
                return IsThirdParty(id, anyShape: true) ? id : null;
            }

            if (isProfile)
            {
                return string.Empty;
            }
        }

        // A voice state, a thread member, a typing, a reaction, an audit log entry.
        if (Id(obj["user_id"]) is { } userId && IsThirdParty(userId))
        {
            return userId;
        }

        // A message is its author's.
        if (obj["author"] is JsonObject author && Id(author["id"]) is { } authorId && IsThirdParty(authorId, anyShape: true))
        {
            return authorId;
        }

        // A member, a ban, a presence, a voter: about its user. What has a name (an emoji, a webhook, a sticker) only credits one.
        // A user without a readable ID is judged on its own (above).
        if (obj["user"] is JsonObject user && obj["name"] is null && Id(user["id"]) is { } memberId)
        {
            return IsThirdParty(memberId, anyShape: true) ? memberId : null;
        }

        // An interaction, a search result: about the account its member holds, unless the object names its own.
        if (
            !IsKnownObject(obj["author"])
            && !IsKnownObject(obj["user"])
            && obj["member"] is JsonObject member
            && member["user"] is JsonObject holder
            && Id(holder["id"]) is { } holderId
            && IsThirdParty(holderId, anyShape: true)
        )
        {
            return holderId;
        }

        // A member without its user (resolved.members, MESSAGE_CREATE.member): by its key in a map of IDs, or by its neighbour.
        var shaped = obj["roles"] is JsonArray && (obj.ContainsKey("joined_at") || key is "member" or "members");
        if (obj["user"] is not null || obj["name"] is not null || (!shaped && key != "member"))
        {
            return null;
        }

        var whose = key is not null && IsSnowflake(key) ? key : Id(obj["user_id"]) ?? owner;

        // What sits under "member" without the shape of a guild member (a thread membership) is judged only on whose it is.
        return whose is null ? (shaped ? string.Empty : null)
            : IsThirdParty(whose, anyShape: true) ? whose
            : null;
    }

    private bool IsKnownObject(JsonNode? node) => node is JsonObject obj && Id(obj["id"]) is { } id && _known.Contains(id);

    // The trace of a dropped object, with that of its member so that a path to what a member keeps (joined_at) still reads.
    private JsonObject TraceOf(JsonObject obj, string subject)
    {
        var trace = Trace(obj, subject, obj["author"] is null ? Context : MessageContext);
        if (obj["member"] is JsonObject member)
        {
            trace["member"] = Trace(member, subject, Context);
        }

        return trace;
    }

    private JsonObject Trace(JsonObject obj, string subject, string[] context)
    {
        var trace = new JsonObject { ["dropped"] = Marker };
        if (subject.Length > 0)
        {
            trace["ref"] = RefOf(subject);
        }

        foreach (var name in context)
        {
            if (obj[name] is JsonValue value)
            {
                trace[name] = value.DeepClone();
            }
        }

        return trace;
    }

    // A field that names an account, in an object that stays.
    private void Refer(JsonObject obj, string name, ref int count)
    {
        if (Id(obj[name]) is { } id && IsThirdParty(id))
        {
            count++;
            obj[name] = RefOf(id);
        }
    }

    // An audit log entry: its target is an account unless the action says otherwise, and what changed of a third party is theirs.
    private void AuditEntry(JsonObject obj, ref int count)
    {
        if (!int.TryParse(Id(obj["action_type"]), out var action))
        {
            return;
        }

        // A channel overwrite of a member.
        if (action is 13 or 14 or 15 && obj["options"] is JsonObject options && Id(options["type"]) is "1")
        {
            Refer(options, "id", ref count);
        }

        if (ActionsOnNoAccount.Contains(action) || Id(obj["target_id"]) is not { } target || !IsThirdParty(target))
        {
            return;
        }

        count++;
        obj["target_id"] = RefOf(target);
        foreach (var name in (string[])["changes", "reason"])
        {
            if (obj[name] is not null)
            {
                obj[name] = new JsonObject { ["dropped"] = Marker };
            }
        }
    }

    // In a user object the ID names an account whatever it looks like; in a lone field, only a snowflake does (a cursor "1" names nobody).
    private bool IsThirdParty(string id, bool anyShape = false) => (anyShape || IsSnowflake(id)) && id.Length > 0 && !_known.Contains(id);

    // {id, type: member, allow, deny} of a channel, {id, type: user, permission} of a command.
    private static bool IsAccountPermission(JsonObject obj) =>
        Id(obj["type"]) switch
        {
            "1" or "member" => obj.ContainsKey("allow") && obj.ContainsKey("deny"),
            "2" => obj.ContainsKey("permission"),
            _ => false,
        };

    private static bool IsReference(string key) => GatewayFramePrivacy.IsAccountIdField(key) || OtherReferenceFields.Contains(key);

    private static bool IsSnowflake(string text) => text.Length is >= 15 and <= 20 && text.All(char.IsAsciiDigit);

    private static string? Id(JsonNode? node) =>
        node is JsonValue value
            ? value.GetValueKind() switch
            {
                JsonValueKind.String => value.GetValue<string>(),
                JsonValueKind.Number => value.ToString(),
                _ => null,
            }
            : null;

    private string RefOf(string id)
    {
        if (!_refs.TryGetValue(id, out var reference))
        {
            reference = Marker + "#" + (_refs.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _refs[id] = reference;
        }

        return reference;
    }

    private JsonNode? Sweep(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    Replace(array, i, Sweep(array[i]));
                }

                return array;
            case JsonObject obj:
                var rewritten = new JsonObject();
                foreach (var (name, child) in obj.ToList())
                {
                    obj.Remove(name);
                    rewritten[SweepText(name)] = Sweep(child);
                }

                return rewritten;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                var text = value.GetValue<string>();
                var swept = SweepText(text);
                return text == swept ? value : JsonValue.Create(swept);
            case JsonValue value
                when value.GetValueKind() == JsonValueKind.Number
                    && IsSnowflake(value.ToString())
                    && _refs.TryGetValue(value.ToString(), out var reference):
                return JsonValue.Create(reference);
            default:
                return node;
        }
    }

    private string SweepText(string text)
    {
        // Only snowflakes: a short odd ID would rewrite unrelated text.
        foreach (var (id, reference) in _refs)
        {
            if (IsSnowflake(id) && text.Contains(id, StringComparison.Ordinal))
            {
                text = text.Replace(id, reference, StringComparison.Ordinal);
            }
        }

        return text;
    }

    private static void Replace(JsonArray array, int index, JsonNode? replacement)
    {
        if (!ReferenceEquals(array[index], replacement))
        {
            array[index] = replacement;
        }
    }
}
