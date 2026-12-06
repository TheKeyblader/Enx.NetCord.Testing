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
    /// <summary>Reads a frame; never throws: a text that is not a frame has no op.</summary>
    public static GatewayFrame Parse(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject root)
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

/// <summary>
/// What a Gateway entry may carry (ADR 0015 section 5): the payload of a frame of a guild outside the whitelist, or of a private
/// dispatch (no <c>guild_id</c>) that concerns an account the configuration does not name, is not written.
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
/// <c>READY</c> and <c>RESUMED</c> are always kept: they say which session a connection has.
/// </remarks>
internal sealed class GatewayFramePrivacy(ProbeConfiguration configuration)
{
    /// <summary>The fields whose value is the ID of an account (a user object is recognized by its shape instead).</summary>
    internal static readonly IReadOnlyList<string> AccountIdFields = ["user_id", "message_author_id", "author_id", "recipient_id", "owner_id", "inviter_id"];

    private const int MaxDepth = 32;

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
    /// The reason the payload is dropped (<c>foreign-guild</c>, <c>foreign-dm</c>, <c>unknown-private-channel</c>), or <see langword="null"/>
    /// to keep it. Idempotent: a kept dispatch of a configured account teaches its channel, calling it twice changes nothing more.
    /// </summary>
    public string? DropReason(GatewayFrame frame)
    {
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
        foreach (var account in named)
        {
            if (account != BotId && !_accounts.Contains(account))
            {
                return "foreign-dm";
            }
        }

        var channel = ChannelOf(frame.Type, data);
        if (named.Count > 0)
        {
            // Every named account is known. A configured one (not the bot alone) makes this channel a channel of the configuration.
            if (channel is not null && named.Any(_accounts.Contains))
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
        ?? (type is not null && type.StartsWith("CHANNEL_", StringComparison.Ordinal) && type != "CHANNEL_PINS_UPDATE" ? data["id"]?.ToString() : null);

    /// <summary>Collects the IDs of the accounts a payload names: user objects (<c>id</c> and <c>username</c> as strings) and the fields of <see cref="AccountIdFields"/>.</summary>
    private static void CollectAccounts(JsonNode? node, HashSet<string> accounts, int depth)
    {
        if (depth > MaxDepth)
        {
            // Too deep to be read: treated as naming an unknown account (a dispatch of Discord is never this nested).
            accounts.Add("<too-deep>");
            return;
        }

        switch (node)
        {
            case JsonObject obj:
                if (obj["id"] is JsonValue id && id.TryGetValue<string>(out var userId) && obj["username"] is JsonValue name && name.GetValueKind() == JsonValueKind.String)
                {
                    accounts.Add(userId);
                }

                foreach (var (key, child) in obj)
                {
                    if (child is JsonValue value && AccountIdFields.Contains(key) && value.TryGetValue<string>(out var fieldId))
                    {
                        accounts.Add(fieldId);
                    }
                    else
                    {
                        CollectAccounts(child, accounts, depth + 1);
                    }
                }

                break;
            case JsonArray array:
                foreach (var child in array)
                {
                    CollectAccounts(child, accounts, depth + 1);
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
    /// <summary>Writes a <c>gateway.frame</c> entry and returns its <c>seq</c>.</summary>
    public static long Frame(
        IJournal journal,
        string? step,
        GatewayFramePrivacy privacy,
        string handle,
        int connection,
        int shard,
        string transport,
        string direction,
        GatewayFrame frame,
        bool auto = false,
        bool refused = false)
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
        if (privacy.DropReason(frame) is { } reason)
        {
            fields["dropped"] = reason;
        }
        else
        {
            fields["payload"] = frame.Root is null ? JsonValue.Create(frame.Text) : BodySanitizer.Body(frame.Text);
        }

        if (auto)
        {
            fields["auto"] = true;
        }

        if (refused)
        {
            fields["refused"] = true;
        }

        return journal.Write("gateway.frame", step, fields);
    }

    /// <summary>Writes a <c>gateway.open</c> entry.</summary>
    public static long Open(IJournal journal, string? step, string handle, int connection, int shard, string transport, Uri uri) =>
        journal.Write("gateway.open", step, new JsonObject
        {
            ["conn"] = connection,
            ["handle"] = handle,
            ["shard"] = shard,
            ["transport"] = transport,
            ["uri"] = uri.ToString(),
        });

    /// <summary>Writes a <c>gateway.close</c> entry.</summary>
    public static long Close(IJournal journal, string? step, string handle, int connection, int shard, string transport, int? code, string? description, string by) =>
        journal.Write("gateway.close", step, new JsonObject
        {
            ["conn"] = connection,
            ["handle"] = handle,
            ["shard"] = shard,
            ["transport"] = transport,
            ["code"] = code,
            ["description"] = description,
            ["by"] = by,
        });
}
