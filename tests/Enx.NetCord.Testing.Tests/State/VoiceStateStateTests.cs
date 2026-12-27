using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// <c>JoinVoiceChannel</c> and <c>LeaveVoiceChannel</c> (M3-07B, amendment 04N of ADR 0004): the order of the refusals and the session
/// of a voice state.
/// </summary>
public sealed class VoiceStateStateTests
{
    private static readonly VoiceSelfFlags NoFlags = new(SelfMute: false, SelfDeaf: false);

    [Fact]
    public async Task JoinVoiceChannel_Refused_ReportsTheFirstReasonAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge").Id;
        var text = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var dm = discord.Seed.DMChannel(alice).Id;
        using var subscription = discord.State.SubscribeGateway();

        StateFailure Join(ulong channelId, ulong userId, VoiceSelfFlags? flags) =>
            discord.State.JoinVoiceChannel(StateCaller.Fixture, channelId, userId, flags).Failure;

        Assert.Equal(new StateFailure(StateFailureKind.UnknownChannel, 42), Join(42, 43, null));
        Assert.Equal(new StateFailure(StateFailureKind.CannotExecuteOnChannelType, dm), Join(dm, 43, null));
        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 43), Join(text, 43, null));
        Assert.Equal(new StateFailure(StateFailureKind.UnknownMember, stranger), Join(text, stranger, null));
        Assert.Equal(new StateFailure(StateFailureKind.CannotExecuteOnChannelType, text), Join(text, alice, null));
        Assert.Equal(new StateFailure(StateFailureKind.UserNotConnectedToVoice, alice), Join(voice, alice, null));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task LeaveVoiceChannel_Refused_ReportsTheFirstReasonAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge").Id;
        var other = guild.VoiceChannel("other").Id;
        var alice = guild.Member("alice");
        var stranger = discord.Seed.User("stranger");
        var dm = discord.Seed.DMChannel(alice).Id;
        discord.State.JoinVoiceChannel(StateCaller.Fixture, other, alice, NoFlags).ValueOrThrow();
        using var subscription = discord.State.SubscribeGateway();

        StateFailure Leave(ulong channelId, ulong userId) =>
            discord.State.LeaveVoiceChannel(StateCaller.Fixture, channelId, userId).Failure;

        Assert.Equal(new StateFailure(StateFailureKind.UnknownChannel, 42), Leave(42, 43));
        Assert.Equal(new StateFailure(StateFailureKind.CannotExecuteOnChannelType, dm), Leave(dm, 43));
        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 43), Leave(voice, 43));
        Assert.Equal(new StateFailure(StateFailureKind.UnknownMember, stranger), Leave(voice, stranger));
        Assert.Equal(new StateFailure(StateFailureKind.UserNotConnectedToVoice, alice), Leave(voice, alice));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task JoinVoiceChannel_NewVoiceState_GetsASessionDerivedFromTheUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge").Id;
        var alice = guild.Member("alice", id: 0xABCDEF);
        using var subscription = discord.State.SubscribeGateway();

        discord.State.JoinVoiceChannel(StateCaller.Fixture, voice, alice, NoFlags).ValueOrThrow();

        var fact = Assert.IsType<VoiceStateUpdated>(Assert.Single(Drain(subscription)));
        Assert.Equal("ffffffffffffffff0000000000abcdef", fact.VoiceState.SessionId);
        discord.State.EndVoiceStatesOfSession(new string('0', 31) + "1");
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JoinVoiceChannel_ExistingVoiceState_KeepsItsSession(bool withFlags)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("lounge").Id;
        var other = guild.VoiceChannel("other").Id;
        var alice = guild.Member("alice");
        discord
            .State.SetVoiceState(StateCaller.Fixture, new SetVoiceStateInput(guild.Id, alice, voice, SelfMute: true, SelfDeaf: true, "own"))
            .ValueOrThrow();
        using var subscription = discord.State.SubscribeGateway();

        var changed = discord.State.JoinVoiceChannel(StateCaller.Fixture, other, alice, withFlags ? NoFlags : null);

        Assert.True(changed.Value);
        var moved = Assert.IsType<VoiceStateUpdated>(Assert.Single(Drain(subscription))).VoiceState;
        Assert.Equal(("own", !withFlags, !withFlags), (moved.SessionId, moved.SelfMute, moved.SelfDeaf));
    }
}
