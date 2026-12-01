using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Guild ban routes (M1-REST-09) driven through the real NetCord <see cref="RestClient"/>, with every response checked against the
/// OpenAPI contract in strict mode: the ban object (<c>GuildBanResponse</c>), its list and the bulk ban response (<c>BulkBanUsersResponse</c>).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class BansConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_Member_BansThemAndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.BanGuildUserAsync(guild.Id, alice, 3600, new RestRequestProperties { AuditLogReason = "spam" }, Ct);

        Assert.Equal("spam", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
        ContractAssert.Conforms(discord, "PUT /guilds/{guild_id}/bans/{user_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    public async Task GetGuildBanAsync_BannedUser_ReturnsItAndConformsToGuildBanResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        var ban = await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct);

        Assert.Equal((alice, (string?)null), (ban.User.Id, ban.Reason));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/bans/{user_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10026")]
    public async Task GetGuildBanAsync_UserWhoIsNotBanned_Returns10026WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10026), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/bans/{user_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task GetGuildBansAsync_SeveralBans_ReturnsThemAndConformsToTheListOfGuildBanResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = discord.Seed.User("bob");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, alice, properties: new RestRequestProperties { AuditLogReason = "r" }, cancellationToken: Ct);
        await rest.BanGuildUserAsync(guild.Id, bob, cancellationToken: Ct);

        var bans = await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal([alice, bob], bans.Select(b => b.User.Id));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/bans");
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task UnbanGuildUserAsync_BannedUser_Returns204AndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        await rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        Assert.Empty(await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct));
        ContractAssert.Conforms(discord, "DELETE /guilds/{guild_id}/bans/{user_id}");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BanGuildUsersAsync_SeveralUsers_ReturnsBannedAndFailedUsersAndConformsToBulkBanUsersResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = discord.Seed.User("bob");
        using var rest = discord.CreateRestClient();

        var result = await rest.BanGuildUsersAsync(guild.Id, [alice, bob, 424242], 60, cancellationToken: Ct);

        Assert.Equal([alice, bob], result.BannedUsers);
        Assert.Equal([424242UL], result.FailedUsers);
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/bulk-ban");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("500000")]
    public async Task BanGuildUsersAsync_NobodyCanBeBanned_Returns500000WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUsersAsync(guild.Id, [424242], cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.InternalServerError, 500000), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/bulk-ban");
    }
}
