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

    private static ImmutableArray<ulong> Users(FakeDiscordState state, int count)
        => [.. Enumerable.Range(0, count).Select(i => state.CreateUser(new CreateUserInput($"user{i}")).Id)];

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

    [Theory]
    [InlineData("")]
    public void CreateGroupDmChannel_EmptyName_Throws(string name)
    {
        var (state, _) = NewStateWithBot();

        Assert.Throws<ArgumentOutOfRangeException>(() => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(Users(state, 1), name)));
    }

    [Fact]
    public void CreateGroupDmChannel_NameInCodePoints_AcceptsOneHundredAndRefusesMore()
    {
        var (state, _) = NewStateWithBot();
        var users = Users(state, 1);

        var accepted = state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, string.Concat(Enumerable.Repeat("😀", 100)))).Value;

        Assert.Equal(100, accepted.Name!.EnumerateRunes().Count());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => state.CreateGroupDmChannel(new CreateGroupDmChannelInput(users, new string('a', 101))));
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
    public void CreateGuildChannel_PrivateKinds_AreRefusedAsInvalidChannelType()
    {
        var (state, _) = NewStateWithBot();
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;

        foreach (var kind in new[] { ChannelKind.Dm, ChannelKind.GroupDm })
        {
            var result = state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, kind, "x"));
            Assert.Equal(StateFailureKind.InvalidChannelType, result.Failure.Kind);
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

        Assert.Equal(StateFailureKind.NotChannelRecipient, state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, bob, "x")).Failure.Kind);
        Assert.Equal(StateFailureKind.NotChannelRecipient, state.CreateMessage(StateCaller.Bot, new CreateMessageInput(dm.Id, carol, "x")).Failure.Kind);
        Assert.Equal(StateFailureKind.NotChannelRecipient, state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, carol, "x")).Failure.Kind);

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

        Assert.Equal(StateFailureKind.UnknownUser, state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(group.Id, 4242, "x")).Failure.Kind);
    }

    [Fact]
    public void CreateMessage_GuildChannel_StillAcceptsAnyKnownUser()
    {
        var (state, _) = NewStateWithBot();
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;
        var channel = state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general")).Value;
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
        Assert.Equal(StateFailureKind.NotChannelRecipient, state.AddReaction(StateCaller.Fixture, group.Id, inGroup.Id, emoji, carol).Failure.Kind);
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
}
