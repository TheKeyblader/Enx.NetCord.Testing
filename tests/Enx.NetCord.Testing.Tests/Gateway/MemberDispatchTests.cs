using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03B: <c>GUILD_MEMBER_ADD</c>, <c>_UPDATE</c> and <c>_REMOVE</c> translated from the member facts of the state, received by the real
/// NetCord <see cref="GatewayClient"/> under the privileged <c>GUILD_MEMBERS</c> intent (NetCord's <see cref="GatewayIntents.GuildUsers"/>), the
/// bot's own <c>GUILD_MEMBER_UPDATE</c> excepted (<c>gateway.mdx</c>, « Caveats »).
/// </summary>
public sealed class MemberDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GUILD_MEMBER_ADD")]
    public async Task SeedMember_ThirdParty_GuildMemberAddIsReceivedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var added = new ConcurrentQueue<GuildUser>();
        client.GuildUserAdd += user =>
        {
            added.Enqueue(user);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var alice = guild.Member("alice");
        await discord.Gateway.FlushAsync(Ct);

        var user = Assert.Single(added);
        Assert.Equal((alice, guild.Id, "alice"), (user.Id, user.GuildId, user.Username));
        Assert.Equal("alice", client.Cache.Guilds[guild.Id].Users[alice].Username);
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("GUILD_CREATE")]
    public async Task SeedMember_TheBotJoins_GuildCreateWithoutGuildMemberAdd()
    {
        // The bot's arrival is a GUILD_CREATE alone: hypothesis, to be confirmed (UR-002).
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var events = new ConcurrentQueue<string>();
        client.GuildCreate += args =>
        {
            events.Enqueue($"create {args.GuildId}");
            return default;
        };
        client.GuildUserAdd += user =>
        {
            events.Enqueue($"add {user.Id}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        elsewhere.Member(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"create {elsewhere.Id}"], events);
    }

    [Fact, Parity("GUILD_MEMBER_UPDATE")]
    public async Task ModifyGuildUser_Nickname_GuildMemberUpdateIsReceivedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var moderators = guild.Role("Moderators");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        var updated = new ConcurrentQueue<GuildUser>();
        client.GuildUserUpdate += user =>
        {
            updated.Enqueue(user);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Nickname = "Ally", cancellationToken: Ct);
        await client.Rest.AddGuildUserRoleAsync(guild.Id, alice, moderators, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [("Ally", Array.Empty<ulong>()), ("Ally", [moderators])],
            updated.Select(u => (u.Nickname, u.RoleIds.ToArray())));
        Assert.All(updated, u => Assert.Equal((alice, guild.Id, "alice"), (u.Id, u.GuildId, u.Username)));
        var cached = client.Cache.Guilds[guild.Id].Users[alice];
        Assert.Equal(("Ally", moderators), (cached.Nickname, Assert.Single(cached.RoleIds)));
    }

    [Fact, Parity("GUILD_MEMBER_UPDATE")]
    public async Task ModifyGuildUser_RawShape_GuildIdThenTheMemberObjectWithItsUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildUsers);

        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Nickname = "Ally", cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "GUILD_MEMBER_UPDATE");
        await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        // guild_id, then the member object of GET /guilds/{guild_id}/members/{user_id}, user included (« Guild Member Update Event Fields »).
        var member = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.Equal(["guild_id", .. Names(member)], Names(d));
        Assert.Equal(Id(guild.Id), d.GetProperty("guild_id").GetString());
        Assert.Equal(Id(alice), d.GetProperty("user").GetProperty("id").GetString());
        Assert.Equal("Ally", d.GetProperty("nick").GetString());
    }

    [Fact, Parity("GUILD_MEMBER_REMOVE")]
    public async Task KickGuildUser_Member_GuildMemberRemoveIsReceivedAndUncached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildPresences });
        var removed = new ConcurrentQueue<GuildUserRemoveEventArgs>();
        client.GuildUserRemove += args =>
        {
            removed.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.True(client.Cache.Guilds[guild.Id].Users.ContainsKey(alice)); // GUILD_PRESENCES: every member in GUILD_CREATE

        await client.Rest.KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(removed);
        Assert.Equal((guild.Id, alice, "alice"), (args.GuildId, args.User.Id, args.User.Username));
        Assert.False(client.Cache.Guilds[guild.Id].Users.ContainsKey(alice));
    }

    [Fact, Parity("GUILD_MEMBER_REMOVE")]
    public async Task KickGuildUser_RawShape_GuildIdAndUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildUsers);

        await discord.CreateRestClient().KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        var d = await ReceiveDispatchAsync(connection, "GUILD_MEMBER_REMOVE");

        Assert.Equal(["guild_id", "user"], Names(d));
        Assert.Equal(Id(alice), d.GetProperty("user").GetProperty("id").GetString());
        Assert.Equal("alice", d.GetProperty("user").GetProperty("username").GetString());
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("GUILD_MEMBER_UPDATE"), Parity("GUILD_MEMBER_REMOVE"), Parity("intents-filter")]
    public async Task MemberEvents_WithoutGuildMembersIntent_OnlyTheBotsOwnUpdateIsReceived()
    {
        // GUILD_MEMBERS is privileged and disabled here: a session cannot ask for it (4014). It still receives the bot's own GUILD_MEMBER_UPDATE
        // (« Guild Member Update is sent for current-user updates regardless of whether the GUILD_MEMBERS intent is set »).
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var events = new ConcurrentQueue<string>();
        client.GuildUserAdd += user =>
        {
            events.Enqueue($"add {user.Id}");
            return default;
        };
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"update {user.Id} {user.Nickname}");
            return default;
        };
        client.GuildUserRemove += args =>
        {
            events.Enqueue($"remove {args.User.Id}");
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var alice = guild.Member("alice");
        await client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Nickname = "Ally", cancellationToken: Ct);
        await client.Rest.ModifyCurrentGuildUserAsync(guild.Id, o => o.Nickname = "Botty", cancellationToken: Ct);
        await client.Rest.KickGuildUserAsync(guild.Id, bob, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"update {discord.ApplicationId} Botty"], events);
        Assert.Equal("Botty", client.Cache.Guilds[guild.Id].Users[discord.ApplicationId].Nickname);
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("membership-filter")]
    public async Task SeedMember_GuildWithoutTheBot_IsNotDispatched()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        elsewhere.Member("alice");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, client.SequenceNumber);
    }
}
