using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>Users routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.</summary>
[Trait("Category", "Conformance")]
public sealed class UsersConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /users/@me")]
    public async Task GetCurrentUserAsync_Bot_ReturnsTheBotAndConformsToUserPIIResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var user = await rest.GetCurrentUserAsync(cancellationToken: Ct);

        Assert.Equal(discord.ApplicationId, user.Id);
        Assert.False(string.IsNullOrEmpty(user.Username));
        Assert.True(user.IsBot);
        ContractAssert.Conforms(discord, "GET /users/@me");
    }

    [Fact]
    [Parity("PATCH /users/@me")]
    public async Task ModifyCurrentUserAsync_Username_ReturnsTheUpdatedBotAndConformsToUserPIIResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var user = await rest.ModifyCurrentUserAsync(o => o.Username = "RenamedBot", cancellationToken: Ct);

        Assert.Equal("RenamedBot", user.Username);
        Assert.Equal("RenamedBot", (await rest.GetCurrentUserAsync(cancellationToken: Ct)).Username);
        ContractAssert.Conforms(discord, "PATCH /users/@me", "GET /users/@me");
    }

    [Fact]
    [Parity("GET /users/{user_id}")]
    public async Task GetUserAsync_SeededUser_ReturnsItAndConformsToUserResponse()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();

        var user = await rest.GetUserAsync(aliceId, cancellationToken: Ct);

        Assert.Equal(aliceId, user.Id);
        Assert.Equal("alice", user.Username);
        Assert.False(user.IsBot);
        ContractAssert.Conforms(discord, "GET /users/{user_id}");
    }

    [Fact]
    [Parity("GET /users/{user_id}")]
    [Parity("10013")]
    public async Task GetUserAsync_UnknownUser_Returns10013WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetUserAsync(123456789, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10013, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /users/{user_id}");
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_SeededGuilds_ListsThemAndConformsToMyGuildResponse()
    {
        await using var discord = FakeDiscord.Create();
        var home = discord.Seed.Guild("Home");
        discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { WithCounts = true }).ToListAsync(Ct);

        var listed = Assert.Single(guilds);
        Assert.Equal(home.Id, listed.Id);
        Assert.Equal(2, listed.ApproximateUserCount); // the bot and the owner
        ContractAssert.Conforms(discord, "GET /users/@me/guilds");
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    [Parity("50035")]
    public async Task GetCurrentUserGuildsAsync_InvalidLimit_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", "?limit=201", cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /users/@me/guilds");
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_Member_Returns204AndConformsToTheOperation()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
        ContractAssert.Conforms(discord, "DELETE /users/@me/guilds/{guild_id}", "GET /users/@me/guilds");
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("10004")]
    public async Task LeaveGuildAsync_UnknownGuild_Returns10004WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(123456789, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "DELETE /users/@me/guilds/{guild_id}");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    public async Task GetDMChannelAsync_SeededUser_ReturnsADmChannelAndConformsToPrivateChannelResponse()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();

        var channel = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);

        Assert.IsType<DMChannel>(channel);
        Assert.Equal(aliceId, Assert.Single(channel.Users.Values).Id);
        ContractAssert.Conforms(discord, "POST /users/@me/channels");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50033")]
    public async Task GetDMChannelAsync_UnknownRecipient_Returns50033WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(123456789, cancellationToken: Ct));

        // Observed (UR-003).
        Assert.Equal((HttpStatusCode.BadRequest, 50033), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /users/@me/channels");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50007")]
    public async Task GetDMChannelAsync_TheBotItself_Returns50007WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(discord.ApplicationId, cancellationToken: Ct));

        // The 400 is observed for another bot and applied to the bot itself by analogy (UR-003).
        Assert.Equal((HttpStatusCode.BadRequest, 50007), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /users/@me/channels");
    }
}
