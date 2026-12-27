using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

public sealed class StateChangeFlowTests
{
    [Fact]
    public void Mutations_WhenSubscribed_ProduceOneConsecutivelyNumberedChangeEach()
    {
        var state = NewState();
        using var subscription = state.SubscribeGateway();

        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var (guild, channel, user) = Seed(state);
        var role = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "r")).Value;
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "v1")).Value;
        state.EditMessageContent(StateCaller.Fixture, channel.Id, message.Id, "v2");
        state.DeleteMessage(StateCaller.Fixture, channel.Id, message.Id);

        var changes = Drain(subscription);

        Assert.Equal(Enumerable.Range(1, changes.Count).Select(i => (long)i), changes.Select(c => c.Number));
        Assert.Collection(
            changes,
            c => Assert.Equal(bot.User, Assert.IsType<BotIdentityCreated>(c).User),
            c => Assert.Equal(guild.OwnerId, Assert.IsType<UserCreated>(c).User.Id), // the guild's synthetic owner comes first
            c => Assert.Equal(guild.Id, Assert.IsType<GuildCreated>(c).Everyone.Id),
            c => Assert.Equal(channel, Assert.IsType<ChannelCreated>(c).Channel),
            c => Assert.Equal(user, Assert.IsType<UserCreated>(c).User),
            c => Assert.Equal(user.Id, Assert.IsType<MemberAdded>(c).User.Id),
            c => Assert.Equal(role, Assert.IsType<RoleCreated>(c).Role),
            c => Assert.Equal(message, Assert.IsType<MessageCreated>(c).Message),
            c => Assert.Equal("v2", Assert.IsType<MessageEdited>(c).Message.Content),
            c =>
            {
                var deleted = Assert.IsType<MessageDeleted>(c);
                Assert.Equal((guild.Id, channel.Id, message.Id), (deleted.GuildId, deleted.ChannelId, deleted.MessageId));
            }
        );
    }

    [Fact]
    public void MessageCreated_OfAGuildMember_CarriesAuthorAndMembershipAsOfTheCommit()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "hi"));
        state.EditMessageContent(
            StateCaller.Fixture,
            channel.Id,
            state.ListMessages(StateCaller.Fixture, channel.Id, 1).Value[0].Id,
            "edited"
        );

        var changes = Drain(subscription);
        var created = Assert.IsType<MessageCreated>(changes[0]);
        Assert.Equal("hi", created.Message.Content); // not the later edit
        Assert.Null(created.Message.EditedTimestamp);
        Assert.Equal(user, created.Author);
        Assert.Equal(user.Id, created.AuthorMember!.UserId);
        var edited = Assert.IsType<MessageEdited>(changes[1]);
        Assert.Equal("edited", edited.Message.Content);
        Assert.Equal(user, edited.Author);
        Assert.Equal(user.Id, edited.AuthorMember!.UserId);
    }

    [Fact]
    public void MessageEdited_InADmChannel_HasNoAuthorMember()
    {
        var state = NewState();
        var user = state.CreateUser(new CreateUserInput("u"));
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(user.Id)).Value.Channel;
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(dm.Id, user.Id, "a")).Value;
        using var subscription = state.SubscribeGateway();

        state.EditMessageContent(StateCaller.Fixture, dm.Id, message.Id, "b");

        var edited = Assert.IsType<MessageEdited>(Assert.Single(Drain(subscription)));
        Assert.Null(edited.AuthorMember);
    }

    [Fact]
    public void Facts_OfAPrivateChannelWithoutTheBot_AreNumberedButNotQueued()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var alice = state.CreateUser(new CreateUserInput("alice")).Id;
        var bob = state.CreateUser(new CreateUserInput("bob")).Id;
        using var subscription = state.SubscribeGateway();
        var bound = subscription.Initial.LastChangeNumber;
        var emoji = ReactionEmoji.TryParse("👍", out var parsed) ? parsed : throw new InvalidOperationException();

        var userDm = state.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(alice, bob)).Value.Channel;
        var userGroup = state.CreateGroupDmChannel(new CreateGroupDmChannelInput([alice, bob], WithBot: false)).Value;
        foreach (var channelId in new[] { userDm.Id, userGroup.Id })
        {
            var first = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channelId, alice, "one")).Value;
            var second = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channelId, bob, "two")).Value;
            state.EditMessageContent(StateCaller.Fixture, channelId, first.Id, "edited").ValueOrThrow();
            state.AddReaction(StateCaller.Fixture, channelId, first.Id, emoji, bob).ValueOrThrow();
            state.PinMessage(StateCaller.Fixture, channelId, first.Id, bob).ValueOrThrow(); // the message, the pins, the system message
            state.TriggerTyping(StateCaller.Fixture, channelId, alice).ValueOrThrow();
            state.DeleteMessage(StateCaller.Fixture, channelId, second.Id).ValueOrThrow();
        }

        Assert.Empty(Drain(subscription));
        Assert.True(state.TakeProjection().LastChangeNumber > bound);

        // The same gestures in the bot's own DM are queued, with increasing numbers that skip the ones kept out.
        var botDm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice)).Value.Channel;
        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(botDm.Id, bot, "hi")).ValueOrThrow();
        var changes = Drain(subscription);
        Assert.Collection(changes, c => Assert.IsType<ChannelCreated>(c), c => Assert.IsType<MessageCreated>(c));
        Assert.True(changes[0].Number > bound + 1);
        Assert.Equal(changes[0].Number + 1, changes[1].Number);
    }

    [Fact]
    public async Task Facts_OfAnInteractionInAGroupDmWithoutTheBot_QueueTheInteractionAndTheEphemeralMessageOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")], withBot: false);
        using var subscription = discord.State.SubscribeGateway();

        await discord
            .Interactions.SlashCommand("game", alice, group.Id)
            .WithUserInstall()
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message("public"), cancellationToken: ct);
                    await interaction.SendFollowupMessageAsync(
                        new() { Content = "secret", Flags = MessageFlags.Ephemeral },
                        cancellationToken: ct
                    );
                },
                cancellationToken: ct
            );

        Assert.Collection(
            Drain(subscription),
            c => Assert.IsType<InteractionCreated>(c),
            c => Assert.Equal("secret", Assert.IsType<MessageCreated>(c).Message.Content)
        );
    }

    [Fact]
    public async Task Facts_OfAPinnedFollowupDeletedThroughItsTokenInAChannelWithoutTheBot_AreNotQueued()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var group = discord.Seed.GroupDMChannel([alice], withBot: false);
        using var subscription = discord.State.SubscribeGateway();

        // A modal submission answers with default messages (type 0), which can be pinned; a slash command's cannot.
        await discord
            .Interactions.ModalSubmit("form", alice, group.Id)
            .WithUserInstall()
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message("public"), cancellationToken: ct);
                    var followup = await interaction.SendFollowupMessageAsync(new() { Content = "pin me" }, cancellationToken: ct);
                    group.Pin(followup.Id, alice);
                    Assert.NotNull(discord.State.FindChannel(group.Id)!.LastPinTimestamp);
                    await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: ct);
                },
                cancellationToken: ct
            );

        Assert.IsType<InteractionCreated>(Assert.Single(Drain(subscription)));

        // The deletion keeps the date of the pin (UR-143).
        Assert.NotNull(discord.State.FindChannel(group.Id)!.LastPinTimestamp);
    }

    [Fact]
    public void Reads_Always_ProduceNoChange()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);
        var message = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "x")).Value;
        using var subscription = state.SubscribeGateway();
        var bound = subscription.Initial.LastChangeNumber;

        state.FindUser(user.Id);
        state.FindGuild(guild.Id);
        state.FindMessage(channel.Id, message.Id);
        state.ListMessages(StateCaller.Fixture, channel.Id, 10);
        state.ListGuildRoles(StateCaller.Fixture, guild.Id);
        state.TakeProjection();

        Assert.Empty(Drain(subscription));
        Assert.Equal(bound, state.TakeProjection().LastChangeNumber);
    }

    [Fact]
    public void FailedOperations_ProduceNoChangeAndConsumeNoNumber()
    {
        var state = NewState();
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(1, 2, "x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => state.CreateUser(new CreateUserInput("a", Id: 0)));
        var user = state.CreateUser(new CreateUserInput("ok"));

        var change = Assert.Single(Drain(subscription));
        Assert.Equal(1, change.Number);
        Assert.Equal(user, Assert.IsType<UserCreated>(change).User);
    }

    [Fact]
    public void Mutations_WithoutSubscriber_RetainNothingButStillAdvanceTheNumber()
    {
        var state = NewState();
        state.CreateUser(new CreateUserInput("a"));
        state.CreateUser(new CreateUserInput("b"));

        using var subscription = state.SubscribeGateway();

        Assert.Empty(Drain(subscription));
        Assert.Equal(2, subscription.Initial.LastChangeNumber);
    }

    [Fact]
    public void Subscribe_AfterSomeState_ReturnsProjectionAndBoundThenOnlyLaterChanges()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);

        using var subscription = state.SubscribeGateway();
        var later = state.CreateUser(new CreateUserInput("later"));

        var initial = subscription.Initial;
        Assert.Equal(5, initial.LastChangeNumber); // owner user, guild, channel, user, membership
        Assert.Equal([guild.Id], initial.Guilds.Select(g => g.Id));
        Assert.Equal([channel.Id], initial.Channels.Select(c => c.Id));
        Assert.Equal([guild.Id], initial.Roles.Select(r => r.Id));
        Assert.Equal([guild.OwnerId, user.Id], initial.Members.Select(m => m.UserId).Order());
        Assert.DoesNotContain(initial.Users, u => u.Id == later.Id);
        var change = Assert.Single(Drain(subscription));
        Assert.Equal(initial.LastChangeNumber + 1, change.Number);
    }

    [Fact]
    public void Projection_WithBotIdentity_ExposesIt()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot"));

        Assert.Equal(bot, state.TakeProjection().Bot);
        Assert.Null(NewState().TakeProjection().Bot);
    }

    [Fact]
    public void SubscribeGateway_WhileSubscribed_Throws()
    {
        var state = NewState();
        using var subscription = state.SubscribeGateway();

        Assert.Throws<InvalidOperationException>(() => state.SubscribeGateway());
    }

    [Fact]
    public async Task Dispose_Subscription_CompletesTheReaderAfterBufferedChangesAndAllowsResubscribing()
    {
        var state = NewState();
        var subscription = state.SubscribeGateway();
        state.CreateUser(new CreateUserInput("a"));

        subscription.Dispose();
        subscription.Dispose(); // idempotent
        state.CreateUser(new CreateUserInput("after"));

        var buffered = await subscription.Reader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.IsType<UserCreated>(buffered);
        await subscription.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(subscription.Reader.TryRead(out _)); // the change after Dispose was not queued

        using var second = state.SubscribeGateway();
        Assert.Equal(2, second.Initial.LastChangeNumber);
        Assert.Empty(Drain(second));
    }

    [Fact]
    public void Dispose_OldSubscription_DoesNotDetachANewerOne()
    {
        var state = NewState();
        var first = state.SubscribeGateway();
        first.Dispose();
        using var second = state.SubscribeGateway();

        first.Dispose();
        state.CreateUser(new CreateUserInput("a"));

        Assert.Single(Drain(second));
    }

    [Fact]
    public void Subscription_WithManyPendingChanges_NeverBlocksWriters()
    {
        var state = NewState();
        using var subscription = state.SubscribeGateway();

        for (var i = 0; i < 10_000; i++)
        {
            state.CreateUser(new CreateUserInput("u"));
        }

        var changes = Drain(subscription);
        Assert.Equal(10_000, changes.Count);
        Assert.Equal(changes.Select(c => c.Number).OrderBy(n => n), changes.Select(c => c.Number));
    }

    [Fact]
    public async Task Commits_FromManyThreads_KeepTheQueueOrderedByNumber()
    {
        var state = NewState();
        using var subscription = state.SubscribeGateway();

        await Task.WhenAll(
                Enumerable
                    .Range(0, 4)
                    .Select(_ =>
                        Task.Run(() =>
                        {
                            for (var i = 0; i < 500; i++)
                            {
                                state.CreateUser(new CreateUserInput("u"));
                            }
                        })
                    )
            )
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var numbers = Drain(subscription).Select(c => c.Number).ToList();
        Assert.Equal(Enumerable.Range(1, 2000).Select(i => (long)i), numbers);
    }
}
