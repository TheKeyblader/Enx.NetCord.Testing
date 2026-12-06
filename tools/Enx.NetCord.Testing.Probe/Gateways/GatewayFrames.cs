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
/// message of an account the configuration does not name, is not written.
/// </summary>
internal sealed class GatewayFramePrivacy(ProbeConfiguration configuration)
{
    private readonly HashSet<string> _guilds = new(configuration.WhitelistedGuilds, StringComparer.Ordinal);
    private readonly HashSet<string> _accounts = new(configuration.ConfiguredUsers, StringComparer.Ordinal);

    /// <summary>The bot user, once known: its own messages are not a third party's.</summary>
    public string? BotId { get; set; }

    /// <summary>The reason the payload is dropped (<c>foreign-guild</c>, <c>foreign-dm</c>), or <see langword="null"/> to keep it.</summary>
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

        if (frame.Type is "MESSAGE_CREATE" or "MESSAGE_UPDATE" && data["author"] is JsonObject author && author["id"]?.ToString() is { } authorId)
        {
            return authorId == BotId || _accounts.Contains(authorId) ? null : "foreign-dm";
        }

        return null;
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
