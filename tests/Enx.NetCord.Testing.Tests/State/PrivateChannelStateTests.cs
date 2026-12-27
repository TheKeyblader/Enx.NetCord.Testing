using System.Collections.Immutable;
using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The invariants of private channels (ADR 0014, § 2): the bot is a participant, the recipient lists, the limits, who may act.</summary>
public sealed class PrivateChannelStateTests
{
    private static (FakeDiscordState State, BotIdentitySnapshot Bot) NewStateWithBot()
    {
        var state = NewState();
        return (state, state.CreateBotIdentity(new CreateBotIdentityInput("bot")));
    }

    private static ImmutableArray<ulong> Users(FakeDiscordState state, int count) =>
        [.. Enumerable.Range(0, count).Select(i => state.CreateUser(new CreateUserInput($"user{i}")).Id)];

    [Fact]
    public void CreateGroupDmChannel_Recipients_CreatesAGroupOwnedByTheBotThatDoesNotListIt()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 2);
        using var subscription = state.SubscribeGateway();

        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, "Raid")).Value;

        Assert.Equal(ChannelKind.GroupDm, group.Kind);
        Assert.Equal(ChannelFamily.Private, group.Traits.Family);
        Assert.Null(group.GuildId);
        Assert.Null(group.ParentId);
        Assert.Equal("Raid", group.Name);
        Assert.Equal(users.AsEnumerable(), group.RecipientIds.AsEnumerable());
        Assert.Equal(new GroupDmSettings(bot.User.Id, null, bot.Application.Id, Managed: true), group.Group);
        Assert.True(group.Traits.IsMessageable);
        var created = Assert.IsType<ChannelCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal(group.Id, created.Channel.Id);
    }

    [Fact]
    public void CreateGroupDmChannel_NoName_LeavesTheNameNull()
    {
        var (state, _) = NewStateWithBot();

        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 1))).Value;

        Assert.Null(group.Name);
    }

    [Fact]
    public void CreateGroupDmChannel_NineRecipients_IsTheLargestGroup()
    {
        var (state, _) = NewStateWithBot();

        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 9))).Value;

        Assert.Equal(9, group.RecipientIds.Length);
    }

    [Fact]
    public void CreateGroupDmChannel_ExplicitId_UsesItAndRefusesAnAssignedOne()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 1);

        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, Id: 7777)).Value;

        Assert.Equal(7777UL, group.Id);
        Assert.Throws<InvalidOperationException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, Id: 7777)));
    }

    [Fact]
    public void CreateGroupDmChannel_ListThatDoesNotDescribeAGroup_ThrowsBeforeAnyWrite()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 10);
        var alice = users[0];
        using var subscription = state.SubscribeGateway();

        Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput([])));
        Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users))); // ten besides the bot: eleven
        Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, alice])));
        Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, bot.User.Id])));
        Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(default)));

        Assert.Empty(Drain(subscription));
        Assert.Empty(state.TakeProjection().Channels);
    }

    [Fact]
    public void CreateGroupDmChannel_EmptyName_Throws()
    {
        var (state, _) = NewStateWithBot();

        Assert.Throws<ArgumentOutOfRangeException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 1), "")));
    }

    [Fact]
    public void CreateGroupDmChannel_NameInCodePoints_AcceptsOneHundredAndRefusesMore()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 1);

        var accepted = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, string.Concat(Enumerable.Repeat("😀", 100)))).Value;

        Assert.Equal(100, accepted.Name!.EnumerateRunes().Count());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, new string('a', 101)))
        );
    }

    [Fact]
    public void CreateGroupDmChannel_UnknownRecipient_FailsWithoutAllocatingAnId()
    {
        var inner = new DefaultSnowflakeGenerator();
        var generator = new ScriptedGenerator(inner.Next);
        var state = NewState(ids: generator);
        state.CreateBotIdentity(new CreateBotIdentityInput("bot", Id: 1));
        var users = Users(state, 1);
        var allocatedBefore = generator.Calls;
        using var subscription = state.SubscribeGateway();

        var result = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([users[0], 999_999]));

        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 999_999), result.Failure);
        Assert.Equal(allocatedBefore, generator.Calls);
        Assert.Empty(Drain(subscription));
        Assert.Empty(state.TakeProjection().Channels);
    }

    [Fact]
    public void CreateGroupDmChannel_NoBotIdentity_Throws()
    {
        var state = NewState();
        var user = state.CreateUser(new CreateUserInput("alice"));

        Assert.Throws<InvalidOperationException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput([user.Id])));
    }

    [Fact]
    public void CreateGroupDmChannel_EleventhGroup_IsRefusedWithMaxGroupDms()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 1);
        for (var i = 0; i < FakeDiscordState.MaxGroupDmChannels; i++)
        {
            state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users)).ValueOrThrow();
        }

        var result = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users));

        Assert.Equal(StateFailureKind.MaxGroupDms, result.Failure.Kind);
        Assert.Equal(FakeDiscordState.MaxGroupDmChannels, state.TakeProjection().Channels.Count(c => c.Kind == ChannelKind.GroupDm));
    }

    [Fact]
    public void GetOrCreateDmChannel_TheBotItself_FailsWithCannotMessageUserAndCreatesNothing()
    {
        var (state, bot) = NewStateWithBot();
        using var subscription = state.SubscribeGateway();

        var result = state.GetOrCreateDmChannel(new CreateDmChannelInput(bot.User.Id));

        Assert.Equal(new StateFailure(StateFailureKind.CannotMessageUser, bot.User.Id), result.Failure);
        Assert.Empty(Drain(subscription));
        Assert.Empty(state.TakeProjection().Channels);
    }

    [Fact]
    public void GetOrCreateDmChannel_UnknownUserWithABot_StaysUnknownUser()
    {
        var (state, _) = NewStateWithBot();

        Assert.Equal(StateFailureKind.UnknownUser, state.GetOrCreateDmChannel(new CreateDmChannelInput(12345)).Failure.Kind);
    }

    [Fact]
    public void GetOrCreateDmChannel_WithoutABotIdentity_RefusesNothing()
    {
        var state = NewState();
        var user = state.CreateUser(new CreateUserInput("alice"));

        Assert.True(state.GetOrCreateDmChannel(new CreateDmChannelInput(user.Id)).IsSuccess);
    }

    [Fact]
    public void CreateGuildChannel_PrivateKinds_AreRefusedAsCannotExecuteOnChannelType()
    {
        var (state, _) = NewStateWithBot();
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;

        foreach (var kind in new[] { ChannelKind.Dm, ChannelKind.GroupDm })
        {
            var result = state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, kind, "x"));
            Assert.Equal(StateFailureKind.CannotExecuteOnChannelType, result.Failure.Kind);
        }

        Assert.Empty(state.ListGuildChannels(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    public void CreateMessage_NonParticipantInADmOrGroupDm_IsRefusedForEveryCaller()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 3);
        var (alice, bob, carol) = (users[0], users[1], users[2]);
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, bob])).Value;

        Assert.Equal(
            StateFailureKind.NotChannelRecipient,
            state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, bob, "x")).Failure.Kind
        );
        Assert.Equal(
            StateFailureKind.NotChannelRecipient,
            state.CreateMessage(StateCaller.Bot, new CreateMessageInput(dm.Id, carol, "x")).Failure.Kind
        );
        Assert.Equal(
            StateFailureKind.NotChannelRecipient,
            state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, carol, "x")).Failure.Kind
        );

        Assert.True(state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, alice, "hi")).IsSuccess);
        Assert.True(state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, bot.User.Id, "hi")).IsSuccess);
        Assert.True(state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, bob, "hi")).IsSuccess);
        Assert.True(state.CreateMessage(StateCaller.Bot, new CreateMessageInput(group.Id, bot.User.Id, "hi")).IsSuccess);
    }

    [Fact]
    public void CreateMessage_UnknownAuthorInAGroupDm_StaysUnknownUser()
    {
        var (state, _) = NewStateWithBot();
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 1))).Value;

        Assert.Equal(
            StateFailureKind.UnknownUser,
            state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, 4242, "x")).Failure.Kind
        );
    }

    [Fact]
    public void CreateMessage_GuildChannel_StillAcceptsAnyKnownUser()
    {
        var (state, _) = NewStateWithBot();
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;
        var channel = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general"))
            .Value;
        var outsider = state.CreateUser(new CreateUserInput("outsider")); // not a member: a member who left keeps their messages

        Assert.True(state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, outsider.Id, "x")).IsSuccess);
    }

    [Fact]
    public void AddReaction_NonParticipantInAPrivateChannel_IsRefusedAndParticipantsAreAccepted()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 3);
        var (alice, bob, carol) = (users[0], users[1], users[2]);
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, bob])).Value;
        var inDm = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, alice, "hi")).Value;
        var inGroup = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, alice, "hi")).Value;
        var emoji = ReactionEmoji.TryParse("👍", out var parsed) ? parsed : throw new InvalidOperationException();

        Assert.Equal(StateFailureKind.NotChannelRecipient, state.AddReaction(StateCaller.Fixture, dm.Id, inDm.Id, emoji, bob).Failure.Kind);
        Assert.Equal(
            StateFailureKind.NotChannelRecipient,
            state.AddReaction(StateCaller.Fixture, group.Id, inGroup.Id, emoji, carol).Failure.Kind
        );
        Assert.True(state.AddReaction(StateCaller.Fixture, dm.Id, inDm.Id, emoji, alice).Value);
        Assert.True(state.AddReaction(StateCaller.Fixture, group.Id, inGroup.Id, emoji, bob).Value);
        Assert.True(state.AddReaction(StateCaller.Bot, group.Id, inGroup.Id, emoji, bot.User.Id).Value);
    }

    [Fact]
    public void GetChannel_GroupDm_IsVisibleToTheBotAndCarriesItsBlock()
    {
        var (state, bot) = NewStateWithBot();
        var group = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 1), "Raid")).Value;

        var read = state.GetChannel(StateCaller.Bot, group.Id).Value;

        Assert.Equal(bot.User.Id, read.Group!.OwnerId);
        Assert.Null(state.GetOrCreateDmChannel(new CreateDmChannelInput(read.RecipientIds[0])).Value.Channel.Group);
    }

    // --- Private channels without the bot (ADR 0014, amendment 14B) ----------------------------------------------------------------------

    [Fact]
    public void PrivateChannels_OfTheFourShapes_CarryThePresenceOfTheBotTheRecipientsAndTheGroupBlock()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 2);
        var (alice, bob) = (users[0], users[1]);

        var botDm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        var userDm = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(bob, alice)).Value.Channel;
        var botGroup = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users)).Value;
        var userGroup = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([bob, alice], "Friends", WithBot: false)).Value;

        Assert.Equal((ChannelKind.Dm, false), (botDm.Kind, botDm.BotAbsent));
        Assert.Equal([alice], botDm.RecipientIds.AsEnumerable());
        Assert.Null(botDm.Group);
        Assert.Equal((ChannelKind.Dm, true), (userDm.Kind, userDm.BotAbsent));
        Assert.Equal([bob, alice], userDm.RecipientIds.AsEnumerable()); // the order of the arguments
        Assert.Null(userDm.Group);
        Assert.Equal((ChannelKind.GroupDm, false), (botGroup.Kind, botGroup.BotAbsent));
        Assert.Equal(new GroupDmSettings(bot.User.Id, null, bot.Application.Id, Managed: true), botGroup.Group);
        Assert.Equal((ChannelKind.GroupDm, true), (userGroup.Kind, userGroup.BotAbsent));
        Assert.Equal([bob, alice], userGroup.RecipientIds.AsEnumerable());
        Assert.Equal(new GroupDmSettings(bob, null, null, Managed: false), userGroup.Group);
        Assert.Equal("Friends", userGroup.Name);
    }

    [Fact]
    public void GetOrCreateUserDmChannel_EitherOrder_ReturnsTheSameChannelAndIgnoresALaterExplicitId()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 2);
        var first = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(users[0], users[1], Id: 5001)).Value;
        using var subscription = state.SubscribeGateway();

        var reversed = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(users[1], users[0], Id: 5002)).Value;

        Assert.Equal((5001UL, true), (first.Channel.Id, first.Created));
        Assert.Equal((5001UL, false), (reversed.Channel.Id, reversed.Created));
        Assert.Empty(Drain(subscription));
        Assert.Single(state.TakeProjection().Channels);
    }

    [Fact]
    public void GetOrCreateUserDmChannel_SameUserOrTheBot_ThrowsBeforeAnyWrite()
    {
        var (state, bot) = NewStateWithBot();
        var alice = Users(state, 1)[0];

        var same = Assert.Throws<ArgumentException>(() => state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(alice, alice)));
        var withBot = Assert.Throws<ArgumentException>(() =>
            state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(alice, bot.User.Id))
        );

        Assert.StartsWith("A DM is between two different users.", same.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            "The bot is not part of a DM between two users: open its own DM with GetOrCreateDmChannel.",
            withBot.Message,
            StringComparison.Ordinal
        );
        Assert.Throws<ArgumentException>(() => state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(bot.User.Id, alice)));
        Assert.Empty(state.TakeProjection().Channels);
    }

    [Fact]
    public void GetOrCreateUserDmChannel_UnknownUser_FailsOnTheFirstOneWithoutAllocatingAnId()
    {
        var inner = new DefaultSnowflakeGenerator();
        var generator = new ScriptedGenerator(inner.Next);
        var state = NewState(ids: generator);
        state.CreateBotIdentity(new CreateBotIdentityInput("bot", Id: 1));
        var alice = Users(state, 1)[0];
        var allocatedBefore = generator.Calls;

        var both = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(888, 999));
        var second = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(alice, 999));

        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 888), both.Failure);
        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 999), second.Failure);
        Assert.Equal(allocatedBefore, generator.Calls);
        Assert.Empty(state.TakeProjection().Channels);
    }

    [Fact]
    public void GetOrCreateUserDmChannel_NoBotIdentity_Throws()
    {
        var state = NewState();
        var users = Users(state, 2);

        var thrown = Assert.Throws<InvalidOperationException>(() =>
            state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(users[0], users[1]))
        );

        Assert.Equal("The DM cannot be created: the bot identity does not exist yet.", thrown.Message);
    }

    [Fact]
    public void CreateGroupDmChannel_WithoutTheBot_HoldsUpToTenParticipantsAndNeverTheBot()
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 11);
        using var subscription = state.SubscribeGateway();

        var tooMany = Assert.Throws<ArgumentException>(() =>
            state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, WithBot: false))
        );
        var none = Assert.Throws<ArgumentException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput([], WithBot: false)));
        var listsBot = Assert.Throws<ArgumentException>(() =>
            state.CreateGroupDmChannel(new CreateGroupDmChannelInput([users[0], bot.User.Id], WithBot: false))
        );

        Assert.StartsWith("A group DM without the bot has between 1 and 10 participants.", tooMany.Message, StringComparison.Ordinal);
        Assert.StartsWith("A group DM without the bot has between 1 and 10 participants.", none.Message, StringComparison.Ordinal);
        Assert.StartsWith(
            "The bot is not part of this group DM: it cannot be one of its recipients.",
            listsBot.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(state.TakeProjection().Channels);
        var ten = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users.RemoveAt(10), WithBot: false)).Value;
        Assert.Equal(10, ten.RecipientIds.Length);
    }

    [Fact]
    public void CreateGroupDmChannel_GroupsWithoutTheBot_DoNotCountAgainstItsTen()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 1);
        state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, WithBot: false)).ValueOrThrow();
        for (var i = 0; i < FakeDiscordState.MaxGroupDmChannels; i++)
        {
            state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users)).ValueOrThrow();
        }

        Assert.Equal(StateFailureKind.MaxGroupDms, state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users)).Failure.Kind);
        Assert.True(state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, WithBot: false)).IsSuccess);
    }

    [Fact]
    public void FindDmChannel_OnlyADmBetweenTwoUsers_IsNotTheBotsDmWithEitherOfThem()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 2);
        var userDm = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(users[0], users[1])).Value.Channel;

        Assert.Null(state.FindDmChannel(users[0]));
        Assert.Null(state.FindDmChannel(users[1]));
        var botDm = state.GetOrCreateDmChannel(new CreateDmChannelInput(users[0])).Value;
        Assert.True(botDm.Created);
        Assert.NotEqual(userDm.Id, botDm.Channel.Id);
        Assert.Equal(botDm.Channel.Id, state.FindDmChannel(users[0])!.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UserOperations_InAPrivateChannelWithoutTheBot_AreForItsParticipantsAlone(bool group)
    {
        var (state, bot) = NewStateWithBot();
        var users = Users(state, 3);
        var (alice, bob, carol) = (users[0], users[1], users[2]);
        var channel = group
            ? state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, bob], WithBot: false)).Value
            : state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(alice, bob)).Value.Channel;
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, alice, "hi")).Value;
        var emoji = ReactionEmoji.TryParse("👍", out var parsed) ? parsed : throw new InvalidOperationException();

        foreach (var outsider in new[] { carol, bot.User.Id })
        {
            var refused = new StateFailure(StateFailureKind.NotChannelRecipient, channel.Id);
            Assert.Equal(refused, state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, outsider, "x")).Failure);
            Assert.Equal(refused, state.AddReaction(StateCaller.Fixture, channel.Id, message.Id, emoji, outsider).Failure);
            Assert.Equal(refused, state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, outsider).Failure);
        }

        Assert.True(state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, bob, "yo")).IsSuccess);
        Assert.True(state.AddReaction(StateCaller.Fixture, channel.Id, message.Id, emoji, bob).Value);
        Assert.True(state.PinMessage(StateCaller.Fixture, channel.Id, message.Id, bob).Value);
    }
}
