using System.Collections.Concurrent;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-07: the voice states of members other than the bot, as a session receives them. The seed puts them in voice (M3-07B; its gestures one by
/// one: <c>SeedVoiceGatewayTests</c>); only the tests of <c>SetVoiceState</c> itself, the operation behind opcode 4, call the state. The orders are
/// hypotheses (UR-144).
/// </summary>
public sealed class VoiceStateThirdPartyTests
{
    private const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates | GatewayIntents.GuildUsers;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SetVoiceState_Refused_ReportsTheReasonAndDispatchesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var voice = guild.VoiceChannel("lounge").Id;
        using var client = await StartAsync(discord);
        var events = Observe(client);

        Assert.Equal(StateFailureKind.UnknownGuild, SetVoiceState(discord, 42, alice, voice).Failure.Kind);
        Assert.Equal(StateFailureKind.UnknownMember, SetVoiceState(discord, guild.Id, stranger, voice).Failure.Kind);
        Assert.Equal(StateFailureKind.UnknownChannel, SetVoiceState(discord, guild.Id, alice, 42).Failure.Kind);
        Assert.Equal(
            StateFailureKind.UnknownChannel,
            SetVoiceState(discord, guild.Id, alice, elsewhere.VoiceChannel("other").Id).Failure.Kind
        );
        Assert.Equal(
            StateFailureKind.CannotExecuteOnChannelType,
            SetVoiceState(discord, guild.Id, alice, guild.TextChannel("general").Id).Failure.Kind
        );
        Assert.False(SetVoiceState(discord, guild.Id, alice, channelId: null).Value);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(events);
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task VoiceStateUpdate_MemberMutedByTheGuild_CarriesTheMuteOfTheMembership()
    {
        // Muted in an earlier stay: the mute comes back with the member (hypothesis, UR-152).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        lounge.Join(alice);
        guild.SetMemberMute(alice, true);
        lounge.Leave(alice);
        using var client = await StartAsync(discord);
        VoiceState? received = null;
        client.VoiceStateUpdate += state =>
        {
            received = state;
            return default;
        };

        lounge.Join(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal((alice, true, false, false), (received!.UserId, received.IsMuted, received.IsDeafened, received.IsSelfMuted));
        Assert.Equal("alice", received.User!.Username);
    }

    [Fact, Parity("VOICE_STATE_UPDATE")]
    public async Task SetVoiceState_AnotherSessionJoinsTheSameChannel_IsAChange()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var voice = guild.VoiceChannel("lounge").Id;
        using var client = await StartAsync(discord);
        var events = Observe(client);

        Assert.True(SetVoiceState(discord, guild.Id, alice, voice, "first").Value);
        Assert.False(SetVoiceState(discord, guild.Id, alice, voice, "first").Value);
        Assert.True(SetVoiceState(discord, guild.Id, alice, voice, "second").Value);
        discord.State.EndVoiceStatesOfSession("first"); // it no longer holds the voice state
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"voice {alice} {voice}", $"voice {alice} {voice}"], events);
        Assert.Equal("second", client.Cache.Guilds[guild.Id].VoiceStates[alice].SessionId);
    }

    [Theory, Parity("VOICE_STATE_UPDATE"), Parity("GUILD_MEMBER_REMOVE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MemberRemoved_InVoice_LeavesTheChannelFirst(bool ban)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.VoiceChannel("lounge").Join(alice);
        using var client = await StartAsync(discord);
        Assert.Contains(alice, client.Cache.Guilds[guild.Id].VoiceStates.Keys);
        var events = Observe(client);

        _ = ban ? guild.Ban(alice) : guild.RemoveMember(alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"voice {alice} ", $"removed {alice}"], events);
        Assert.Empty(client.Cache.Guilds[guild.Id].VoiceStates);
    }

    [Fact, Parity("VOICE_STATE_UPDATE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteChannel_MembersInVoice_LeaveAfterItByAscendingUserId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        var lounge = guild.VoiceChannel("lounge");
        lounge.Join(bob);
        lounge.Join(alice);
        guild.VoiceChannel("elsewhere").Join(carol);
        using var client = await StartAsync(discord);
        var events = Observe(client);

        await client.Rest.DeleteChannelAsync(lounge.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([$"deleted {lounge.Id}", $"voice {alice} ", $"voice {bob} "], events);
        Assert.Equal([carol], client.Cache.Guilds[guild.Id].VoiceStates.Keys);
    }

    [Theory, Parity("GUILD_CREATE")]
    [InlineData(Intents, 50, new[] { "alice" })] // « your bot and users in voice channels »
    [InlineData(Intents | GatewayIntents.GuildPresences, 50, new[] { "alice", "bob" })]
    [InlineData(Intents | GatewayIntents.GuildPresences, 50, new[] { "alice" }, true)] // large: « or are in a voice channel »
    public async Task GuildCreate_MemberInVoice_IsInTheMembers(
        GatewayIntents intents,
        int largeThreshold,
        string[] expected,
        bool large = false
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        for (var i = 0; large && i < largeThreshold; i++)
        {
            guild.Member($"user{i}");
        }

        guild.VoiceChannel("lounge").Join(alice);

        using var client = await StartAsync(discord, intents);

        var cached = client.Cache.Guilds[guild.Id];
        Assert.Equal(large, cached.IsLarge);
        Assert.Equal([alice], cached.VoiceStates.Keys);
        Assert.Equal(expected, cached.Users.Values.Select(user => user.Username).Where(name => name is "alice" or "bob").Order());
        Assert.Contains(discord.ApplicationId, cached.Users.Keys);
        Assert.True(!large || cached.Users.Count == 2); // the bot and alice only
    }

    private static StateResult<bool> SetVoiceState(
        FakeDiscord discord,
        ulong guildId,
        ulong userId,
        ulong? channelId,
        string session = "third-party"
    ) =>
        discord.State.SetVoiceState(
            StateCaller.Fixture,
            new SetVoiceStateInput(guildId, userId, channelId, SelfMute: false, SelfDeaf: false, session)
        );

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static ConcurrentQueue<string> Observe(GatewayClient client)
    {
        var events = new ConcurrentQueue<string>();
        client.VoiceStateUpdate += state => Note($"voice {state.UserId} {state.ChannelId}");
        client.GuildUserRemove += args => Note($"removed {args.User.Id}");
        client.GuildChannelDelete += channel => Note($"deleted {channel.Id}");
        return events;

        ValueTask Note(string text)
        {
            events.Enqueue(text);
            return default;
        }
    }
}
