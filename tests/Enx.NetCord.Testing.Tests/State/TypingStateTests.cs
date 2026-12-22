using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>Who may type where (M1-06C): the recipients of a private channel, and the bot where it is part of it.</summary>
public sealed class TypingStateTests
{
    private static ulong Bot(FakeDiscordState state) => state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;

    private static ulong User(FakeDiscordState state, string name) => state.CreateUser(new CreateUserInput(name)).Id;

    [Fact]
    public void TriggerTyping_NonParticipantOfAPrivateChannel_IsRefusedAndPublishesNothing()
    {
        var state = NewState();
        Bot(state);
        var alice = User(state, "alice");
        var mallory = User(state, "mallory");
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        using var subscription = state.SubscribeGateway();

        var result = state.TriggerTyping(StateCaller.Fixture, dm.Id, mallory);

        Assert.False(result.IsSuccess);
        Assert.Equal((StateFailureKind.NotChannelRecipient, dm.Id), (result.Failure.Kind, result.Failure.ResourceId));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void TriggerTyping_RecipientAndBot_AreAcceptedInTheDmOfTheBot()
    {
        var state = NewState();
        var bot = Bot(state);
        var alice = User(state, "alice");
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        using var subscription = state.SubscribeGateway();

        Assert.True(state.TriggerTyping(StateCaller.Fixture, dm.Id, alice).IsSuccess);
        Assert.True(state.TriggerTyping(StateCaller.Bot, dm.Id, bot).IsSuccess);

        Assert.Equal([alice, bot], Drain(subscription).Cast<TypingStarted>().Select(fact => fact.UserId));
    }

    [Fact]
    public void TriggerTyping_TheBotInAPrivateChannelWithoutIt_IsRefused()
    {
        var state = NewState();
        var bot = Bot(state);
        var channel = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(User(state, "alice"), User(state, "bob"))).Value.Channel;

        // The change number, not a subscription: a fact of this channel is never queued.
        var before = state.TakeProjection().LastChangeNumber;

        var fixture = state.TriggerTyping(StateCaller.Fixture, channel.Id, bot);
        var route = state.TriggerTyping(StateCaller.Bot, channel.Id, bot);

        // The route never reaches the recipient check: the access to the channel refuses first (amendment 14B of ADR 0014).
        Assert.Equal(StateFailureKind.NotChannelRecipient, fixture.Failure.Kind);
        Assert.Equal(StateFailureKind.MissingAccess, route.Failure.Kind);
        Assert.Equal(before, state.TakeProjection().LastChangeNumber);
    }
}
