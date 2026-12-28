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
    public async Task DeleteGuildRole_HeldByAMember_GuildMemberUpdateThenRoleDelete()
    {
        // Observed on Discord (UR-024, 5): the member that had the role gets a GUILD_MEMBER_UPDATE, before GUILD_ROLE_DELETE.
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

        Assert.Equal([$"member {alice}", $"role {moderators}"], events);
        Assert.Empty((await client.Rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).RoleIds);
    }

    [Fact, Parity("GUILD_ROLE_DELETE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task DeleteGuildRole_HeldBySeveralMembers_OneGuildMemberUpdateEachWithoutTheRoleThenRoleDelete()
    {
        // The updates come first (observed for one member, UR-024, 5); their order between members was not observed, so it is not asserted.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        var moderators = guild.Role("Moderators");
        var helpers = guild.Role("Helpers");
        guild.SetMemberRoles(alice, [moderators, helpers]);
        guild.SetMemberRoles(bob, [moderators]);
        guild.SetMemberRoles(carol, [helpers]);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var events = new ConcurrentQueue<string>();
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"member {user.Id} [{string.Join(' ', user.RoleIds)}]");
            return default;
        };
        client.RoleDelete += args =>
        {
            events.Enqueue($"role {args.RoleId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"member {alice} [{helpers}]", $"member {bob} []"], events.SkipLast(1).Order(StringComparer.Ordinal));
        Assert.Equal($"role {moderators}", events.Last());
    }

    [Theory, Parity("GUILD_ROLE_DELETE"), Parity("GUILD_MEMBER_UPDATE"), Parity("intents-filter")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteGuildRole_WithoutGuildMembersIntent_OnlyTheBotsOwnUpdatePrecedesTheRoleDelete(bool heldByTheBot)
    {
        // The bot's own GUILD_MEMBER_UPDATE needs no GUILD_MEMBERS (gateway.mdx, « Caveats »); alice's does.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        guild.SetMemberRoles(alice, [moderators]);
        if (heldByTheBot)
        {
            guild.SetMemberRoles(discord.ApplicationId, [moderators]);
        }

        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<string>();
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"member {user.Id} [{string.Join(' ', user.RoleIds)}]");
            return default;
        };
        client.RoleDelete += args =>
        {
            events.Enqueue($"role {args.RoleId}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        // The bot keeps its managed role (ADR 0019, § 4).
        string[] expected = heldByTheBot
            ? [$"member {discord.ApplicationId} [{guild.BotRoleId}]", $"role {moderators}"]
            : [$"role {moderators}"];
        Assert.Equal(expected, events);
    }

    [Fact, Parity("GUILD_ROLE_CREATE"), Parity("GUILD_ROLE_UPDATE")]
    public async Task CreateGuildRole_OtherRolesExist_PositionOneWithoutRoleUpdate()
    {
        // Observed on Discord (UR-024, 2): the new role takes position 1, the others are not renumbered and send no GUILD_ROLE_UPDATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var second = guild.Role("Second");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<string>();
        client.RoleCreate += role =>
        {
            events.Enqueue($"create {role.Name} {role.RawPosition}");
            return default;
        };
        client.RoleUpdate += role =>
        {
            events.Enqueue($"update {role.Name} {role.RawPosition}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Name = "Fresh" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["create Fresh 1"], events);
        var roles = client.Cache.Guilds[guild.Id].Roles;
        Assert.Equal((1, 2), (roles[first].RawPosition, roles[second].RawPosition));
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
