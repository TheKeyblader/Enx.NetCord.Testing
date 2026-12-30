using System.Collections.Concurrent;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Invites.InvitesTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-03F: <c>INVITE_CREATE</c> and <c>INVITE_DELETE</c> translated from the invite facts of the state, received by the real NetCord
/// <see cref="GatewayClient"/> under <c>GUILD_INVITES</c>. What happens to the invites of a deleted channel and to an expired invite is a
/// hypothesis (UR-088).
/// </summary>
public sealed class InviteDispatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records the invite and channel deletion events of a client, in order.</summary>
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
        client.GuildChannelDelete += channel =>
        {
            events.Enqueue($"channel-delete {channel.Id}");
            return default;
        };
        return events;
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task CreateThenDeleteInvite_AreReceivedByGatewayClient()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildInvites });
        var created = new ConcurrentQueue<Invite>();
        var deleted = new ConcurrentQueue<InviteDeleteEventArgs>();
        client.InviteCreate += invite =>
        {
            created.Enqueue(invite);
            return default;
        };
        client.InviteDelete += args =>
        {
            deleted.Enqueue(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var rest = await client.Rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties
            {
                MaxAge = 3600,
                MaxUses = 5,
                Temporary = true,
            },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var invite = Assert.Single(created);
        Assert.Empty(deleted);
        Assert.Equal((rest.Code, (ulong?)guild.Id, general.Id), (invite.Code, invite.GuildId, invite.ChannelId));
        Assert.Equal(discord.ApplicationId, invite.Inviter!.Id);
        Assert.Equal((3600, 5, true, 0), (invite.MaxAge, invite.MaxUses, invite.Temporary, invite.Uses));
        Assert.Equal(VirtualTimeProvider.DefaultNow, invite.CreatedAt);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), invite.ExpiresAt);
        Assert.Null(invite.TargetType);
        Assert.Null(invite.TargetUser);

        await client.Rest.DeleteInviteAsync(rest.Code, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var args = Assert.Single(deleted);
        Assert.Equal((rest.Code, (ulong?)guild.Id, general.Id), (args.InviteCode, args.GuildId, args.InviteChannelId));
        Assert.Single(created);
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task Invite_RawShape_IsTheOneOfTheDocs()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildInvites);

        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { MaxAge = 0 }, cancellationToken: Ct);
        await rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct);
        var create = await ReceiveDispatchAsync(connection, "INVITE_CREATE");
        var delete = await ReceiveDispatchAsync(connection, "INVITE_DELETE");

        // No optional target; expires_at is nullable, not optional: null for an invite that never expires.
        Assert.Equal(
            ["channel_id", "code", "created_at", "guild_id", "inviter", "max_age", "max_uses", "temporary", "uses", "expires_at"],
            Names(create)
        );
        Assert.Equal(Id(general.Id), create.GetProperty("channel_id").GetString());
        Assert.Equal(Id(guild.Id), create.GetProperty("guild_id").GetString());
        Assert.Equal(Id(discord.ApplicationId), create.GetProperty("inviter").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, create.GetProperty("expires_at").ValueKind);
        Assert.Equal(["channel_id", "guild_id", "code"], Names(delete));
        Assert.Equal(
            (Id(general.Id), Id(guild.Id), invite.Code),
            (
                delete.GetProperty("channel_id").GetString(),
                delete.GetProperty("guild_id").GetString(),
                delete.GetProperty("code").GetString()
            )
        );
    }

    [Fact, Parity("INVITE_CREATE")]
    public async Task CreateInvite_WithAndWithoutRoles_RoleIdsAreOnlyWrittenForTheFirst()
    {
        // role_ids is optional in the docs, which do not say when it is absent: omitted without a role is a hypothesis (UR-230).
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var player = guild.Role("Player");
        var helper = guild.Role("Helper");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildInvites);

        var withRoles = await rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { RoleIds = [helper, player] },
            cancellationToken: Ct
        );
        var withoutRoles = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        var first = await ReceiveDispatchAsync(connection, "INVITE_CREATE");
        var second = await ReceiveDispatchAsync(connection, "INVITE_CREATE");

        Assert.Equal(withRoles.Code, first.GetProperty("code").GetString());
        Assert.Equal([Id(helper), Id(player)], first.GetProperty("role_ids").EnumerateArray().Select(id => id.GetString()));
        Assert.Equal(withoutRoles.Code, second.GetProperty("code").GetString());
        Assert.False(second.TryGetProperty("role_ids", out _));
    }

    [Fact, Parity("INVITE_CREATE")]
    public async Task CreateInvite_StreamTarget_CarriesTheTargetUser()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("Lounge");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildInvites });
        var created = new ConcurrentQueue<Invite>();
        client.InviteCreate += invite =>
        {
            created.Enqueue(invite);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.CreateGuildChannelInviteAsync(
            voice.Id,
            new InviteProperties { TargetType = InviteTargetType.Stream, TargetUserId = alice },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var invite = Assert.Single(created);
        Assert.Equal((InviteTargetType.Stream, alice, "alice"), (invite.TargetType, invite.TargetUser!.Id, invite.TargetUser.Username));
    }

    [Fact, Parity("INVITE_CREATE")]
    public async Task CreateInvite_SimilarInviteReused_DispatchesNothingMore()
    {
        // The criteria of a "similar" invite are a hypothesis (UR-088).
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildInvites });
        var events = Observe(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var first = await client.Rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        var reused = await client.Rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        var unique = await client.Rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { Unique = true },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(first.Code, reused.Code);
        Assert.Equal([$"create {first.Code}", $"create {unique.Code}"], events);
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE"), Parity("intents-filter")]
    public async Task Invites_WithoutGuildInvitesIntent_AreNotReceived()
    {
        await using var discord = CreateWithClock(out _);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var events = Observe(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var before = client.SequenceNumber;

        var invite = await client.Rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        await client.Rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("INVITE_DELETE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_WithInvites_InviteDeletesInCreationOrderThenChannelDelete()
    {
        // Hypothesis, UR-088: the docs only say that INVITE_DELETE is « sent when an invite is deleted ». An invite already expired is not announced.
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var doomed = guild.TextChannel("doomed");
        var kept = guild.TextChannel("kept");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildInvites });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.CreateGuildChannelInviteAsync(doomed.Id, new InviteProperties { MaxAge = 60 }, cancellationToken: Ct);
        var first = await client.Rest.CreateGuildChannelInviteAsync(doomed.Id, new InviteProperties { MaxUses = 1 }, cancellationToken: Ct);
        var elsewhere = await client.Rest.CreateGuildChannelInviteAsync(kept.Id, cancellationToken: Ct);
        var second = await client.Rest.CreateGuildChannelInviteAsync(
            doomed.Id,
            new InviteProperties { MaxUses = 2 },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);
        clock.Advance(TimeSpan.FromSeconds(60));

        await client.Rest.DeleteChannelAsync(doomed.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"delete {first.Code}", $"delete {second.Code}", $"channel-delete {doomed.Id}"], events);
        Assert.Equal(
            [elsewhere.Code],
            (await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct)).Select(invite => invite.Code)
        );
    }

    [Fact, Parity("INVITE_DELETE")]
    public async Task DeleteChannel_CategoryWithInvitedChild_KeepsTheInviteOfTheChild()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("Lobby");
        var child = category.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildInvites });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var invite = await client.Rest.CreateGuildChannelInviteAsync(child.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);

        await client.Rest.DeleteChannelAsync(category.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"channel-delete {category.Id}"], events);
        Assert.Equal(invite.Code, (await client.Rest.GetInviteAsync(invite.Code, cancellationToken: Ct)).Code);
    }

    [Fact, Parity("INVITE_DELETE")]
    public async Task ExpiredInvite_IsNeverAnnounced_AndASimilarOneIsCreatedAnew()
    {
        // Hypothesis, UR-088: neither the expiry nor the operation that forgets the invite sends an INVITE_DELETE.
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildInvites });
        var events = Observe(client);
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var expired = await client.Rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { MaxAge = 60 },
            cancellationToken: Ct
        );

        clock.Advance(TimeSpan.FromSeconds(60));
        await Assert.ThrowsAsync<RestException>(() => client.Rest.DeleteInviteAsync(expired.Code, cancellationToken: Ct));
        Assert.Empty(await client.Rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        var renewed = await client.Rest.CreateGuildChannelInviteAsync(
            general.Id,
            new InviteProperties { MaxAge = 60 },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotEqual(expired.Code, renewed.Code);
        Assert.Equal([$"create {expired.Code}", $"create {renewed.Code}"], events);
    }

    [Fact, Parity("INVITE_CREATE"), Parity("INVITE_DELETE")]
    public async Task Invites_OfAGuildTheBotLeft_AreNotReceived()
    {
        // No public gesture touches an invite of a guild without the bot: the state operations stand for a third party.
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildInvites });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        guild.RemoveMember(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);
        var events = Observe(client);
        var before = client.SequenceNumber;

        Assert.True(discord.State.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(general.Id, alice)).IsSuccess);
        Assert.True(discord.State.DeleteChannel(StateCaller.Fixture, general.Id).IsSuccess);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }
}
