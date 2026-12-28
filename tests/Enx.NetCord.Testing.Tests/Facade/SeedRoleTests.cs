using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary><c>SeededRoleOptions</c> and <c>SetRolePermissions</c> (M1-06H, amendment 04P of ADR 0004).</summary>
public sealed class SeedRoleTests
{
    // A bit NetCord does not name: the seed keeps it, as the route does.
    private const Permissions UnnamedBit = (Permissions)(1UL << 62);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Permissions Everyone => (Permissions)FakeDiscordState.DefaultEveryonePermissions;

    private static Permissions All => (Permissions)FakeDiscordState.AllPermissions;

    // A modal submission carries the same permissions as a command, but needs none of the user (M2-11C): these tests take them all away.
    private static async Task<Interaction> InteractionOf(FakeDiscord discord, ulong userId, ulong channelId)
    {
        Interaction? received = null;
        await discord
            .Interactions.ModalSubmit("form", userId, channelId)
            .WithText("name", "value")
            .ExecuteAsync(
                interaction =>
                {
                    received = interaction;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );
        return received!;
    }

    private static async Task<Permissions> MemberPermissionsOf(FakeDiscord discord, ulong userId, ulong channelId) =>
        ((GuildInteractionUser)(await InteractionOf(discord, userId, channelId)).User).Permissions;

    private static async Task<Permissions> AppPermissionsOf(FakeDiscord discord, ulong userId, ulong channelId) =>
        (await InteractionOf(discord, userId, channelId)).AppPermissions;

    private static async Task<Role> ReadRole(FakeDiscord discord, ulong guildId, ulong roleId)
    {
        using var rest = discord.CreateRestClient();
        var roles = await rest.GetGuildRolesAsync(guildId, cancellationToken: Ct);
        return roles.Single(role => role.Id == roleId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Role_WithoutSettings_GrantsNothingAndStacksOnTop(bool emptyOptions)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("first");

        var second = guild.Role("second", options: emptyOptions ? new() : null);

        Assert.Empty(discord.Recorded.Requests);
        var read = await ReadRole(discord, guild.Id, second);
        Assert.Equal(default, read.Permissions);
        Assert.Equal(0, read.Colors.PrimaryColor.RawValue);
        Assert.False(read.Hoist);
        Assert.False(read.Mentionable);
        Assert.Equal((1, 2), ((await ReadRole(discord, guild.Id, first)).RawPosition, read.RawPosition));
    }

    [Theory]
    [InlineData("permissions")]
    [InlineData("color")]
    [InlineData("hoist")]
    [InlineData("mentionable")]
    [InlineData("all")]
    public async Task Role_WithSettings_IsBornWithThemWithoutARestRequest(string setting)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        bool Has(string name) => setting == name || setting == "all";
        var permissions = Has("permissions") ? Permissions.KickUsers | Permissions.ManageMessages | UnnamedBit : default;
        var color = Has("color") ? new Color(0x12, 0x34, 0x56) : default;

        var role = guild.Role(
            "mods",
            options: new()
            {
                Permissions = permissions,
                Color = color,
                Hoist = Has("hoist"),
                Mentionable = Has("mentionable"),
            }
        );

        Assert.Empty(discord.Recorded.Requests);
        var read = await ReadRole(discord, guild.Id, role);
        Assert.Equal(permissions, read.Permissions);
        Assert.Equal(color.RawValue, read.Colors.PrimaryColor.RawValue);
        Assert.Equal(Has("hoist"), read.Hoist);
        Assert.Equal(Has("mentionable"), read.Mentionable);
    }

    [Fact]
    public async Task Role_WithAnExplicitIdAndSettings_TakesBoth()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        const ulong Id = 900_000_000_000_000_000;

        var role = guild.Role("mods", Id, new() { Permissions = Permissions.KickUsers });

        Assert.Equal(Id, role);
        Assert.Equal(Permissions.KickUsers, (await ReadRole(discord, guild.Id, Id)).Permissions);
    }

