using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>What the Gateway sends for a seeded invite, its revocation and the members who join through it (amendment 04H of ADR 0004).</summary>
public sealed class SeedInviteGatewayTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildInvites;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        return client;
    }

    /// <summary>Records the invite and member arrival events of a client, in order.</summary>
    private static ConcurrentQueue<string> Observe(GatewayClient client)
    {
        var events = new ConcurrentQueue<string>();
        client.InviteCreate += invite =>
        {
            events.Enqueue($"create {invite.Code}");
            return default;
        };
        client.InviteDelete += args =>
        {
            events.Enqueue($"delete {args.InviteCode}");
            return default;
        };
        client.GuildUserAdd += user =>
        {
            events.Enqueue($"join {user.Id}");
            return default;
        };
        return events;
    }

    [Fact, Parity("INVITE_CREATE")]
    public async Task Invite_Seeded_IsAnnouncedWithItsSettings()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var created = new ConcurrentQueue<Invite>();
        client.InviteCreate += invite =>
        {
            created.Enqueue(invite);
            return default;
        };

        var code = general.Invite(
            alice,
            new()
            {
                MaxAge = TimeSpan.FromHours(1),
                MaxUses = 5,
                Temporary = true,
            }
        );
        await discord.Gateway.FlushAsync(Ct);

        var invite = Assert.Single(created);
        Assert.Equal((code, (ulong?)guild.Id, general.Id), (invite.Code, invite.GuildId, invite.ChannelId));
        Assert.Equal((alice, 3600, 5, true, 0), (invite.Inviter!.Id, invite.MaxAge, invite.MaxUses, invite.Temporary, invite.Uses));
    }

    [Fact, Parity("INVITE_CREATE")]
    public async Task Invite_SeededAlreadyUsed_IsAnnouncedWithZeroUses()
    {
        // gateway-events.mdx, « Invite Create Event Fields »: uses « always will be 0 ». Only the REST list gives the real count.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord);
        var created = new ConcurrentQueue<Invite>();
        client.InviteCreate += invite =>
        {
            created.Enqueue(invite);
            return default;
        };

        var code = general.Invite(guild.OwnerId, new() { MaxUses = 50, Uses = 41 });
        await discord.Gateway.FlushAsync(Ct);

        var invite = Assert.Single(created);
        Assert.Equal((code, 50, 0), (invite.Code, invite.MaxUses, invite.Uses));
        var listed = Assert.Single(await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        Assert.Equal((code, 41), (listed.Code, listed.Uses!.Value));
    }

    [Fact, Parity("INVITE_DELETE"), Parity("GUILD_MEMBER_ADD")]
    // The event of an exhausted invite and its place are hypotheses (UR-230).
    public async Task Member_LastUseOfAnInvite_InviteDeleteThenGuildMemberAdd()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId, new() { MaxUses = 2 });
        var bob = discord.Seed.User("bob");
        using var client = await StartAsync(discord);
        var events = Observe(client);

        var carol = guild.Member("carol", options: new() { InviteCode = code });
        guild.Member(bob, new() { InviteCode = code });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"join {carol}", $"delete {code}", $"join {bob}"], events);
    }

    [Fact, Parity("GUILD_MEMBER_ADD"), Parity("POST /channels/{channel_id}/invites")]
    public async Task Member_ThroughAnInviteWithRoles_GuildMemberAddAlreadyCarriesThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var player = guild.Role("player");
        using var rest = discord.CreateRestClient();
        var invite = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [player] },
            cancellationToken: Ct
        );
        using var client = await StartAsync(discord);
        var arrivals = new ConcurrentQueue<GuildUser>();
        var updates = new ConcurrentQueue<GuildUser>();
        client.GuildUserAdd += user =>
        {
            arrivals.Enqueue(user);
            return default;
        };
        client.GuildUserUpdate += user =>
        {
            updates.Enqueue(user);
            return default;
        };

        guild.Member("bob", options: new() { InviteCode = invite.Code });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([player], Assert.Single(arrivals).RoleIds);
        Assert.Empty(updates);
    }

    [Fact, Parity("INVITE_DELETE"), Parity("GUILD_MEMBER_ADD")]
    public async Task Member_ThroughAnUnlimitedInvite_OnlyGuildMemberAdd()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId, new() { Uses = 41 });
        using var client = await StartAsync(discord);
        var events = Observe(client);

        var bob = guild.Member("bob", options: new() { InviteCode = code });
        var carol = guild.Member("carol", options: new() { InviteCode = code });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"join {bob}", $"join {carol}"], events);
        Assert.Equal(43, Assert.Single(await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Uses);
    }

    [Theory, Parity("INVITE_DELETE"), Parity("GUILD_MEMBER_ADD"), Parity("intents-filter")]
    [InlineData(GatewayIntents.GuildInvites, "INVITE_DELETE")]
    [InlineData(GatewayIntents.GuildUsers, "GUILD_MEMBER_ADD")]
    public async Task Member_LastUseOfAnInvite_EachEventNeedsItsOwnIntent(GatewayIntents intent, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId, new() { MaxUses = 1 });
        using var client = await StartAsync(discord, GatewayIntents.Guilds | intent);
        var before = discord.Recorded.GatewayFrames.Count;

        guild.Member("bob", options: new() { InviteCode = code });
        await discord.Gateway.FlushAsync(Ct);

        var dispatched = discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null);
        Assert.Equal([expected], dispatched.Select(frame => frame.EventName));
    }

    [Fact, Parity("INVITE_DELETE")]
    public async Task DeleteInvite_Seeded_IsAnnounced()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var code = guild.TextChannel("general").Invite(discord.ApplicationId);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        guild.DeleteInvite(code);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"delete {code}"], events);
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE"), Parity("GUILD_MEMBER_ADD")]
    public async Task Invites_BotWithoutManageChannels_OnlyTheArrivalIsReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.ViewChannel);
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord);
        var events = Observe(client);

        var revoked = general.Invite(guild.OwnerId);
        guild.DeleteInvite(revoked);
        var code = general.Invite(guild.OwnerId, new() { MaxUses = 1 });
        var bob = guild.Member("bob", options: new() { InviteCode = code });
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"join {bob}"], events);
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task Invites_GuildWithoutTheBot_AreNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var general = elsewhere.TextChannel("general");
        using var client = await StartAsync(discord);
        var events = Observe(client);

        var code = general.Invite(elsewhere.OwnerId, new() { MaxUses = 1 });
        elsewhere.Member("bob", options: new() { InviteCode = code });
        elsewhere.DeleteInvite(general.Invite(elsewhere.OwnerId));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
    }
}
