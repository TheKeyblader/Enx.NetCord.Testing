using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>A Gateway frame read from its text: op, event name, sequence number and payload.</summary>
/// <param name="Text">The text as received or sent.</param>
/// <param name="Op">The opcode, or <see langword="null"/> when the text is not a frame.</param>
/// <param name="Type">The event name (<c>t</c>).</param>
/// <param name="Sequence">The sequence number (<c>s</c>).</param>
/// <param name="Data">The payload (<c>d</c>), or <see langword="null"/>.</param>
/// <param name="Root">The whole frame, or <see langword="null"/> when the text is not JSON.</param>
internal sealed record GatewayFrame(string Text, int? Op, string? Type, long? Sequence, JsonNode? Data, JsonObject? Root)
{
    // JsonNode reads an object when a property is first asked for: without this, a repeated name would throw there, far from Parse.
    private static readonly JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Reads a frame; never throws: a text that is not a frame has no op, and neither has one that repeats a property name, of
    /// which nothing says which value counts.
    /// </summary>
    public static GatewayFrame Parse(string text)
    {
        try
        {
            if (JsonNode.Parse(text, documentOptions: Strict) is JsonObject root)
            {
                var op = root["op"] is JsonValue o && o.TryGetValue<int>(out var number) ? number : (int?)null;
                var type = root["t"] is JsonValue t && t.GetValueKind() == JsonValueKind.String ? t.GetValue<string>() : null;
                var sequence = root["s"] is JsonValue s && s.TryGetValue<long>(out var seq) ? seq : (long?)null;
                return new GatewayFrame(text, op, type, sequence, root["d"], root);
            }
        }
        catch (JsonException)
        {
            // Not JSON: journaled as text.
        }

        return new GatewayFrame(text, null, null, null, null, null);
    }

    /// <summary>The <c>guild_id</c> a dispatch belongs to (<c>id</c> of a guild event), or <see langword="null"/>.</summary>
    public string? GuildId =>
        Op == 0 && Data is JsonObject data
            ? data["guild_id"]?.ToString() ?? (Type is "GUILD_CREATE" or "GUILD_UPDATE" or "GUILD_DELETE" ? data["id"]?.ToString() : null)
            : null;
}

/// <summary>A frame as the probe may read it: what <see cref="GatewayFramePrivacy.Screen"/> gives the journal and every reader.</summary>
/// <param name="Frame">The frame, without the elements that were left out; a frame dropped as <c>third-party</c> has lost its <c>d</c>.</param>
/// <param name="DropReason">Why the whole payload is not written, or <see langword="null"/>.</param>
/// <param name="Filtered">How many elements were left out of each list of the payload (no ID, no name), or <see langword="null"/>.</param>
internal sealed record ScreenedFrame(GatewayFrame Frame, string? DropReason, JsonObject? Filtered);

