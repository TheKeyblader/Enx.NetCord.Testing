using System.Globalization;
using System.Net;
using System.Text.Json;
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
    [Parity("GET /guilds/{guild_id}/roles")]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    public async Task GetGuildRolesAsync_BotRoleAndOrdinaryRoles_TagsOnlyTheManagedOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        var botRole = guild.BotRoleId!.Value;
        using var rest = discord.CreateRestClient();

        var roles = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);
        AssertManagedBotRole(discord, roles.Single(r => r.Id == botRole), RoleIn(LastBody(discord), botRole));
        foreach (var ordinary in new[] { guild.Id, moderators })
        {
            AssertOrdinaryRole(roles.Single(r => r.Id == ordinary), RoleIn(LastBody(discord), ordinary));
        }

        var managed = await rest.GetGuildRoleAsync(guild.Id, botRole, cancellationToken: Ct);
        AssertManagedBotRole(discord, managed, LastBody(discord));
        foreach (var ordinary in new[] { guild.Id, moderators })
        {
            var role = await rest.GetGuildRoleAsync(guild.Id, ordinary, cancellationToken: Ct);
            AssertOrdinaryRole(role, LastBody(discord));
        }

        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}/roles", "GET /guilds/{guild_id}/roles/{role_id}");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("PATCH /guilds/{guild_id}")]
    public async Task GetAndModifyGuildAsync_BotRoleAndOrdinaryRoles_TagsOnlyTheManagedOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        var botRole = guild.BotRoleId!.Value;
        using var rest = discord.CreateRestClient();

        var read = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        AssertManagedBotRole(discord, read.Roles[botRole], RoleIn(LastBody(discord).GetProperty("roles"), botRole));
        AssertOrdinaryRole(read.Roles[moderators], RoleIn(LastBody(discord).GetProperty("roles"), moderators));

        var modified = await rest.ModifyGuildAsync(guild.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        AssertManagedBotRole(discord, modified.Roles[botRole], RoleIn(LastBody(discord).GetProperty("roles"), botRole));
        AssertOrdinaryRole(modified.Roles[moderators], RoleIn(LastBody(discord).GetProperty("roles"), moderators));

        ContractAssert.Conforms(discord, "GET /guilds/{guild_id}", "PATCH /guilds/{guild_id}");
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRoleAsync_ManagedBotRole_KeepsItsTagsAndConforms()
    {
        await using var discord = FakeDiscord.Create();
        // The owner: the bot's own role is not below itself, so an administrator alone could not write it.
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId);
        var moderators = guild.Role("Moderators");
        var botRole = guild.BotRoleId!.Value;
        using var rest = discord.CreateRestClient();

        var renamed = await rest.ModifyGuildRoleAsync(guild.Id, botRole, o => o.Name = "Renamed", cancellationToken: Ct);
        AssertManagedBotRole(discord, renamed, LastBody(discord));

        var moved = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(moderators) { Position = 2 }],
            cancellationToken: Ct
        );
        AssertManagedBotRole(discord, moved.Single(r => r.Id == botRole), RoleIn(LastBody(discord), botRole));
        AssertOrdinaryRole(moved.Single(r => r.Id == moderators), RoleIn(LastBody(discord), moderators));

        ContractAssert.Conforms(discord, "PATCH /guilds/{guild_id}/roles/{role_id}", "PATCH /guilds/{guild_id}/roles");
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    public async Task CreateAndModifyGuildRoleAsync_PermissionsAbove32Bits_RoundTripAsStrings()
    {
        const Permissions created = Permissions.RequestToSpeak | Permissions.PinMessages;
        const Permissions modified = created | Permissions.BypassSlowmode;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Permissions = created }, cancellationToken: Ct);
        AssertPermissions(created, role, LastBody(discord));

        var updated = await rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Permissions = modified, cancellationToken: Ct);
        AssertPermissions(modified, updated, LastBody(discord));

        var read = await rest.GetGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct);
        AssertPermissions(modified, read, LastBody(discord));

        ContractAssert.Conforms(
            discord,
            "POST /guilds/{guild_id}/roles",
            "PATCH /guilds/{guild_id}/roles/{role_id}",
            "GET /guilds/{guild_id}/roles/{role_id}"
        );
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("GET /guilds/{guild_id}")]
    public async Task GetGuildRolesAsync_PermissionsAbove53Bits_AreNotRounded()
    {
        // No permission defines these bits yet: the seed writes them, to prove the 64-bit set survives the JSON and NetCord.
        const Permissions wide = (Permissions)((1UL << 63) | (1UL << 53) | 1UL);
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Wide");
        guild.SetRolePermissions(role, wide);
        using var rest = discord.CreateRestClient();

        var listed = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);
        AssertPermissions(wide, listed.Single(r => r.Id == role), RoleIn(LastBody(discord), role));

        var read = await rest.GetGuildRoleAsync(guild.Id, role, cancellationToken: Ct);
        AssertPermissions(wide, read, LastBody(discord));

        var readGuild = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        AssertPermissions(wide, readGuild.Roles[role], RoleIn(LastBody(discord).GetProperty("roles"), role));

        ContractAssert.Conforms(
            discord,
            "GET /guilds/{guild_id}/roles",
            "GET /guilds/{guild_id}/roles/{role_id}",
            "GET /guilds/{guild_id}"
        );
    }

    private static JsonElement LastBody(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    private static JsonElement RoleIn(JsonElement roles, ulong id) =>
        roles.EnumerateArray().Single(r => r.GetProperty("id").GetString() == id.ToString(CultureInfo.InvariantCulture));

    // "Tags with type null represent booleans": present and null when true, absent when false (permissions.mdx, Role Tags Structure), so
    // none of them is written for a bot's role.
    // Assumption, to confirm (UR-193, step 1): a bot's role has no integration_id, which the docs do not say either way; bot_id is then
    // its only tag.
    private static void AssertManagedBotRole(FakeDiscord discord, Role role, JsonElement wire)
    {
        Assert.True(role.Managed);
        var tags = Assert.IsType<RoleTags>(role.Tags);
        Assert.Equal(discord.ApplicationId, tags.BotId);
        Assert.Equal((null, null), (tags.IntegrationId, tags.SubscriptionListingId));
        Assert.Equal((false, false, false), (tags.IsPremiumSubscriber, tags.IsAvailableForPurchase, tags.GuildConnections));

        Assert.True(wire.GetProperty("managed").GetBoolean());
        var tag = Assert.Single(wire.GetProperty("tags").EnumerateObject());
        Assert.Equal(("bot_id", discord.ApplicationId.ToString(CultureInfo.InvariantCulture)), (tag.Name, tag.Value.GetString()));
    }

    private static void AssertOrdinaryRole(Role role, JsonElement wire)
    {
        Assert.False(role.Managed);
        Assert.Null(role.Tags);
        Assert.False(wire.GetProperty("managed").GetBoolean());
        Assert.False(wire.TryGetProperty("tags", out _));
    }

    private static void AssertPermissions(Permissions expected, Role role, JsonElement wire)
    {
        Assert.Equal(expected, role.Permissions);
        Assert.Equal(((ulong)expected).ToString(CultureInfo.InvariantCulture), wire.GetProperty("permissions").GetString());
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
