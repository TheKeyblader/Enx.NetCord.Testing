using System.Buffers;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.AuditLog;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The audit log dispatch (<c>gateway-events.mdx</c>, « Guild Audit Log Entry Create »), under <c>GUILD_MODERATION</c>: the entry of
/// <c>GET /guilds/{guild_id}/audit-logs</c> (<see cref="AuditLogWire"/>) with an extra <c>guild_id</c>, and none of the objects the route
/// links. The docs send it only to a bot with <c>VIEW_AUDIT_LOG</c>: the state does not queue the fact otherwise (ADR 0023, § 7), so nothing
/// is judged here. It comes after the dispatches of the action it records, in the order of the facts (hypothesis, UR-245); an entry that
/// absorbs another action publishes no fact, so it sends nothing (documented).
/// </summary>
internal static class AuditLogDispatches
{
    /// <summary>The event of an entry added to the audit log of a guild.</summary>
    public const string EntryCreate = "GUILD_AUDIT_LOG_ENTRY_CREATE";

    /// <summary>Translates a new entry.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch CreateOf(AuditLogEntryCreated created)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            AuditLogWire.ToEntry(created.Entry),
            FakeDiscordJsonContext.Default.AuditLogEntryResponse
        );
        var buffer = new ArrayBufferWriter<byte>(json.Length + 64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("guild_id", DispatchJson.Id(created.Entry.GuildId));
            DispatchJson.CopyProperties(writer, json);
            writer.WriteEndObject();
        }

        return new(EntryCreate, created.Entry.GuildId, buffer.WrittenSpan.ToArray());
    }
}
