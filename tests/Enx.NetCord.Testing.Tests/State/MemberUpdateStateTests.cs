using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>
/// The member rules of amendment 04K of ADR 0004: the refusal of a timeout separated by caller, the duration counted on the clock of
/// the mutation, and the one check of a new membership before any allocation.
/// </summary>
public sealed class MemberUpdateStateTests
{
    private static ulong AdministratorRole(FakeDiscord discord, ulong guildId) =>
        discord.State.CreateRole(StateCaller.Fixture, new CreateRoleInput(guildId, "Admins", Permissions: 1UL << 3)).Value.Id;

    private static UpdateMemberInput Timeout(ulong guildId, ulong userId) => new(guildId, userId, TimeoutDuration: TimeSpan.FromHours(1));

    [Fact]
    public async Task UpdateGuildMember_TimeoutOfTheBot_IsRefusedToTheBotCallerOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0); // an administrator cannot be timed out by anyone

        var byBot = discord.State.UpdateGuildMember(StateCaller.Bot, Timeout(guild.Id, discord.ApplicationId));
        var byFixture = discord.State.UpdateGuildMember(StateCaller.Fixture, Timeout(guild.Id, discord.ApplicationId));

        Assert.Equal(StateFailureKind.MissingPermissions, byBot.Failure.Kind);
        Assert.True(byFixture.IsSuccess);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateGuildMember_TimeoutOfTheOwnerOrAnAdministrator_IsRefusedToEveryCaller(bool owner)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var userId = owner ? guild.OwnerId : guild.Member("alice", options: new() { RoleIds = [AdministratorRole(discord, guild.Id)] });
        using var subscription = discord.State.SubscribeGateway();

        var byBot = discord.State.UpdateGuildMember(StateCaller.Bot, Timeout(guild.Id, userId));
        var byFixture = discord.State.UpdateGuildMember(StateCaller.Fixture, Timeout(guild.Id, userId));

        Assert.Equal(StateFailureKind.MissingPermissions, byBot.Failure.Kind);
        Assert.Equal(StateFailureKind.MissingPermissions, byFixture.Failure.Kind);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task UpdateGuildMember_UnknownRoleForTheFixtureCaller_FailsWithUnknownRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");

        var refused = discord.State.UpdateGuildMember(StateCaller.Fixture, new UpdateMemberInput(guild.Id, alice, RoleIds: [424242]));

        Assert.Equal(StateFailureKind.UnknownRole, refused.Failure.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateGuildMember_MuteOrDeafOutOfVoice_IsRefusedToEveryCaller(bool deaf)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var update = deaf ? new UpdateMemberInput(guild.Id, alice, Deaf: true) : new UpdateMemberInput(guild.Id, alice, Mute: true);
        using var subscription = discord.State.SubscribeGateway();

        var byBot = discord.State.UpdateGuildMember(StateCaller.Bot, update);
        var byFixture = discord.State.UpdateGuildMember(StateCaller.Fixture, update);

        Assert.Equal(StateFailureKind.UserNotConnectedToVoice, byBot.Failure.Kind);
        Assert.Equal(StateFailureKind.UserNotConnectedToVoice, byFixture.Failure.Kind);
        var member = discord.State.FindMember(guild.Id, alice)!;
        Assert.Equal((false, false), (member.Mute, member.Deaf));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task UpdateGuildMember_ChannelChangeOutOfVoice_IsRefusedToEveryCaller()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var move = new UpdateMemberInput(guild.Id, alice, ChannelId: Change<ulong?>.To(guild.VoiceChannel("lounge").Id));

        var byBot = discord.State.UpdateGuildMember(StateCaller.Bot, move);
        var byFixture = discord.State.UpdateGuildMember(StateCaller.Fixture, move);

        Assert.Equal(StateFailureKind.UserNotConnectedToVoice, byBot.Failure.Kind);
        Assert.Equal(StateFailureKind.UserNotConnectedToVoice, byFixture.Failure.Kind);
    }

    [Fact]
    public async Task UpdateGuildMember_TimeoutDuration_IsCountedFromOneReadOfTheClock()
    {
        var clock = new CountingTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var reads = clock.Reads;

        var updated = discord.State.UpdateGuildMember(StateCaller.Fixture, Timeout(guild.Id, alice));

        Assert.Equal(Start.AddHours(1), updated.Value.Member.CommunicationDisabledUntil);
        Assert.Equal(reads + 1, clock.Reads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewMembership_UnknownRoleOrTimedOutAdministrator_FailsBeforeAnyAllocationOrWrite(bool newUser)
    {
        var inner = new DefaultSnowflakeGenerator();
        var ids = new ScriptedGenerator(inner.Next);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var admins = AdministratorRole(discord, guild.Id);
        var user = discord.Seed.User("user");
        using var subscription = discord.State.SubscribeGateway();
        var calls = ids.Calls;

        StateFailureKind Add(MemberFixture fixture) =>
            newUser
                ? discord.State.CreateUserAndMember(StateCaller.Fixture, guild.Id, new CreateUserInput("alice"), fixture).Failure.Kind
                : discord
                    .State.AddMember(
                        StateCaller.Fixture,
                        new AddMemberInput(guild.Id, user, RoleIds: fixture.RoleIds, TimedOutFor: fixture.TimedOutFor)
                    )
                    .Failure.Kind;

        Assert.Equal(StateFailureKind.UnknownRole, Add(new MemberFixture([424242])));
        Assert.Equal(StateFailureKind.MissingPermissions, Add(new MemberFixture([admins], TimedOutFor: TimeSpan.FromHours(1))));
        Assert.Empty(Drain(subscription));
        Assert.Equal(calls, ids.Calls);
        Assert.Null(discord.State.FindMember(guild.Id, user));
    }

    [Fact]
    public async Task AddMember_JoinedAtWithAnOffset_IsStoredInUtc()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var user = discord.Seed.User("alice");
        var joinedAt = new DateTimeOffset(2019, 6, 1, 12, 0, 0, TimeSpan.FromHours(2));

        var member = discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, user, JoinedAt: joinedAt)).Value;

        Assert.Equal(joinedAt, member.JoinedAt);
        Assert.Equal(TimeSpan.Zero, member.JoinedAt.Offset);
    }

    [Fact]
    public async Task AddMember_WithSettings_PublishesOneMemberAddedCarryingThemAndNoMemberUpdated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var mods = guild.Role("mods");
        using var subscription = discord.State.SubscribeGateway();

        guild.Member(
            "alice",
            options: new()
            {
                RoleIds = [mods],
                Nickname = "Al",
                TimedOutFor = TimeSpan.FromHours(1),
            }
        );

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        Assert.IsType<UserCreated>(changes[0]);
        var added = Assert.IsType<MemberAdded>(changes[1]);
        Assert.Equal([mods], added.Member.RoleIds.AsEnumerable());
        Assert.Equal("Al", added.Member.Nick);
        Assert.Equal(VirtualTimeProvider.DefaultNow.AddHours(1), added.Member.CommunicationDisabledUntil);
    }
}