/// <summary>
/// What a Gateway entry may carry (ADR 0015 section 5): the payload of a frame of a guild outside the whitelist, or of a private
/// dispatch (no <c>guild_id</c>) that concerns an account the configuration does not name, is not written; in every guild, the presence,
/// voice state or member of an account that is neither the bot nor a <c>Users:*</c> is left out (<see cref="Screen"/>).
/// </summary>
/// <remarks>
/// The rule for a private dispatch is general, not a list of event names (MP-03D, UR-069), so that an event the list forgot (or one Discord
/// adds) fails closed:
/// <list type="number">
/// <item>A dispatch that names an account the probe does not know (the bot and the configured accounts are known) is dropped
/// (<c>foreign-dm</c>). An account is named by a user object (<c>id</c> and <c>username</c>, wherever it is nested: <c>author</c>,
/// <c>user</c>, <c>recipients[]</c>, <c>mentions[]</c>, <c>referenced_message.author</c>…) or by one of the ID fields
/// <see cref="AccountIdFields"/> (<c>user_id</c> of <c>TYPING_START</c> and of the reactions, <c>message_author_id</c>…).</item>
/// <item>A dispatch that names no account but a private channel (<c>MESSAGE_DELETE</c>, <c>MESSAGE_DELETE_BULK</c>,
/// <c>MESSAGE_REACTION_REMOVE_ALL</c>, <c>MESSAGE_REACTION_REMOVE_EMOJI</c>, <c>CHANNEL_PINS_UPDATE</c>…) says nothing about who the other
/// party is: it is dropped (<c>unknown-private-channel</c>) unless that channel is known (<see cref="TrustChannel"/>: a channel of the
/// configuration, one the run created, or learned from a kept dispatch that names a configured account and the channel). A dispatch of the
/// bot alone (its own message) is kept and teaches nothing.</item>
/// <item>A dispatch that names neither (<c>READY</c>, <c>RESUMED</c>…) is kept.</item>
/// </list>
/// <c>READY</c> and <c>RESUMED</c> are always kept: they say which session a connection has. A frame received that cannot be read (not a JSON
/// object, or deeper than the 64 levels <c>JsonNode.Parse</c> accepts) is dropped as <c>unreadable</c>: nothing can tell what it names.
/// The channel is learned only from the actors of a kept dispatch (<c>author</c>, <c>user</c>, <c>user_id</c>, <c>recipients</c> at the first
/// level of the payload), all of them configured accounts: never from a mention, a cited message or the bot alone.
/// </remarks>
internal sealed class GatewayFramePrivacy(ProbeConfiguration configuration)
{
    /// <summary>The fields whose value is the ID of an account (a user object is recognized by its shape instead).</summary>
    internal static readonly IReadOnlyList<string> AccountIdFields =
    [
        "user_id",
        "message_author_id",
        "author_id",
        "recipient_id",
        "owner_id",
        "inviter_id",
    ];

    /// <summary>The keys whose object (or array of objects) is an account: any <c>id</c> in it names one, with or without a <c>username</c>.</summary>
    internal static readonly IReadOnlyList<string> AccountKeys = ["user", "author", "recipients", "mentions", "member"];

    private const int MaxDepth = 32;

    private const string ThirdParty = "third-party";

    // The dispatches that are about one account, with the path of its ID: of a third party, the whole payload is dropped.
    private static readonly Dictionary<string, string[]> MemberDispatches = new(StringComparer.Ordinal)
    {
        ["PRESENCE_UPDATE"] = ["user", "id"],
        ["VOICE_STATE_UPDATE"] = ["user_id"],
        ["VOICE_CHANNEL_EFFECT_SEND"] = ["user_id"],
        ["GUILD_MEMBER_ADD"] = ["user", "id"],
        ["GUILD_MEMBER_UPDATE"] = ["user", "id"],
        ["GUILD_MEMBER_REMOVE"] = ["user", "id"],
    };

    // The lists of a dispatch whose elements are about one account each, with the path of its ID: those of third parties are left out.
    private static readonly Dictionary<string, (string List, string[] Id)[]> MemberLists = new(StringComparer.Ordinal)
    {
        ["GUILD_CREATE"] = [("members", ["user", "id"]), ("presences", ["user", "id"]), ("voice_states", ["user_id"])],
        ["GUILD_MEMBERS_CHUNK"] = [("members", ["user", "id"]), ("presences", ["user", "id"])],
        // removed_member_ids is a list of bare IDs: the element is the account itself (empty path).
        ["THREAD_MEMBERS_UPDATE"] = [("added_members", ["user_id"]), ("removed_member_ids", [])],
        // The memberships Discord sends are those of the current user: any other would be a third party's.
        ["THREAD_LIST_SYNC"] = [("members", ["user_id"])],
    };

    private readonly HashSet<string> _guilds = new(configuration.WhitelistedGuilds, StringComparer.Ordinal);
    private readonly HashSet<string> _accounts = new(configuration.ConfiguredUsers, StringComparer.Ordinal);
    private readonly HashSet<string> _channels = new(configuration.ConfiguredChannels, StringComparer.Ordinal);
    private readonly object _lock = new();

    /// <summary>The bot user, once known: its own messages are not a third party's.</summary>
    public string? BotId { get; set; }

