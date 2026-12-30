using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The invite operations the seed drives (amendment 04H of ADR 0004): facts, their order and what a refusal leaves.</summary>
public sealed class InviteStateTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Join_LastUseOfAnInvite_PublishesInviteDeletedBeforeMemberAdded(bool newUser)
    {
        var state = NewState();
        var (guild, channel, alice) = Seed(state);
        var bob = state.CreateUser(new CreateUserInput("bob")).Id;
        var code = state
            .CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channel.Id, alice.Id, MaxUses: 2, Uses: 1))
            .ValueOrThrow()
            .Invite.Code;
        using var subscription = state.SubscribeGateway();
        Drain(subscription);

        if (newUser)
        {
            state
                .CreateUserAndMember(StateCaller.Fixture, guild.Id, new CreateUserInput("carol"), new MemberFixture(InviteCode: code))
                .ValueOrThrow();
        }
        else
        {
            state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bob, InviteCode: code)).ValueOrThrow();
        }

        var changes = Drain(subscription);
        Type[] expected = newUser
            ? [typeof(UserCreated), typeof(InviteDeleted), typeof(MemberAdded)]
            : [typeof(InviteDeleted), typeof(MemberAdded)];
        Assert.Equal(expected, changes.Select(change => change.GetType()));
        Assert.Equal(2, changes.OfType<InviteDeleted>().Single().Invite.Uses);
        Assert.Null(state.FindInvite(code));
    }

    [Fact]
    public void Join_ExplicitIdAlreadyAssigned_ThrowsAndLeavesTheInviteUnused()
    {
        var state = NewState();
        var (guild, channel, alice) = Seed(state);
        var code = state
            .CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channel.Id, alice.Id, MaxUses: 1))
            .ValueOrThrow()
            .Invite.Code;

        Assert.Throws<InvalidOperationException>(() =>
            state.CreateUserAndMember(
                StateCaller.Fixture,
                guild.Id,
                new CreateUserInput("carol", alice.Id),
                new MemberFixture(InviteCode: code)
            )
        );

        Assert.Equal(0, state.FindInvite(code)!.Uses);
    }

    [Fact]
    public void CreateChannelInvite_FutureCreatedAt_IsAcceptedAndTheLifetimeCountsFromIt()
    {
        var clock = new FakeTimeProvider(Start);
        var state = NewState(clock);
        var (_, channel, alice) = Seed(state);
        var createdAt = Start.AddDays(3).ToOffset(TimeSpan.FromHours(-5));

        var invite = state
            .CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channel.Id, alice.Id, MaxAge: 60, CreatedAt: createdAt))
            .ValueOrThrow()
            .Invite;

        Assert.Equal((createdAt, TimeSpan.Zero), (invite.CreatedAt, invite.CreatedAt.Offset));
        Assert.Equal(createdAt.AddSeconds(60), invite.ExpiresAt);
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(state.GetInvite(StateCaller.Fixture, invite.Code).IsSuccess);
        clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(60));
        Assert.Equal(StateFailureKind.UnknownInvite, state.GetInvite(StateCaller.Fixture, invite.Code).Failure.Kind);
    }

    [Fact]
    public void CreateChannelInvite_CreatedAtTheLastInstant_EndsThereInsteadOfOverflowing()
    {
        var state = NewState();
        var (_, channel, alice) = Seed(state);

        var invite = state
            .CreateChannelInvite(
                StateCaller.Fixture,
                new CreateInviteInput(channel.Id, alice.Id, MaxAge: 60, CreatedAt: DateTimeOffset.MaxValue)
            )
            .ValueOrThrow()
            .Invite;

        Assert.Equal(DateTimeOffset.MaxValue, invite.ExpiresAt);
        Assert.True(state.GetInvite(StateCaller.Fixture, invite.Code).IsSuccess);
    }

    [Fact]
    public void CreateChannelInvite_AlreadyExpiredOrUnknownInviter_IsRefusedWithoutAFact()
    {
        var state = NewState();
        var (_, channel, alice) = Seed(state);
        using var subscription = state.SubscribeGateway();
        Drain(subscription);

        var expired = state.CreateChannelInvite(
            StateCaller.Fixture,
            new CreateInviteInput(channel.Id, alice.Id, MaxAge: 60, CreatedAt: Start.AddSeconds(-60))
        );
        var unknown = state.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channel.Id, 424242));

        Assert.Equal(StateFailureKind.InviteAlreadyExpired, expired.Failure.Kind);
        Assert.Equal((StateFailureKind.UnknownUser, 424242UL), (unknown.Failure.Kind, unknown.Failure.ResourceId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void DeleteInvite_ExpectedGuildOfAnotherInvite_IsUnknown()
    {
        var state = NewState();
        var (guild, channel, alice) = Seed(state);
        var other = state.CreateGuild(new CreateGuildInput("other")).Value.Guild;
        var code = state.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channel.Id, alice.Id)).ValueOrThrow().Invite.Code;

        var refused = state.DeleteInvite(StateCaller.Fixture, code, other.Id);

        Assert.Equal(StateFailureKind.UnknownInvite, refused.Failure.Kind);
        Assert.True(state.DeleteInvite(StateCaller.Fixture, code, guild.Id).IsSuccess);
    }
}
