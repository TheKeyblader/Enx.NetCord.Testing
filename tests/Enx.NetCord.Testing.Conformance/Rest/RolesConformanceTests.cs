using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Guild role routes (M1-REST-08) driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI
/// contract in strict mode: <c>GuildRoleResponse</c> (with its <c>colors</c>) and the lists of it.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class RolesConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    public async Task GetGuildRolesAsync_GuildWithRoles_ReturnsThemAndConformsToTheListOfGuildRoleResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildRoleAsync(
            guild.Id,
            moderators,
            o =>
            {
                o.Hoist = true;
                o.UnicodeIcon = "🛡️";
            },
            cancellationToken: Ct
        );

        var roles = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);

        // The bot's managed role comes with the guild: its tags are part of the checked contract.
        Assert.Equal([guild.Id, guild.BotRoleId!.Value, moderators], roles.Select(r => r.Id));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    [Parity("10004")]
    public async Task GetGuildRolesAsync_UnknownGuild_Returns10004WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    public async Task GetGuildRoleAsync_SeededRole_ReturnsItAndConformsToGuildRoleResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var role = await rest.GetGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);

        Assert.Equal("Moderators", role.Name);
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("10011")]
    public async Task GetGuildRoleAsync_UnknownRole_Returns10011WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(guild.Id, 424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10011), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_RoleWithColorsAndIcon_ReturnsItAndConformsToGuildRoleResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties
            {
                Name = "Moderators",
                Permissions = Permissions.ManageMessages,
                Colors = new RoleColorsProperties(new Color(0x112233)) { SecondaryColor = new Color(0x445566) },
                Hoist = true,
                Mentionable = true,
                Icon = new ImageProperties(ImageFormat.Png, new byte[] { 1, 2, 3 }),
                UnicodeIcon = "🛡️",
            },
            cancellationToken: Ct
        );

        Assert.Equal("Moderators", role.Name);
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("30005")]
    public async Task CreateGuildRoleAsync_GuildAtTheLimit_Returns30005WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        for (var i = 1; i < 250; i++)
        {
            guild.Role($"role-{i}");
        }

        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildRoleAsync(guild.Id, new RoleProperties(), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 30005), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_Entries_ReturnTheRolesAndConformToTheListOfGuildRoleResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        var first = guild.Role("First");
        var second = guild.Role("Second");
        using var rest = discord.CreateRestClient();

        var roles = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(first) { Position = 2 }, new RolePositionProperties(second) { Position = 1 }],
            cancellationToken: Ct
        );

        Assert.Equal([0, 2, 1], roles.Select(r => r.RawPosition));
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_MovingTheEveryoneRole_ReturnsTheRolesUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        using var rest = discord.CreateRestClient();

        var roles = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(guild.Id) { Position = 3 }],
            cancellationToken: Ct
        );

        Assert.Equal(0, Assert.Single(roles).RawPosition);
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_Fields_ReturnTheRoleAndConformToGuildRoleResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var role = await rest.ModifyGuildRoleAsync(
            guild.Id,
            moderators,
            o =>
            {
                o.Name = "Admins";
                o.Permissions = Permissions.ManageGuild;
                o.Colors = new RoleColorsProperties(new Color(0xABCDEF));
                o.Hoist = true;
                o.Icon = new ImageProperties(ImageFormat.Png, new byte[] { 9, 9 });
            },
            cancellationToken: Ct
        );

        Assert.Equal("Admins", role.Name);
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    public async Task ModifyGuildRoleAsync_InvalidName_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRoleAsync(guild.Id, moderators, o => o.Name = new string('n', 101), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_Role_Succeeds204AndConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        await rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);

        Assert.DoesNotContain(await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct), r => r.Id == moderators);
        ContractAssert.Conforms(discord, "DELETE /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50028")]
    public async Task DeleteGuildRoleAsync_TheEveryoneRole_Returns50028WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(guild.Id, guild.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.BadRequest, 50028), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "DELETE /guilds/{guild_id}/roles/{role_id}");
    }
}
