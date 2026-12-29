using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

public sealed class PinStateTests
{
    [Fact]
    public void CreateMessage_Pinned251stInAChannel_FailsWithMaxPinsAndAllocatesNothing()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        for (var i = 0; i < FakeDiscordState.MaxPinsPerChannel; i++)
        {
            state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "p", Pinned: true)).ValueOrThrow();
        }

        var refused = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "p", Pinned: true));

        Assert.Equal(StateFailureKind.MaxPins, refused.Failure.Kind);
        Assert.Equal(
            FakeDiscordState.MaxPinsPerChannel,
            state.ListPins(StateCaller.Fixture, channel.Id, before: null, limit: 1000).Value.Items.Length
        );
    }

    [Fact]
    public void CreateMessage_Pinned_PublishesMessageCreatedThenChannelPinsUpdatedAndSetsTheLastPin()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "p", Pinned: true)).Value;

        var changes = Drain(subscription);
        Assert.Equal(2, changes.Count);
        Assert.Equal(message.Id, Assert.IsType<MessageCreated>(changes[0]).Message.Id);
        var pins = Assert.IsType<ChannelPinsUpdated>(changes[1]);
        Assert.Equal((guild.Id, channel.Id, Start), (pins.GuildId, pins.ChannelId, pins.LastPinTimestamp));
        Assert.Equal(Start, state.FindChannel(channel.Id)!.LastPinTimestamp);
    }

    [Fact]
    public void CreateMessage_NotPinned_PublishesOnlyMessageCreated()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "p")).ValueOrThrow();

        Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public void PinMessage_SystemMessageOfThePin_HasAnEmptyListOfComponentsNeverNull()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "x")).Value;

        state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, user.Id).ValueOrThrow();

        var system = Assert.Single(state.ListMessages(StateCaller.Fixture, channel.Id, limit: 100).Value, listed => listed.Type == 6);
        Assert.Equal(System.Text.Json.JsonValueKind.Array, system.Components.ValueKind);
        Assert.Equal(0, system.Components.GetArrayLength());
    }

    [Fact]
    public void PinMessage_GeneratorFails_PinsNothingAndPublishesNothing()
    {
        var ids = new DefaultSnowflakeGenerator();
        var failing = false;
        var state = NewState(ids: new ScriptedGenerator(now => failing ? throw new InvalidOperationException("no more") : ids.Next(now)));
        var (_, channel, user) = Seed(state);
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "x")).Value;
        using var subscription = state.SubscribeGateway();
        failing = true;

        Assert.Throws<InvalidOperationException>(() => state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, user.Id));

        Assert.Empty(Drain(subscription));
        Assert.False(state.FindMessage(channel.Id, message.Id)!.Pinned);
        Assert.Null(state.FindChannel(channel.Id)!.LastPinTimestamp);
    }

    [Fact]
    public void PinMessage_UnknownPinner_FailsWithUnknownUserAndCommitsNothing()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "x")).Value;
        using var subscription = state.SubscribeGateway();

        var refused = state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, userId: 999);

        Assert.Equal(StateFailureKind.UnknownUser, refused.Failure.Kind);
        Assert.Empty(Drain(subscription));
        Assert.False(state.FindMessage(channel.Id, message.Id)!.Pinned);
    }

    [Fact]
    public void PinMessage_NonParticipantOfAPrivateChannel_FailsWithNotChannelRecipientAfterTheUserAndBeforeIdempotence()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var alice = state.CreateUser(new CreateUserInput("alice"));
        var mallory = state.CreateUser(new CreateUserInput("mallory"));
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice.Id)).Value.Channel;
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, alice.Id, "x", Pinned: true)).Value;
        var plain = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, alice.Id, "y")).Value;
        using var subscription = state.SubscribeGateway();

        var unknown = state.PinMessage(StateCaller.Fixture, dm.Id, plain.Id, userId: 999);
        var refusedNew = state.PinMessage(StateCaller.Fixture, dm.Id, plain.Id, mallory.Id);
        var refusedAlreadyPinned = state.PinMessage(StateCaller.Fixture, dm.Id, message.Id, mallory.Id);

        Assert.Equal(StateFailureKind.UnknownUser, unknown.Failure.Kind);
        Assert.Equal(StateFailureKind.NotChannelRecipient, refusedNew.Failure.Kind);
        Assert.Equal(StateFailureKind.NotChannelRecipient, refusedAlreadyPinned.Failure.Kind);
        Assert.Empty(Drain(subscription));
        Assert.False(state.FindMessage(dm.Id, plain.Id)!.Pinned);
    }

    [Fact]
    public void PinMessage_SystemMessageByAnUnknownUser_FailsWithTheMessageTypeFirst()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var system = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "", Type: 1)).Value;

        var refused = state.PinMessage(StateCaller.Fixture, channel.Id, system.Id, userId: 999);

        Assert.Equal(StateFailureKind.CannotExecuteOnSystemMessage, refused.Failure.Kind);
    }

    [Fact]
    public void ListPins_BeforeTheOldestPin_ReturnsNothing()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "x")).Value;
        state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, user.Id).ValueOrThrow();
        var pinnedAt = state.FindChannel(channel.Id)!.LastPinTimestamp!.Value;

        var page = state.ListPins(StateCaller.Fixture, channel.Id, before: pinnedAt, limit: 50).Value;

        Assert.Empty(page.Items);
        Assert.False(page.HasMore);
    }
}
