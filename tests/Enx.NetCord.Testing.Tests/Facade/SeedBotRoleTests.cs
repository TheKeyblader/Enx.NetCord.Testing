using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>The managed role of the bot in a seeded guild (M4-REST-05A, ADR 0019, §§ 3 and 4).</summary>
public sealed class SeedBotRoleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<Role>> RolesOf(FakeDiscord discord, ulong guildId)
    {
        using var rest = discord.CreateRestClient();
        return await rest.GetGuildRolesAsync(guildId, cancellationToken: Ct);
    }

    private static async Task<IReadOnlyList<ulong>> BotRoleIds(FakeDiscord discord, ulong guildId)
    {
        using var rest = discord.CreateRestClient();
        return (await rest.GetGuildUserAsync(guildId, discord.ApplicationId, cancellationToken: Ct)).RoleIds;
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    public async Task Guild_Default_TheBotHasItsManagedAdministratorRoleAtTheTop()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var roles = await RolesOf(discord, guild.Id);

        var role = Assert.Single(roles, role => role.Id == guild.BotRoleId);
        Assert.True(role.Managed);
        Assert.Equal((249, Permissions.Administrator), (role.RawPosition, role.Permissions));
        Assert.Equal(discord.ApplicationId, role.Tags!.BotId);
        Assert.Equal(discord.State.FindUser(discord.ApplicationId)!.Username, role.Name);
        Assert.Equal([role.Id], await BotRoleIds(discord, guild.Id));
        Assert.Null(roles.Single(other => other.Id == guild.Id).Tags);
        Assert.DoesNotContain(
            "\"tags\"",
            discord.Recorded.Requests[0].ResponseBody!.Value.EnumerateArray().First().GetRawText(),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task Guild_BotPermissions_AreWhatItsRoleGrants()
    {
        await using var discord = FakeDiscord.Create();

        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.KickUsers);

        var role = Assert.Single(await RolesOf(discord, guild.Id), role => role.Id == guild.BotRoleId);
        Assert.Equal(Permissions.KickUsers, role.Permissions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Guild_WithoutPermissionsOrWithoutTheBot_HasNoBotRole(bool withBot)
    {
        await using var discord = FakeDiscord.Create();

        var guild = withBot ? discord.Seed.Guild("Test", botPermissions: 0) : discord.Seed.Guild("Test", withBot: false);

        Assert.Null(guild.BotRoleId);
        if (withBot)
        {
            Assert.Equal(guild.Id, Assert.Single(await RolesOf(discord, guild.Id)).Id);
            Assert.Empty(await BotRoleIds(discord, guild.Id));
        }
    }

    [Fact]
    public async Task Guild_Default_AllocatesTheRoleIdAfterTheOwners()
    {
        await using var discord = FakeDiscord.Create();

        var guild = discord.Seed.Guild("Test");

        Assert.True(guild.BotRoleId > guild.OwnerId);
        Assert.True(guild.OwnerId > guild.Id);
    }

    [Fact]
    public async Task Role_Seeded_IsBelowTheBotRoleUnlessAboveIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var first = guild.Role("first");
        var above = guild.Role("above", options: new() { AboveBot = true });
        var second = guild.Role("second");
        var higher = guild.Role("higher", options: new() { AboveBot = true });

        var positions = (await RolesOf(discord, guild.Id)).ToDictionary(role => role.Id, role => role.RawPosition);
        Assert.Equal((1, 250, 2, 251), (positions[first], positions[above], positions[second], positions[higher]));
    }

    [Fact]
    public async Task Role_AboveTheBotOfAGuildWithoutItsRole_IsAboveThatRankToo()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);

        var above = guild.Role("above", options: new() { AboveBot = true });

        Assert.Equal(250, Assert.Single(await RolesOf(discord, guild.Id), role => role.Id == above).RawPosition);
    }

    [Fact]
    public async Task Role_WithTheBotRole_The250thRoleIsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var index = 0; index < 248; index++)
        {
            guild.Role($"role {index}");
        }

        var exception = Assert.Throws<InvalidOperationException>(() => guild.Role("one too many"));

        Assert.Equal($"Guild {guild.Id} already has 250 roles.", exception.Message);
    }

    [Fact]
    public async Task Member_WithTheBotRole_IsRefusedByTheSeedAndNothingIsWritten()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var message = $"Role {guild.BotRoleId} is the managed role of the bot.";

        var given = Assert.Throws<InvalidOperationException>(() => guild.SetMemberRoles(alice, [guild.BotRoleId!.Value]));
        var born = Assert.Throws<InvalidOperationException>(() =>
            guild.Member("bob", options: new() { RoleIds = [guild.BotRoleId!.Value] })
        );

        Assert.Equal((message, message), (given.Message, born.Message));
        Assert.Empty(discord.State.FindMember(guild.Id, alice)!.RoleIds);
        using var rest = discord.CreateRestClient();
        var members = await rest.GetGuildUsersAsync(guild.Id).ToListAsync(Ct);
        Assert.Equal(3, members.Count); // the bot, the owner and alice: bob was not created
    }

    [Fact]
    public async Task SetMemberRoles_OfTheBot_AlwaysKeepsItsManagedRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");

        guild.SetMemberRoles(discord.ApplicationId, [mods]);
        var withMods = await BotRoleIds(discord, guild.Id);
        guild.SetMemberRoles(discord.ApplicationId, []);

        Assert.Equal([mods, guild.BotRoleId!.Value], withMods);
        Assert.Equal([guild.BotRoleId!.Value], await BotRoleIds(discord, guild.Id));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_BotRole_Returns50013AndKeepsIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildRoleAsync(guild.Id, guild.BotRoleId!.Value, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50013), (exception.StatusCode, exception.Error!.Code));
        Assert.Contains(await RolesOf(discord, guild.Id), role => role.Id == guild.BotRoleId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    public async Task AddOrRemoveGuildUserRoleAsync_BotRole_Returns50013(bool add)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            add
                ? rest.AddGuildUserRoleAsync(guild.Id, alice, guild.BotRoleId!.Value, cancellationToken: Ct)
                : rest.RemoveGuildUserRoleAsync(guild.Id, discord.ApplicationId, guild.BotRoleId!.Value, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50013), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(discord.State.FindMember(guild.Id, alice)!.RoleIds);
        Assert.Equal([guild.BotRoleId!.Value], await BotRoleIds(discord, guild.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_RolesThatGiveOrTakeTheBotRole_Returns50013(bool toAnotherMember)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var mods = guild.Role("mods");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildUserAsync(
                guild.Id,
                toAnotherMember ? alice : discord.ApplicationId,
                options => options.RoleIds = toAnotherMember ? [guild.BotRoleId!.Value] : [mods],
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50013), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(discord.State.FindMember(guild.Id, alice)!.RoleIds);
        Assert.Equal([guild.BotRoleId!.Value], await BotRoleIds(discord, guild.Id));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_RolesOfTheBotThatKeepItsRole_Succeeds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildUserAsync(
            guild.Id,
            discord.ApplicationId,
            options => options.RoleIds = [guild.BotRoleId!.Value, mods],
            cancellationToken: Ct
        );

        Assert.Equal([guild.BotRoleId!.Value, mods], await BotRoleIds(discord, guild.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BotLeaving_TakesItsManagedRoleWithIt(bool bySeed)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        if (bySeed)
        {
            guild.RemoveMember(discord.ApplicationId);
        }
        else
        {
            using var rest = discord.CreateRestClient();
            await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        }

        Assert.Null(discord.State.FindRole(guild.BotRoleId!.Value));

        // A later addition is an ordinary membership, without a managed role.
        guild.Member(discord.ApplicationId);
        Assert.Empty(await BotRoleIds(discord, guild.Id));
        Assert.Equal(guild.Id, Assert.Single(await RolesOf(discord, guild.Id)).Id);
    }

    [Fact]
    public async Task SetRolePermissions_OfTheBotRole_TakesAPermissionFromTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);
        await rest.TriggerTypingAsync(general.Id, cancellationToken: Ct);

        guild.SetRolePermissions(guild.BotRoleId!.Value, 0);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.TriggerTypingAsync(general.Id, cancellationToken: Ct));
        Assert.Equal(50013, exception.Error!.Code);
    }

    [Fact]
    public async Task Guild_Default_ThePermissionsAreReadInTheStateOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        var member = discord.State.FindMember(guild.Id, discord.ApplicationId)!;

        Assert.Equal([guild.BotRoleId!.Value], member.RoleIds);
        Assert.Equal((ulong)Permissions.Administrator, discord.State.FindRole(guild.BotRoleId.Value)!.Permissions);
        Assert.Equal(discord.ApplicationId, discord.State.FindRole(guild.BotRoleId.Value)!.BotId);
    }
}
