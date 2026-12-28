using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives for a role seeded with settings or changed by the seed (M1-06H, amendment 04P of ADR 0004).</summary>
public sealed class SeedRoleGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(GatewayClient Client, ConcurrentQueue<string> Events)> ConnectAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<string>();
        client.RoleCreate += role =>
        {
            events.Enqueue($"create {Describe(role)}");
            return default;
        };
        client.RoleUpdate += role =>
        {
            events.Enqueue($"update {Describe(role)}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return (client, events);
    }

    private static string Describe(Role role) =>
        $"{role.Id} {(ulong)role.Permissions} {role.Colors.PrimaryColor.RawValue} {role.Hoist} {role.Mentionable}";

    [Fact, Parity("GUILD_ROLE_CREATE")]
    public async Task SeedRole_WithSettings_IsOneRoleCreateThatCarriesThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;

        var role = guild.Role(
            "mods",
            options: new()
            {
                Permissions = Permissions.KickUsers,
                Color = new Color(0x12, 0x34, 0x56),
                Hoist = true,
                Mentionable = true,
            }
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"create {role} {(ulong)Permissions.KickUsers} {0x123456} True True"], events);
        Assert.Equal(Permissions.KickUsers, client.Cache.Guilds[guild.Id].Roles[role].Permissions);
    }

    [Fact, Parity("GUILD_ROLE_UPDATE")]
    public async Task SetRolePermissions_ARoleAndEveryone_IsOneRoleUpdateEachAndTheCacheFollows()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("mods");
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;

        guild.SetRolePermissions(role, Permissions.BanUsers);
        guild.SetRolePermissions(role, Permissions.BanUsers);
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [
                $"update {role} {(ulong)Permissions.BanUsers} 0 False False",
                $"update {guild.Id} {(ulong)Permissions.ViewChannel} 0 False False",
            ],
            events
        );
        var roles = client.Cache.Guilds[guild.Id].Roles;
        Assert.Equal((Permissions.BanUsers, Permissions.ViewChannel), (roles[role].Permissions, roles[guild.Id].Permissions));
    }

    [Fact, Parity("GUILD_ROLE_CREATE"), Parity("GUILD_ROLE_UPDATE"), Parity("membership-filter")]
    public async Task SeedRole_GuildWithoutTheBot_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;
        var before = client.SequenceNumber;

        var role = guild.Role("mods", options: new() { Permissions = Permissions.KickUsers });
        guild.SetRolePermissions(role, Permissions.BanUsers);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task SeedRole_BeforeTheConnection_ArrivesInGuildCreateWithItsPermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("mods", options: new() { Permissions = Permissions.KickUsers });
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel);

        var (client, events) = await ConnectAsync(discord);
        using var disposable = client;
        await discord.Gateway.FlushAsync(Ct);

        var roles = client.Cache.Guilds[guild.Id].Roles;
        Assert.Equal((Permissions.KickUsers, Permissions.ViewChannel), (roles[role].Permissions, roles[guild.Id].Permissions));
        Assert.Empty(events);
    }
}
