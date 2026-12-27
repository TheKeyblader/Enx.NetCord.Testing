using System.Collections.Concurrent;
using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>SeededVoiceChannel.Join</c> and <c>Leave</c>, <c>SeededGuild.SetMemberMute</c> and <c>SetMemberDeaf</c> (M3-07B, amendment 04N of ADR
/// 0004). What a session receives is in <c>SeedVoiceGatewayTests</c>. A moved bot and the mute that survives a departure are hypotheses (UR-152).
/// </summary>
public sealed class SeedVoiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Join_Member_PublishesOneVoiceStateWithoutARestRequestNorAnId()
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();
        var calls = ids.Calls;

        lounge.Join(alice);

        var voice = Assert.IsType<VoiceStateUpdated>(Assert.Single(Drain(subscription))).VoiceState;
        Assert.Equal((guild.Id, (ulong?)lounge.Id, alice), (voice.GuildId, voice.ChannelId, voice.UserId));
        Assert.Equal((false, false, false, false, false), (voice.SelfMute, voice.SelfDeaf, voice.Mute, voice.Deaf, voice.Suppress));
        Assert.Equal(32, voice.SessionId.Length);
        Assert.Equal(calls, ids.Calls);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task Join_OtherChannelOrOtherFlags_ReplacesTheVoiceStateAndKeepsTheSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        lounge.Join(alice, new() { SelfMute = true });
        afk.Join(alice, new() { SelfMute = true });
        afk.Join(alice, new() { SelfDeaf = true });
        afk.Join(alice);

        var states = Drain(subscription).Cast<VoiceStateUpdated>().Select(fact => fact.VoiceState).ToList();
        Assert.Equal(
            [((ulong?)lounge.Id, true, false), (afk.Id, true, false), (afk.Id, false, true), (afk.Id, false, false)],
            states.Select(state => (state.ChannelId, state.SelfMute, state.SelfDeaf))
        );
        Assert.Single(states.Select(state => state.SessionId).Distinct());
    }

    [Fact]
    public async Task Join_SameChannelAndFlags_PublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        lounge.Join(alice, new() { SelfDeaf = true });
        lounge.Join(bob);
        using var subscription = discord.State.SubscribeGateway();

        lounge.Join(alice, new() { SelfDeaf = true });
        lounge.Join(bob);
        lounge.Join(bob, new());

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Leave_MemberInTheChannel_PublishesAVoiceStateWithoutAChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        lounge.Join(alice);
        using var subscription = discord.State.SubscribeGateway();

        lounge.Leave(alice);

        var voice = Assert.IsType<VoiceStateUpdated>(Assert.Single(Drain(subscription))).VoiceState;
        Assert.Equal((alice, (ulong?)null), (voice.UserId, voice.ChannelId));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    public async Task Join_StageChannel_ArrivesInTheAudience()
    {
        // suppress on arrival is a hypothesis (UR-144).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var stage = guild.StageChannel("stage");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        stage.Join(alice);
        lounge.Join(alice);
        stage.Join(alice);

        Assert.Equal([true, false, true], Drain(subscription).Cast<VoiceStateUpdated>().Select(fact => fact.VoiceState.Suppress));
    }

    [Fact]
    public async Task JoinAndLeave_UnknownUserOrNonMember_ThrowAndWriteNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var stranger = discord.Seed.User("stranger");
        using var subscription = discord.State.SubscribeGateway();

        var unknown = Assert.Throws<InvalidOperationException>(() => lounge.Join(424242));
        var notMember = Assert.Throws<InvalidOperationException>(() => lounge.Join(stranger));
        var leaving = Assert.Throws<InvalidOperationException>(() => lounge.Leave(stranger));

        Assert.Equal("User 424242 does not exist in this fake.", unknown.Message);
        Assert.Equal($"Member {stranger} does not exist in this guild of this fake.", notMember.Message);
        Assert.Equal(notMember.Message, leaving.Message);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task JoinAndLeave_DeletedChannel_Throw()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.DeleteChannelAsync(lounge.Id, cancellationToken: Ct);

        var joined = Assert.Throws<InvalidOperationException>(() => lounge.Join(alice));
        var left = Assert.Throws<InvalidOperationException>(() => lounge.Leave(alice));

        Assert.Equal($"Channel {lounge.Id} does not exist in this fake.", joined.Message);
        Assert.Equal(joined.Message, left.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leave_MemberNotInThisChannel_Throws(bool elsewhere)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        if (elsewhere)
        {
            guild.VoiceChannel("afk").Join(alice);
        }

        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(() => lounge.Leave(alice));

        Assert.Equal($"User {alice} is not in voice channel {lounge.Id}.", exception.Message);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Join_BotOutsideVoice_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var lounge = discord.Seed.Guild("Test").VoiceChannel("lounge");
        using var subscription = discord.State.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(() => lounge.Join(discord.ApplicationId));

        Assert.Equal(
            "The bot joins a voice channel through its own Gateway client (opcode 4): the seed only moves or disconnects it once it is in voice.",
            exception.Message
        );
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task Join_BotWithOptions_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var lounge = discord.Seed.Guild("Test").VoiceChannel("lounge");

        var exception = Assert.Throws<ArgumentException>(() => lounge.Join(discord.ApplicationId, new()));

        Assert.Equal("options", exception.ParamName);
        Assert.StartsWith(
            "The self mute and deafen flags of the bot are its own: pass no options to move it.",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task JoinAndLeave_BotInVoice_MoveAndDisconnectItKeepingItsSessionAndFlags()
    {
        // The bot moved by a moderator keeps its session and its self flags (hypothesis, UR-152).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var states = new ConcurrentQueue<VoiceState>();
        client.VoiceStateUpdate += state =>
        {
            states.Enqueue(state);
            return default;
        };
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfDeaf = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        afk.Join(discord.ApplicationId);
        afk.Join(discord.ApplicationId);
        afk.Leave(discord.ApplicationId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([lounge.Id, afk.Id, null], states.Select(state => state.ChannelId));
        Assert.All(states, state => Assert.Equal((client.SessionId, true), (state.SessionId, state.IsSelfDeafened)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetMemberMuteOrDeaf_MemberInVoice_PublishesBothChangesOnlyWhenTheValueChanges(bool deaf)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.VoiceChannel("lounge").Join(alice);
        using var subscription = discord.State.SubscribeGateway();
        Action<bool> set = deaf ? value => guild.SetMemberDeaf(alice, value) : value => guild.SetMemberMute(alice, value);

        set(true);
        set(true);

        var changes = Drain(subscription);
        Assert.Equal([typeof(MemberUpdated), typeof(VoiceStateUpdated)], changes.Select(change => change.GetType()));
        var voice = ((VoiceStateUpdated)changes[1]).VoiceState;
        Assert.Equal((!deaf, deaf), (voice.Mute, voice.Deaf));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SetMemberMuteOrDeaf_BotInVoice_SendsTheMemberThenTheVoiceStateKeepingItsSessionAndSelfFlags(bool deaf)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var bot = discord.ApplicationId;
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, lounge.Id) { SelfMute = true }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var events = new ConcurrentQueue<object>();
        client.GuildUserUpdate += user =>
        {
            events.Enqueue(user);
            return default;
        };
        client.VoiceStateUpdate += state =>
        {
            events.Enqueue(state);
            return default;
        };
        Action<bool> set = deaf ? value => guild.SetMemberDeaf(bot, value) : value => guild.SetMemberMute(bot, value);

        set(true);
        set(true);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Collection(
            events,
            first =>
            {
                var member = Assert.IsType<GuildUser>(first, exactMatch: false);
                Assert.Equal((bot, !deaf, deaf), (member.Id, member.Muted, member.Deafened));
            },
            second =>
            {
                var voice = Assert.IsType<VoiceState>(second);
                Assert.Equal((bot, (ulong?)lounge.Id, client.SessionId), (voice.UserId, voice.ChannelId, voice.SessionId));
                Assert.Equal((!deaf, deaf, true, false), (voice.IsMuted, voice.IsDeafened, voice.IsSelfMuted, voice.IsSelfDeafened));
            }
        );
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SetMemberMuteOrDeaf_UserOutOfVoice_Throws(bool deaf, bool bot)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = bot ? discord.ApplicationId : guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        // false as much as true: the rule of the PATCH route (hypothesis, UR-145).
        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            if (deaf)
            {
                guild.SetMemberDeaf(alice, false);
            }
            else
            {
                guild.SetMemberMute(alice, false);
            }
        });

        Assert.Equal(
            $"User {alice} is not in a voice channel of guild {guild.Id}: a member is muted or deafened by the guild only while connected to voice.",
            exception.Message
        );
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task SetMemberMuteAndDeaf_NonMember_Throws()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");

        var muted = Assert.Throws<InvalidOperationException>(() => guild.SetMemberMute(stranger, true));
        var unknown = Assert.Throws<InvalidOperationException>(() => guild.SetMemberDeaf(424242, true));

        Assert.Equal($"Member {stranger} does not exist in this guild of this fake.", muted.Message);
        Assert.Equal("User 424242 does not exist in this fake.", unknown.Message);
    }

    [Fact]
    public async Task SetMemberMute_MemberWhoLeftAndJoinsAgain_IsStillMutedAndDeafened()
    {
        // The mute and deafen of the guild stay on the membership (hypothesis, UR-152).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        lounge.Join(alice);
        guild.SetMemberMute(alice, true);
        guild.SetMemberDeaf(alice, true);
        lounge.Leave(alice);
        using var rest = discord.CreateRestClient();
        var away = await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        lounge.Join(alice);

        Assert.Equal((true, true), (away.Muted, away.Deafened));
        var voice = Assert.IsType<VoiceStateUpdated>(Assert.Single(Drain(subscription))).VoiceState;
        Assert.Equal((true, true, false, false), (voice.Mute, voice.Deaf, voice.SelfMute, voice.SelfDeaf));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("40032")]
    public async Task ModifyGuildUserAsync_ThirdPartyPutInVoiceByTheSeed_MutesDeafensAndMovesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var afk = guild.VoiceChannel("afk");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Muted = true, cancellationToken: Ct)
        );
        lounge.Join(alice, new() { SelfDeaf = true });
        using var subscription = discord.State.SubscribeGateway();
        var updated = await rest.ModifyGuildUserAsync(
            guild.Id,
            alice,
            o =>
            {
                o.Muted = true;
                o.Deafened = true;
                o.ChannelId = afk.Id;
            },
            cancellationToken: Ct
        );

        AssertError(refused, HttpStatusCode.BadRequest, 40032);
        Assert.Equal((true, true), (updated.Muted, updated.Deafened));
        var voice = Assert.Single(Drain(subscription).OfType<VoiceStateUpdated>()).VoiceState;
        Assert.Equal(((ulong?)afk.Id, true, true, true), (voice.ChannelId, voice.Mute, voice.Deaf, voice.SelfDeaf));
        afk.Leave(alice);
        Assert.Throws<InvalidOperationException>(() => lounge.Leave(alice));
    }

    [Fact]
    public async Task VoiceGestures_GuildWithoutTheBot_Apply()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", withBot: false);
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        using var subscription = discord.State.SubscribeGateway();

        lounge.Join(alice);
        guild.SetMemberMute(alice, true);
        guild.SetMemberDeaf(alice, true);
        lounge.Leave(alice);

        Assert.Equal(4, Drain(subscription).OfType<VoiceStateUpdated>().Count());
    }

    [Theory]
    [InlineData("remove")]
    [InlineData("ban")]
    public async Task Leave_AfterTheMembershipEnded_Throws(string end)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        lounge.Join(alice);
        using var subscription = discord.State.SubscribeGateway();

        _ = end == "ban" ? guild.Ban(alice) : guild.RemoveMember(alice);

        Assert.Null(Assert.Single(Drain(subscription).OfType<VoiceStateUpdated>()).VoiceState.ChannelId);
        Assert.Throws<InvalidOperationException>(() => lounge.Leave(alice));
    }

    [Fact]
    public async Task VoiceGestures_DisposedFake_Throw()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        var alice = guild.Member("alice");
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => lounge.Join(alice));
        Assert.Throws<ObjectDisposedException>(() => lounge.Leave(alice));
        Assert.Throws<ObjectDisposedException>(() => guild.SetMemberMute(alice, true));
        Assert.Throws<ObjectDisposedException>(() => guild.SetMemberDeaf(alice, true));
    }
}
