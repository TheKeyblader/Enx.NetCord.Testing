using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03B: <c>GUILD_ROLE_CREATE</c>, <c>_UPDATE</c> and <c>_DELETE</c> translated from the role facts of the state, received by the real
/// NetCord <see cref="GatewayClient"/> under <c>GUILDS</c>.
/// </summary>
public sealed class RoleDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_ROLE_CREATE"), Parity("GUILD_ROLE_UPDATE"), Parity("GUILD_ROLE_DELETE")]
    public async Task RoleRoutes_CreateModifyDelete_RoleEventsAreReceivedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<string>();
        client.RoleCreate += role =>
        {
            events.Enqueue($"create {role.GuildId} {role.Name}");
            return default;
        };
        client.RoleUpdate += role =>
        {
            events.Enqueue($"update {role.GuildId} {role.Name}");
            return default;
        };
        client.RoleDelete += args =>
        {
            events.Enqueue($"delete {args.GuildId} {args.RoleId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var role = await client.Rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Name = "Fresh" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Fresh", client.Cache.Guilds[guild.Id].Roles[role.Id].Name);

        await client.Rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Name = "Renamed", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal("Renamed", client.Cache.Guilds[guild.Id].Roles[role.Id].Name);

        await client.Rest.DeleteGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"create {guild.Id} Fresh", $"update {guild.Id} Renamed", $"delete {guild.Id} {role.Id}"], events);
        Assert.False(client.Cache.Guilds[guild.Id].Roles.ContainsKey(role.Id));
    }

    [Fact, Parity("GUILD_ROLE_CREATE"), Parity("GUILD_ROLE_DELETE")]
    public async Task RoleRoutes_RawShapes_GuildIdWithTheRoleObjectOrTheRoleId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.Guilds);

        var role = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Name = "Fresh" }, cancellationToken: Ct);
        var created = await ReceiveDispatchAsync(connection, "GUILD_ROLE_CREATE");
        var restRole = discord.Recorded.Requests[^1].ResponseBody!.Value;
        await rest.DeleteGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct);
        var deleted = await ReceiveDispatchAsync(connection, "GUILD_ROLE_DELETE");

        // The role object is the one of POST /guilds/{guild_id}/roles.
        Assert.Equal(["guild_id", "role"], Names(created));
        Assert.Equal(restRole.GetRawText(), created.GetProperty("role").GetRawText());
        Assert.Equal(["guild_id", "role_id"], Names(deleted));
        Assert.Equal(
            (Id(guild.Id), Id(role.Id)),
            (deleted.GetProperty("guild_id").GetString(), deleted.GetProperty("role_id").GetString())
        );
    }

    [Fact, Parity("GUILD_ROLE_UPDATE")]
    public async Task ModifyGuildRolePositions_TwoRolesMoved_OneRoleUpdateEach()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var second = guild.Role("Second");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updated = new ConcurrentQueue<ulong>();
        client.RoleUpdate += role =>
        {
            updated.Enqueue(role.Id);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.True(client.Cache.Guilds[guild.Id].Roles[second].Position > client.Cache.Guilds[guild.Id].Roles[first].Position);

        await client.Rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(first) { Position = 2 }, new RolePositionProperties(second) { Position = 1 }],
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([first, second], updated.Order());
        Assert.True(client.Cache.Guilds[guild.Id].Roles[first].Position > client.Cache.Guilds[guild.Id].Roles[second].Position);
    }

    [Fact, Parity("GUILD_ROLE_DELETE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task DeleteGuildRole_HeldByAMember_NoGuildMemberUpdate()
    {
        // Discord sends GUILD_ROLE_DELETE alone, without GUILD_MEMBER_UPDATE for the members that had the role: hypothesis, to be confirmed (UR-024).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.AddGuildUserRoleAsync(guild.Id, alice, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"member {user.Id}");
            return default;
        };
        client.RoleDelete += args =>
        {
            events.Enqueue($"role {args.RoleId}");
            return default;
        };

        await client.Rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"role {moderators}"], events);
        Assert.Empty((await client.Rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).RoleIds);
    }

    [Fact, Parity("GUILD_ROLE_CREATE"), Parity("intents-filter")]
    public async Task SeedRole_WithoutGuildsIntent_IsNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        guild.Role("Moderators");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
    }
}