    [Fact]
    [Parity("field:guild-context")]
    public async Task Role_Permissions_AddToThoseOfEveryoneForItsMembersOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var mods = guild.Role("mods", options: new() { Permissions = Permissions.KickUsers });
        var bob = guild.Member("bob", options: new() { RoleIds = [mods] });
        var carol = guild.Member("carol");

        Assert.Equal(Everyone | Permissions.KickUsers, await MemberPermissionsOf(discord, bob, general.Id));
        Assert.Equal(Everyone, await MemberPermissionsOf(discord, carol, general.Id));
    }

    [Fact]
    public async Task Role_Administrator_GivesItsMemberEveryPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var admins = guild.Role("admins", options: new() { Permissions = Permissions.Administrator });
        var bob = guild.Member("bob", options: new() { RoleIds = [admins] });

        Assert.Equal(All, await MemberPermissionsOf(discord, bob, general.Id));
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task Role_GivenToTheBot_CountsInTheAppPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var role = guild.Role("bot", options: new() { Permissions = Permissions.KickUsers });

        guild.SetMemberRoles(discord.ApplicationId, [role]);

        Assert.Equal(Everyone | Permissions.KickUsers, await AppPermissionsOf(discord, alice, general.Id));
    }

    [Fact]
    [Parity("field:app_permissions")]
    public async Task SetRolePermissions_Everyone_ChangesWhatTheBotAndTheMembersCanDoAtOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);

        Assert.Empty(discord.Recorded.Requests);
        Assert.Equal(Permissions.ViewChannel, await AppPermissionsOf(discord, alice, general.Id));
        Assert.Equal(Permissions.ViewChannel, await MemberPermissionsOf(discord, alice, general.Id));
    }

    [Fact]
    public async Task SetRolePermissions_EveryoneToNone_LeavesOnlyTheOwnerWithPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        guild.SetRolePermissions(guild.Id, 0);

        Assert.Equal(default, await MemberPermissionsOf(discord, alice, general.Id));
        Assert.Equal(All, await MemberPermissionsOf(discord, guild.OwnerId, general.Id));
    }

    [Fact]
    public async Task SetRolePermissions_ARole_ReplacesItsPermissionsAndKeepsItsOtherSettings()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role(
            "mods",
            options: new()
            {
                Permissions = Permissions.KickUsers,
                Color = new Color(1, 2, 3),
                Hoist = true,
                Mentionable = true,
            }
        );

        guild.SetRolePermissions(role, Permissions.ManageMessages | UnnamedBit);

        var read = await ReadRole(discord, guild.Id, role);
        Assert.Equal(Permissions.ManageMessages | UnnamedBit, read.Permissions);
        Assert.Equal(new Color(1, 2, 3).RawValue, read.Colors.PrimaryColor.RawValue);
        Assert.True(read.Hoist);
        Assert.True(read.Mentionable);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task SetRolePermissions_ARoleOfTheBot_IsReadInTheGuildsOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var role = guild.Role("bot", options: new() { Permissions = Permissions.KickUsers });
        guild.SetMemberRoles(discord.ApplicationId, [role]);
        using var rest = discord.CreateRestClient();

        var born = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
        guild.SetRolePermissions(role, Permissions.BanUsers);
        var changed = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));

        Assert.Equal(Everyone | Permissions.KickUsers, born.Permissions);
        Assert.Equal(Everyone | Permissions.BanUsers, changed.Permissions);
    }

    [Fact]
    public async Task SetRolePermissions_RoleBecomesAdministrator_RefusesANewTimeoutAndKeepsTheOldOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("mods");
        var bob = guild.Member("bob", options: new() { RoleIds = [role] });
        var carol = guild.Member("carol", options: new() { RoleIds = [role] });
        guild.SetMemberTimeout(bob, TimeSpan.FromHours(1));

        guild.SetRolePermissions(role, Permissions.Administrator);

        Assert.Throws<InvalidOperationException>(() => guild.SetMemberTimeout(carol, TimeSpan.FromHours(1)));
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), discord.State.FindMember(guild.Id, bob)!.CommunicationDisabledUntil);
    }

    [Fact]
    public async Task SetRolePermissions_SameValue_PublishesNothingAndAChangePublishesOneRoleUpdatedWithoutAnId()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("mods", options: new() { Permissions = Permissions.KickUsers });
        var calls = ids.Calls;
        using var subscription = discord.State.SubscribeGateway();

        guild.SetRolePermissions(role, Permissions.KickUsers);
        Assert.Empty(Drain(subscription));

        guild.SetRolePermissions(role, Permissions.BanUsers);
        Assert.Equal(role, Assert.IsType<RoleUpdated>(Assert.Single(Drain(subscription))).Role.Id);
        Assert.Equal(calls, ids.Calls);
    }

    [Fact]
    public async Task RoleAndSetRolePermissions_GuildWithoutTheBot_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);

        var role = guild.Role("mods", options: new() { Permissions = Permissions.KickUsers });
        guild.SetRolePermissions(role, Permissions.BanUsers);
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);

        Assert.Equal((ulong)Permissions.BanUsers, discord.State.FindRole(role)!.Permissions);
        Assert.Equal((ulong)Permissions.ViewChannel, discord.State.FindRole(guild.Id)!.Permissions);
    }

    [Fact]
    public async Task RoleAndSetRolePermissions_Refusals_ThrowWithTheirMessageAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("foreign");
        var stale = new SeededGuild(discord, 424242, ownerId: 1);
        using var subscription = discord.State.SubscribeGateway();

        foreach (var roleId in new[] { 424242UL, foreign, other.Id })
        {
            var unknown = Assert.Throws<InvalidOperationException>(() => guild.SetRolePermissions(roleId, Permissions.KickUsers));
            Assert.Equal($"Role {roleId} does not exist in this guild of this fake.", unknown.Message);
        }

        Assert.Equal("Guild 424242 does not exist in this fake.", Assert.Throws<InvalidOperationException>(() => stale.Role("x")).Message);
        Assert.Equal(
            "Guild 424242 does not exist in this fake.",
            Assert.Throws<InvalidOperationException>(() => stale.SetRolePermissions(1, Permissions.KickUsers)).Message
        );
        Assert.Equal(
            $"The snowflake {foreign} was already assigned in this fake.",
            Assert.Throws<InvalidOperationException>(() => guild.Role("taken", foreign)).Message
        );
        Assert.Equal("name", Assert.Throws<ArgumentNullException>(() => guild.Role(null!)).ParamName);
        Assert.Equal("id", Assert.Throws<ArgumentOutOfRangeException>(() => guild.Role("zero", 0)).ParamName);

        Assert.Empty(Drain(subscription));
        Assert.Equal(default, discord.State.FindRole(foreign)!.Permissions);
    }

    [Fact]
    public async Task Role_Beyond250Roles_ThrowsWithItsMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        for (var i = 1; i < FakeDiscordState.MaxRolesPerGuild; i++)
        {
            guild.Role($"r{i}");
        }

        var refused = Assert.Throws<InvalidOperationException>(() => guild.Role("late"));

        Assert.Equal($"Guild {guild.Id} already has 250 roles.", refused.Message);
    }

    [Fact]
    public async Task RoleAndSetRolePermissions_DisposedFake_ThrowObjectDisposedException()
    {
        var disposed = FakeDiscord.Create();
        var guild = disposed.Seed.Guild("Gone");
        await disposed.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => guild.Role("mods", options: new() { Hoist = true }));
        Assert.Throws<ObjectDisposedException>(() => guild.SetRolePermissions(guild.Id, Permissions.ViewChannel));
    }
}