    /// <summary>
    /// Declares a channel the probe knows is not a third party's: a channel of the configuration (<c>Channels:*</c>), a channel the run created in a
    /// guild of the whitelist (a Discord dispatch of a guild channel carries <c>guild_id</c>, but the probe does not depend on it to read its own
    /// evidence), or a private channel it knows to be with its configured accounts only. The dispatches that name only that channel are kept.
    /// </summary>
    public void TrustChannel(string channelId)
    {
        lock (_lock)
        {
            _channels.Add(channelId);
        }
    }

    /// <summary>
    /// The one entry of a frame into the probe: <see cref="DropReason"/>, then, for a frame received and kept, the presences, voice states and
    /// members of third parties are removed (whatever the guild). <b>Asked once per frame</b>, when it is received; the journal, the
    /// expectations, the captures, the observations, the summary and the console all read what this returns, never the frame received.
    /// </summary>
    /// <param name="frame">The frame as received or sent.</param>
    /// <param name="inbound">True for a frame received from Discord.</param>
    public ScreenedFrame Screen(GatewayFrame frame, bool inbound = true)
    {
        var reason = DropReason(frame, inbound);
        if (reason is not null || !inbound || frame is not { Op: 0, Type: { } type })
        {
            return new(frame, reason, null);
        }

        if (MemberDispatches.TryGetValue(type, out var id))
        {
            return IsKnownElement(frame.Data, id) ? new(frame, null, null) : new(WithoutData(frame), ThirdParty, null);
        }

        if (!MemberLists.TryGetValue(type, out var lists))
        {
            return new(frame, null, null);
        }

        if (frame.Data is not JsonObject)
        {
            return new(WithoutData(frame), ThirdParty, null);
        }

        var root = (JsonObject)frame.Root!.DeepClone();
        var data = (JsonObject)root["d"]!;
        var filtered = new JsonObject();
        foreach (var (list, path) in lists)
        {
            if (data[list] is not { } node)
            {
                continue;
            }

            if (node is not JsonArray elements)
            {
                // Not the list the docs describe: nothing says whom it holds.
                data.Remove(list);
                filtered[list] = 1;
                continue;
            }

            var removed = 0;
            for (var index = elements.Count - 1; index >= 0; index--)
            {
                if (!IsKnownElement(elements[index], path))
                {
                    elements.RemoveAt(index);
                    removed++;
                }
            }

            if (removed > 0)
            {
                filtered[list] = removed;
            }
        }

        return filtered.Count == 0 ? new(frame, null, null) : new(GatewayFrame.Parse(root.ToJsonString()), null, filtered);
    }

    // True when the account the element is about is read at its path and is the bot or a Users:*, and so is every other account it names.
    private bool IsKnownElement(JsonNode? element, string[] path)
    {
        var node = element;
        foreach (var key in path)
        {
            node = (node as JsonObject)?[key];
        }

        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.String || !IsKnownAccount(value.GetValue<string>()))
        {
            return false;
        }

