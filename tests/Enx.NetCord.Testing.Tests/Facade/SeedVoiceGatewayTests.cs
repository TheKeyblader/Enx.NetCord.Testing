using System.Collections.Concurrent;
using System.Net.WebSockets;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// What a connected bot receives when the seed puts a member in voice, moves, mutes and disconnects it (M3-07B, amendment 04N of ADR 0004). The
/// gestures themselves and their refusals are in <c>SeedVoiceTests</c>.
/// </summary>
public sealed class SeedVoiceGatewayTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates | GatewayIntents.GuildUsers;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_MEMBER_UPDATE")]
    public async Task SeedVoice_JoinMoveSettingsAndLeave_ArriveInTheOrderOfTheGestures()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var events = Observe(client);

        lounge.Join(alice, new() { SelfMute = true });
        lounge.Join(alice, new() { SelfMute = true }); // nothing changes
        afk.Join(alice, new() { SelfDeaf = true });
        guild.SetMemberMute(alice, true);
        guild.SetMemberDeaf(alice, true);
        guild.SetMemberMute(alice, false);
        afk.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);

        // The member's own update comes before the voice state (hypothesis, UR-145).
        Assert.Equal(
            [
                $"voice {alice} {lounge.Id} self-mute",
                $"voice {alice} {afk.Id} self-deaf",
                $"member {alice} mute",
                $"voice {alice} {afk.Id} self-deaf mute",
                $"member {alice} mute deaf",
                $"voice {alice} {afk.Id} self-deaf mute deaf",
                $"member {alice} deaf",
                $"voice {alice} {afk.Id} self-deaf deaf",
                $"voice {alice} - self-deaf deaf",
            ],
            events
        );
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task SeedVoice_JoinMoveAndLeave_KeepTheVoiceStatesOfTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var client = await StartAsync(discord);

        lounge.Join(alice);
        lounge.Join(bob);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([(alice, (ulong?)lounge.Id), (bob, lounge.Id)], Cached());

        afk.Join(alice);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([(alice, (ulong?)afk.Id), (bob, lounge.Id)], Cached());

        afk.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([(bob, (ulong?)lounge.Id)], Cached());

        IEnumerable<(ulong, ulong?)> Cached() =>
            client.Cache.Guilds[guild.Id].VoiceStates.Values.Select(state => (state.UserId, state.ChannelId)).Order();
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    public async Task ModifyGuildUserAsync_MemberPutInVoiceByTheSeed_IsMovedAndMutedInOneVoiceState()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var events = Observe(client);

        await Assert.ThrowsAsync<RestException>(() =>
            client.Rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Muted = true, cancellationToken: Ct)
        );
        lounge.Join(alice);
        await client.Rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = true;
                o.ChannelId = afk.Id;
            },
            cancellationToken: Ct
        );
        afk.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(
            [$"voice {alice} {lounge.Id}", $"member {alice} mute", $"voice {alice} {afk.Id} mute", $"voice {alice} - mute"],
            events
        );
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task GuildCreate_MemberPutInVoiceBeforeTheConnection_IsInTheVoiceStatesAndTheMembers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        lounge.Join(alice, new() { SelfDeaf = true });
        guild.SetMemberMute(alice, true);
        lounge.Join(bob);
        lounge.Leave(bob);

        using var client = await StartAsync(discord);

        var cached = client.Cache.Guilds[guild.Id];
        var state = Assert.Single(cached.VoiceStates).Value;
        Assert.Equal((guild.Id, (ulong?)lounge.Id, alice), (state.GuildId, state.ChannelId, state.UserId));
        Assert.Equal((true, false, false, true), (state.IsMuted, state.IsDeafened, state.IsSelfMuted, state.IsSelfDeafened));

        // « your bot and users in voice channels », without GUILD_PRESENCES.
        Assert.Equal(new[] { discord.ApplicationId, alice }.Order(), cached.Users.Keys.Order());
        Assert.True(cached.Users[alice].Muted);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("intents-filter")]
    public async Task SeedVoice_WithoutTheVoiceStatesIntent_OnlyTheMemberUpdateArrives()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        var events = Observe(client);
        var before = client.SequenceNumber;

        lounge.Join(alice);
        guild.SetMemberMute(alice, true);
        lounge.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"member {alice} mute"], events);
        Assert.Equal(before + 1, client.SequenceNumber);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("membership-filter")]
    public async Task SeedVoice_GuildWithoutTheBot_DispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var events = Observe(client);
        var before = client.SequenceNumber;

        lounge.Join(alice);
        guild.SetMemberMute(alice, true);
        guild.SetMemberDeaf(alice, true);
        lounge.Leave(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
        Assert.Equal(before, client.SequenceNumber);
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task SeedVoice_BotMovedThenDisconnected_ReceivesBothWithTheIdOfItsSession()
    {
        // Hypothesis (UR-152): a moderator who moves or disconnects the bot leaves its session_id as it was.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        using var client = await StartAsync(discord);
        using var listening = await StartAsync(discord);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var own = ObserveSessions(client);
        var seen = ObserveSessions(listening);

        afk.Join(discord.ApplicationId);
        afk.Leave(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotEqual(client.SessionId, listening.SessionId);
        Assert.Equal([(discord.ApplicationId, (ulong?)afk.Id, client.SessionId!), (discord.ApplicationId, null, client.SessionId!)], own);
        Assert.Equal(own, seen);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);

        // Its session goes on: the bot joins again by itself.
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal((discord.ApplicationId, (ulong?)lounge.Id, client.SessionId!), own.Last());
    }

    [Theory(Timeout = 30_000), Parity("VOICE_STATE_UPDATE"), Parity("GUILD_CREATE")]
    [InlineData("closed")]
    [InlineData("invalidated")]
    [InlineData("replaced")]
    public async Task SeedVoice_GatewaySessionEnds_OnlyTheBotLeaves(string end)
    {
        // The bot is the witness: its voice state ends with its session (hypothesis, UR-144), a seeded one with none.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        using var listening = await StartAsync(discord);
        lounge.Join(alice);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id), cancellationToken: ct);
        await discord.Gateway.FlushAsync(ct);
        var ended = client.SessionId!;
        var seen = ObserveSessions(listening);

        switch (end)
        {
            case "closed":
                await client.CloseAsync(cancellationToken: ct);
                break;
            case "invalidated":
                discord.Gateway.InvalidateSession(resumable: false, client);
                await discord.Gateway.WaitForReadyAsync(client, ct);
                break;
            default:
                await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: ct); // detached, then stale once the client identifies
                await client.StartAsync(cancellationToken: ct);
                await discord.Gateway.WaitForReadyAsync(client, ct);
                break;
        }

        await discord.Gateway.FlushAsync(ct);

        Assert.Equal([(discord.ApplicationId, (ulong?)null, ended)], seen);
        var state = Assert.Single(listening.Cache.Guilds[guild.Id].VoiceStates).Value;
        Assert.Equal((alice, (ulong?)lounge.Id), (state.UserId, state.ChannelId));
        Assert.DoesNotContain(state.SessionId, new[] { ended, client.SessionId, listening.SessionId });
        if (end != "closed")
        {
            Assert.NotEqual(ended, client.SessionId);
            Assert.Equal([alice], client.Cache.Guilds[guild.Id].VoiceStates.Keys);
        }
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Notes each voice state update with its channel (<c>-</c> for none) and its flags, and each member update with its own, in order.</summary>
    private static ConcurrentQueue<string> Observe(GatewayClient client)
    {
        var events = new ConcurrentQueue<string>();
        client.VoiceStateUpdate += state =>
            Note(
                $"voice {state.UserId} {state.ChannelId?.ToString() ?? "-"}",
                (state.IsSelfMuted, "self-mute"),
                (state.IsSelfDeafened, "self-deaf"),
                (state.IsMuted, "mute"),
                (state.IsDeafened, "deaf")
            );
        client.GuildUserUpdate += user => Note($"member {user.Id}", (user.Muted, "mute"), (user.Deafened, "deaf"));
        return events;

        ValueTask Note(string text, params (bool IsSet, string Name)[] flags)
        {
            events.Enqueue(string.Join(' ', flags.Where(flag => flag.IsSet).Select(flag => flag.Name).Prepend(text)));
            return default;
        }
    }

    private static ConcurrentQueue<(ulong UserId, ulong? ChannelId, string SessionId)> ObserveSessions(GatewayClient client)
    {
        var states = new ConcurrentQueue<(ulong, ulong?, string)>();
        client.VoiceStateUpdate += state =>
        {
            states.Enqueue((state.UserId, state.ChannelId, state.SessionId));
            return default;
        };
        return states;
    }
}
