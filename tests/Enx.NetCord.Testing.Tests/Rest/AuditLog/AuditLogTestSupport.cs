using NetCord;
using NetCord.Gateway;
using NetCord.JsonModels;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

internal static class AuditLogTestSupport
{
    /// <summary>The whole audit log of a guild, oldest entry first.</summary>
    public static async Task<RestAuditLogEntry[]> ReadLogAsync(RestClient rest, ulong guildId) =>
        [.. (await rest.GetGuildAuditLogAsync(guildId).ToListAsync(TestContext.Current.CancellationToken)).OrderBy(entry => entry.Id)];

    /// <summary>The changes of an entry as <c>key: old -> new</c> with their raw JSON, <c>none</c> for an omitted side, in wire order.</summary>
    public static string[] ChangesOf(AuditLogEntry entry) =>
        [
            .. entry.Changes.Values.Select(change =>
            {
                var json = ((IJsonModel<JsonAuditLogChange>)change).JsonModel;
                return $"{change.Key}: {json.OldValue?.GetRawText() ?? "none"} -> {json.NewValue?.GetRawText() ?? "none"}";
            }),
        ];

    public static RestRequestProperties Reason(string reason) => new() { AuditLogReason = reason };

    /// <summary>Disconnects a member from voice: NetCord never writes a null <c>channel_id</c>, so the request is sent by hand.</summary>
    public static async Task DisconnectAsync(RestClient rest, ulong guildId, ulong userId)
    {
        using var content = new StringContent("""{"channel_id":null}""", System.Text.Encoding.UTF8, "application/json");
        await using var response = await rest.SendRequestAsync(
            HttpMethod.Patch,
            content,
            $"/guilds/{guildId}/members/{userId}",
            cancellationToken: TestContext.Current.CancellationToken
        );
    }
}