        var named = new HashSet<string>(StringComparer.Ordinal);
        CollectAccounts(element, named, 0);
        return named.All(IsKnownAccount);
    }

    private bool IsKnownAccount(string id) => id == BotId || _accounts.Contains(id);

    private static GatewayFrame WithoutData(GatewayFrame frame)
    {
        var root = (JsonObject)frame.Root!.DeepClone();
        root.Remove("d");
        return GatewayFrame.Parse(root.ToJsonString());
    }

    /// <summary>
    /// The reason the payload is dropped (<c>foreign-guild</c>, <c>foreign-dm</c>, <c>unknown-private-channel</c>, <c>unreadable</c>), or
    /// <see langword="null"/> to keep it. <b>Not idempotent, and not to be asked twice for a frame</b>: a kept dispatch of a configured account
    /// teaches its channel, so the answer for the same frame can change as the run goes on. The routes of the run call <see cref="Screen"/>,
    /// which asks it once, when the frame is received.
    /// </summary>
    /// <param name="frame">The frame.</param>
    /// <param name="inbound">True for a frame received from Discord: one that cannot be read is dropped (<c>unreadable</c>), whatever it holds.</param>
    public string? DropReason(GatewayFrame frame, bool inbound = true)
    {
        if (inbound && frame.Root is null)
        {
            // JsonNode.Parse refuses a text deeper than 64 levels (and anything that is not a JSON object): nothing can tell what it names.
            return "unreadable";
        }

        if (frame.Op != 0 || frame.Data is not JsonObject data)
        {
            return null;
        }

        if (frame.GuildId is { } guild)
        {
            return _guilds.Contains(guild) ? null : "foreign-guild";
        }

        if (frame.Type is "READY" or "RESUMED")
        {
            return null;
        }

        var named = new HashSet<string>(StringComparer.Ordinal);
        CollectAccounts(data, named, 0);
        if (!named.All(IsKnownAccount))
        {
            return "foreign-dm";
        }

        var channel = ChannelOf(frame.Type, data);
        if (named.Count > 0)
        {
            // Every named account is known. The channel is learned only from the ACTORS of the dispatch (author, user, recipients: the first level
            // of the payload), and only when every one of them is a configured account: a mention of the operator in a message of the bot in
            // a stranger's DM, or the bot acting alone, teaches nothing.
            // Never from a frame the tool sends: what it wrote proves nothing about who is in the channel.
            if (inbound && channel is not null && Actors(data) is { Count: > 0 } actors && actors.All(_accounts.Contains))
            {
                TrustChannel(channel);
            }

            return null;
        }

        if (channel is null)
        {
            return null;
        }

        // No account is named: nothing says who the other party is, so the channel must be one the probe knows.
        lock (_lock)
        {
            return _channels.Contains(channel) ? null : "unknown-private-channel";
        }
    }

    /// <summary>The private channel a dispatch is about: <c>channel_id</c>, or the <c>id</c> of a <c>CHANNEL_*</c> event.</summary>
    private static string? ChannelOf(string? type, JsonObject data) =>
        data["channel_id"]?.ToString()
        ?? (
            type is not null && type.StartsWith("CHANNEL_", StringComparison.Ordinal) && type != "CHANNEL_PINS_UPDATE"
                ? data["id"]?.ToString()
                : null
        );

    /// <summary>
    /// The accounts that ACT in a dispatch, read at the first level of its payload only: <c>author.id</c>, <c>user.id</c>, <c>user_id</c> and the
    /// <c>id</c> of each of <c>recipients</c>. A mention, a cited message or any nested object is not an actor.
    /// </summary>
    private static HashSet<string> Actors(JsonObject data)
    {
        var actors = new HashSet<string>(StringComparer.Ordinal);
        AddId(actors, (data["author"] as JsonObject)?["id"]);
        AddId(actors, (data["user"] as JsonObject)?["id"]);
        AddId(actors, data["user_id"]);
        if (data["recipients"] is JsonArray recipients)
        {
            foreach (var recipient in recipients)
            {
                AddId(actors, (recipient as JsonObject)?["id"]);
            }
        }

        return actors;
    }

    /// <summary>Adds the text of an ID that is a string or a number; anything else names nobody.</summary>
    private static void AddId(HashSet<string> accounts, JsonNode? node)
    {
        if (node is JsonValue value)
        {
            switch (value.GetValueKind())
            {
                case JsonValueKind.String:
                    if (value.GetValue<string>() is { Length: > 0 } text)
                    {
                        accounts.Add(text);
                    }

                    break;
                case JsonValueKind.Number:
                    accounts.Add(value.ToString());
                    break;
            }
        }
    }

    /// <summary>True for a field that holds the ID (or the IDs) of an account: <see cref="AccountIdFields"/> and anything ending in <c>user_id</c> or <c>user_ids</c>.</summary>
    internal static bool IsAccountIdField(string key) =>
        AccountIdFields.Contains(key)
        || key.EndsWith("user_id", StringComparison.Ordinal)
        || key.EndsWith("user_ids", StringComparison.Ordinal);

    /// <summary>
    /// Collects the IDs of the accounts a payload names: a user object (<c>id</c> and <c>username</c> as strings), <b>every</b> <c>id</c> under
    /// the keys of <see cref="AccountKeys"/> (even without a <c>username</c>: a partial user, a member), and the fields of <see cref="IsAccountIdField"/>
    /// (a string, a number, or an array of them).
    /// </summary>
    private static void CollectAccounts(JsonNode? node, HashSet<string> accounts, int depth, bool accountObject = false)
    {
        if (depth > MaxDepth)
        {
            // Deeper than the rule reads, though the text still parsed (JsonNode.Parse stops at 64 levels, 33 to 64 reach here): an unknown account.
            accounts.Add("<too-deep>");
            return;
        }

        switch (node)
        {
            case JsonObject obj:
                if (
                    obj["id"] is JsonValue id
                    && (accountObject || (obj["username"] is JsonValue name && name.GetValueKind() == JsonValueKind.String))
                )
                {
                    AddId(accounts, id);
                }

                foreach (var (key, child) in obj)
                {
                    if (IsAccountIdField(key))
                    {
                        AddId(accounts, child);
                        if (child is JsonArray ids)
                        {
                            foreach (var item in ids)
                            {
                                AddId(accounts, item);
                            }
                        }
                    }
                    else
                    {
                        CollectAccounts(child, accounts, depth + 1, AccountKeys.Contains(key));
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    CollectAccounts(child, accounts, depth + 1, accountObject);
                }

                break;
        }
    }

    /// <summary>True when a <c>GUILD_CREATE</c> names a guild outside the whitelist: the run stops.</summary>
    public bool IsForeignGuildCreate(GatewayFrame frame) =>
        frame is { Op: 0, Type: "GUILD_CREATE" } && frame.GuildId is { } guild && !_guilds.Contains(guild);
}

