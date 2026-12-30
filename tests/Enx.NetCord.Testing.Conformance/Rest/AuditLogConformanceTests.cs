using Enx.NetCord.Testing.Conformance.Contract;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The audit log route (M4-REST-08A) driven through the real NetCord <see cref="RestClient"/>, with its response checked against the OpenAPI
/// contract in strict mode (<c>GuildAuditLogResponse</c>).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class AuditLogConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/audit-logs")]
    public async Task GetGuildAuditLogAsync_EntriesWithAndWithoutAReason_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice, "spam", moderator);
        guild.RemoveMember(bob, moderator);

        var entries = await rest.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(2, entries.Count);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/audit-logs");
    }
}
