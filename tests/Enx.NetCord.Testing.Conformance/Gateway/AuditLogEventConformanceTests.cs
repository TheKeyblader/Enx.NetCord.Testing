using System.Text.Json;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The audit log event received by the real NetCord <see cref="GatewayClient"/>: the entry checked against the schema of the REST resource,
/// which <c>events/gateway-events.mdx</c>, « Guild Audit Log Entry Create », refers to, with its one extra field.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AuditLogEventConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Theory, Parity("GUILD_AUDIT_LOG_ENTRY_CREATE")]
    [InlineData("raid")]
    [InlineData(null)]
    public async Task Entries_WithAndWithoutChangesAndOptions_HaveTheShapeOfTheResourceAndTheirGuild(string? reason)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("VIPs");
        var general = guild.TextChannel("general");
        var (alice, bob) = (guild.Member("alice"), guild.Member("bob"));
        var message = general.Message("spam", alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildModeration });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        var properties = new RestRequestProperties { AuditLogReason = reason };

        await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Nickname = "Ali";
                o.RoleIds = [role];
            },
            properties,
            Ct
        );
        await client.Rest.DeleteMessageAsync(general.Id, message, properties, Ct);
        await client.Rest.KickGuildUserAsync(guild.Id, alice, properties, Ct);
        await client.Rest.BanGuildUserAsync(guild.Id, bob, properties: properties, cancellationToken: Ct);
        await client.Rest.UnbanGuildUserAsync(guild.Id, bob, properties, Ct);
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);

        var entries = discord
            .Recorded.GatewayFrames.Where(static frame => frame.EventName == "GUILD_AUDIT_LOG_ENTRY_CREATE")
            .Select(static frame => frame.Data!.Value)
            .ToArray();
        Assert.Equal([24, 25, 72, 20, 22, 23], entries.Select(static entry => entry.GetProperty("action_type").GetInt32()));
        Assert.All(entries, entry =>
        {
            // « Guild Audit Log Entry Create Event Extra Fields »: guild_id, and the rest is the resource.
            Assert.Equal(ThreadShape.Id(guild.Id), entry.GetProperty("guild_id").GetString());
            ThreadShape.Conforms(WithoutGuild(entry), "AuditLogEntryResponse");
        });
    }

    private static JsonElement WithoutGuild(JsonElement entry) =>
        JsonSerializer.SerializeToElement(
            entry.EnumerateObject().Where(static property => property.Name != "guild_id").ToDictionary(p => p.Name, p => p.Value)
        );
}
