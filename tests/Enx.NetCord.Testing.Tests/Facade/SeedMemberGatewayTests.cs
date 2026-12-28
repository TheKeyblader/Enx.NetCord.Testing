using System.Collections.Concurrent;
using NetCord.Gateway;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What a connected bot receives for a member born with settings or moderated by the seed (M1-06D, amendment 04K of ADR 0004).</summary>
public sealed class SeedMemberGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(GatewayClient Client, ConcurrentQueue<string> Events)> ConnectAsync(
        FakeDiscord discord,
        GatewayIntents intents
    )
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var events = new ConcurrentQueue<string>();
        client.GuildUserAdd += user =>
        {
            events.Enqueue($"add {user.Id} [{string.Join(',', user.RoleIds)}] {user.Nickname} {user.TimeOutUntil:O}");
            return default;
        };
        client.GuildUserUpdate += user =>
        {
            events.Enqueue($"update {user.Id} [{string.Join(',', user.RoleIds)}] {user.Nickname} {user.TimeOutUntil:O}");
            return default;
        };
        return (client, events);
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task SeedMember_BornThenModerated_IsOneAddThenOneUpdatePerEffectiveGesture()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        var (client, events) = await ConnectAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        using var disposable = client;
        var until = $"{Enx.NetCord.Testing.State.VirtualTimeProvider.DefaultNow.AddHours(1):O}";

        var alice = guild.Member(
            "alice",
            options: new()
            {
                RoleIds = [mods],
                Nickname = "Al",
                TimedOutFor = TimeSpan.FromHours(1),
            }
        );
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([$"add {alice} [{mods}] Al {until}"], events);
        events.Clear();

        guild.SetMemberRoles(alice, []);
        guild.SetMemberRoles(alice, []);
        guild.SetMemberNickname(alice, "Ally");
        guild.SetMemberNickname(alice, "Ally");
        guild.SetMemberTimeout(alice, null);
        guild.SetMemberTimeout(alice, null);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"update {alice} [] Al {until}", $"update {alice} [] Ally {until}", $"update {alice} [] Ally "], events);
        Assert.Equal("Ally", client.Cache.Guilds[guild.Id].Users[alice].Nickname);
    }

    [Fact, Parity("GUILD_MEMBER_UPDATE"), Parity("intents-filter")]
    public async Task SeedGestures_WithoutTheGuildUsersIntent_OnlyTheBotsUpdateArrives()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var mods = guild.Role("mods");
        var (client, events) = await ConnectAsync(discord, GatewayIntents.Guilds);
        using var disposable = client;

        var alice = guild.Member("alice", options: new() { RoleIds = [mods] });
        guild.SetMemberNickname(alice, "Ally");
        guild.SetMemberRoles(discord.ApplicationId, [mods]);
        // A moderator times the bot out: hypothesis, the docs exclude only the owner and administrators (UR-123).
        guild.SetMemberTimeout(discord.ApplicationId, TimeSpan.FromHours(1));
        await discord.Gateway.FlushAsync(Ct);

        var until = $"{Enx.NetCord.Testing.State.VirtualTimeProvider.DefaultNow.AddHours(1):O}";
        Assert.Equal([$"update {discord.ApplicationId} [{mods}]  ", $"update {discord.ApplicationId} [{mods}]  {until}"], events);
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("GUILD_MEMBER_UPDATE"), Parity("membership-filter")]
    public async Task SeedMemberAndGestures_GuildWithoutTheBot_DispatchNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var mods = guild.Role("mods");
        var (client, events) = await ConnectAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        using var disposable = client;
        var before = client.SequenceNumber;

        var carol = guild.Member("carol", options: new() { RoleIds = [mods] });
        guild.SetMemberNickname(carol, "C");
        guild.SetMemberTimeout(carol, TimeSpan.FromHours(1));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("GUILD_MEMBER_ADD")]
    public async Task SeedMember_JoinedAtWithAnOffset_IsWrittenInUtcInGuildMemberAdd()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildUsers);

        guild.Member("alice", options: new() { JoinedAt = new DateTimeOffset(2019, 6, 1, 12, 0, 0, TimeSpan.FromHours(2)) });
        var d = await ReceiveDispatchAsync(connection, "GUILD_MEMBER_ADD");

        Assert.Equal("2019-06-01T10:00:00.0000000+00:00", d.GetProperty("joined_at").GetString());
    }
}