/// <summary>Writes the <c>gateway.*</c> entries of the journal, the same for the NetCord route and the raw route.</summary>
internal static class GatewayJournal
{
    /// <summary>
    /// Writes a <c>gateway.frame</c> entry and returns its <c>seq</c>. <paramref name="frame"/>, <paramref name="dropReason"/> and
    /// <paramref name="filtered"/> come from <see cref="GatewayFramePrivacy.Screen"/>, asked once by the caller for this frame: the entry
    /// carries <c>dropped</c> and no <c>payload</c> when there is a reason, and <c>filtered</c> (a count per list) when elements were left out.
    /// </summary>
    public static long Frame(
        IJournal journal,
        string? step,
        string? dropReason,
        string handle,
        int connection,
        int shard,
        string transport,
        string direction,
        GatewayFrame frame,
        bool auto = false,
        bool refused = false,
        bool binary = false,
        JsonObject? filtered = null
    )
    {
        var fields = new JsonObject
        {
            ["conn"] = connection,
            ["handle"] = handle,
            ["shard"] = shard,
            ["transport"] = transport,
            ["dir"] = direction,
            ["op"] = frame.Op,
            ["t"] = frame.Type,
            ["s"] = frame.Sequence,
        };
        if (dropReason is not null)
        {
            fields["dropped"] = dropReason;
        }
        else
        {
            fields["payload"] = frame.Root is null
                ? JsonValue.Create(frame.Text)
                : BodySanitizer.Body(frame.Text, thirdParties: journal.ThirdParties);
        }

        if (filtered is not null)
        {
            fields["filtered"] = filtered;
        }

        if (auto)
        {
            fields["auto"] = true;
        }

        if (refused)
        {
            fields["refused"] = true;
        }

        if (binary)
        {
            fields["binary"] = true;
        }

        return journal.Write("gateway.frame", step, fields);
    }

    /// <summary>Writes a <c>gateway.open</c> entry.</summary>
    public static long Open(IJournal journal, string? step, string handle, int connection, int shard, string transport, Uri uri) =>
        journal.Write(
            "gateway.open",
            step,
            new JsonObject
            {
                ["conn"] = connection,
                ["handle"] = handle,
                ["shard"] = shard,
                ["transport"] = transport,
                ["uri"] = uri.ToString(),
            }
        );

    /// <summary>Writes a <c>gateway.close</c> entry.</summary>
    public static long Close(
        IJournal journal,
        string? step,
        string handle,
        int connection,
        int shard,
        string transport,
        int? code,
        string? description,
        string by
    ) =>
        journal.Write(
            "gateway.close",
            step,
            new JsonObject
            {
                ["conn"] = connection,
                ["handle"] = handle,
                ["shard"] = shard,
                ["transport"] = transport,
                ["code"] = code,
                ["description"] = description,
                ["by"] = by,
            }
        );
}
