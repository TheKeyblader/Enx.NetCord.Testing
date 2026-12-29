using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The invariants and the facts of the threads of the state (ADR 0020, § 1 and § 8).</summary>
public sealed class ThreadStateTests
{
    [Fact]
    public void CreateThread_IsKeptOutOfTheChannelListAndItsLimits()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);

        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, Public: true));

        var projection = state.TakeProjection();
        Assert.Contains(projection.Channels, c => c.Id == thread.Id);
        Assert.Equal(ChannelKind.PublicThread, state.FindChannel(thread.Id)!.Kind);
        Assert.DoesNotContain(state.ListGuildChannels(StateCaller.Fixture, guild.Id).Value, c => c.Id == thread.Id);
    }

    [Fact]
    public void CreateThread_PublicThread_PublishesTheThreadItsMemberThenTheSystemMessage()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, Public: true));

        Assert.Collection(
            Drain(subscription),
            c => Assert.Equal(thread, Assert.IsType<ThreadCreated>(c).Thread),
            c =>
            {
                var members = Assert.IsType<ThreadMembersUpdated>(c);
                Assert.True(members.IsCreation);
                Assert.Equal(user.Id, Assert.Single(members.Added).Thread.UserId);
                Assert.Empty(members.RemovedIds);
            },
            c => Assert.Equal((thread.Id, 18), (Assert.IsType<MessageCreated>(c).Message.Id, Assert.IsType<MessageCreated>(c).Message.Type))
        );
    }

    [Fact]
    public void CreateThread_FromAnOlderMessage_PublishesTheEditOfTheMessageBeforeTheSystemMessage()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var origin = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "a")).Value;
        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "b")).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, MessageId: origin.Id));

        Assert.Equal(origin.Id, thread.Id);
        Assert.Collection(
            Drain(subscription),
            c => Assert.IsType<ThreadCreated>(c),
            c => Assert.IsType<ThreadMembersUpdated>(c),
            c => Assert.Equal((origin.Id, thread.Id), (Assert.IsType<MessageEdited>(c).Message.Id, thread.Id)),
            c => Assert.Equal(18, Assert.IsType<MessageCreated>(c).Message.Type)
        );
    }

    [Fact]
    public void CreatePost_PublishesTheThreadItsMemberThenTheFirstMessage()
    {
        var state = NewState();
        var (guild, _, user) = Seed(state);
        var forum = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildForum, "forum"))
            .Value;
        using var subscription = state.SubscribeGateway();

        var post = state.CreatePost(StateCaller.Fixture, NewPost(forum.Id, user.Id)).Value;

        Assert.Collection(
            Drain(subscription),
            c => Assert.Equal(post.Thread, Assert.IsType<ThreadCreated>(c).Thread),
            c => Assert.True(Assert.IsType<ThreadMembersUpdated>(c).IsCreation),
            c => Assert.Equal((post.Thread.Id, post.Thread.Id), (Assert.IsType<MessageCreated>(c).Message.Id, post.Message.ChannelId))
        );
        Assert.Equal(post.Thread.Id, state.FindChannel(forum.Id)!.LastMessageId);
    }

    [Fact]
    public void CreatePost_WhenAnIdCannotBeAllocated_LeavesNothingBehind()
    {
        var next = 1000UL;
        var fail = false;
        var state = NewState(
            ids: new ScriptedGenerator(at => fail ? throw new InvalidOperationException("no more IDs") : IdAt(at, next++))
        );
        var (guild, _, user) = Seed(state);
        var forum = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildForum, "forum"))
            .Value;
        using var subscription = state.SubscribeGateway();
        var input = NewPost(forum.Id, user.Id);
        input = input with
        {
            // The ID of the thread is given: the generator fails on the attachment of the message.
            Thread = input.Thread with
            {
                Id = IdAt(Start, 999),
            },
            Message = input.Message with { Attachments = [new NewAttachment("a.txt", 1, "text/plain", null, null)] },
        };
        fail = true;

        Assert.Throws<InvalidOperationException>(() => state.CreatePost(StateCaller.Fixture, input));

        Assert.Empty(Drain(subscription));
        Assert.Null(state.FindChannel(IdAt(Start, 999)));
        Assert.Null(state.FindChannel(forum.Id)!.LastMessageId);
    }

    [Fact]
    public void ForumTags_WhenAnIdCannotBeAllocated_WritesNothing()
    {
        var next = 1000UL;
        var fail = false;
        var state = NewState(
            ids: new ScriptedGenerator(at => fail ? throw new InvalidOperationException("no more IDs") : IdAt(at, next++))
        );
        var (guild, _, _) = Seed(state);
        var forum = state
            .CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildForum, "forum"))
            .Value;
        using var subscription = state.SubscribeGateway();
        fail = true;
        var tags = new EquatableArray<ForumTagInput>([new ForumTagInput("bug")]);

        Assert.Throws<InvalidOperationException>(() =>
            state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(forum.Id, Name: "renamed", AvailableTags: tags))
        );
        Assert.Throws<InvalidOperationException>(() =>
            state.CreateGuildChannel(
                StateCaller.Fixture,
                new CreateGuildChannelInput(guild.Id, ChannelKind.GuildForum, "second", Id: IdAt(Start, 999), AvailableTags: tags)
            )
        );

        Assert.Empty(Drain(subscription));
        Assert.Equal("forum", state.FindChannel(forum.Id)!.Name);
        Assert.Null(state.FindChannel(IdAt(Start, 999)));
    }

    private static CreatePostInput NewPost(ulong forumId, ulong authorId) =>
        new(new CreateThreadInput(forumId, "title", authorId), new CreateMessageInput(forumId, authorId, "body"));

    [Fact]
    public void CreateThread_PrivateThread_PublishesNoMessage()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        Create(state, new CreateThreadInput(channel.Id, "topic", user.Id));

        Assert.Collection(Drain(subscription), c => Assert.IsType<ThreadCreated>(c), c => Assert.IsType<ThreadMembersUpdated>(c));
    }

    [Fact]
    public void DeleteChannel_Thread_PublishesThreadDeletedAlone()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, Public: true));
        using var subscription = state.SubscribeGateway();

        state.DeleteChannel(StateCaller.Fixture, thread.Id).ValueOrThrow();

        Assert.Equal(thread.Id, Assert.IsType<ThreadDeleted>(Assert.Single(Drain(subscription))).Thread.Id);
        Assert.Null(state.FindChannel(thread.Id));
    }

    [Fact]
    public void DeleteChannel_ParentOfAThread_PublishesNothingForTheThread()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, Public: true));
        using var subscription = state.SubscribeGateway();

        state.DeleteChannel(StateCaller.Fixture, channel.Id).ValueOrThrow();

        Assert.IsType<ChannelDeleted>(Assert.Single(Drain(subscription)));
        Assert.Null(state.FindChannel(thread.Id));
        Assert.DoesNotContain(state.TakeProjection().Channels, c => c.Id == thread.Id);
    }

    [Fact]
    public void CreateThread_Refused_WritesNothing()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        var unknownOwner = state.CreateThread(StateCaller.Fixture, new CreateThreadInput(channel.Id, "t", 999, Public: true));
        var unknownMessage = state.CreateThread(StateCaller.Fixture, new CreateThreadInput(channel.Id, "t", user.Id, MessageId: 999));

        Assert.Equal(StateFailureKind.UnknownUser, unknownOwner.Failure.Kind);
        Assert.Equal(StateFailureKind.UnknownMessage, unknownMessage.Failure.Kind);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void CreateThread_FromAnOlderMessage_GeneratorFails_LeavesTheMessageWithoutThread()
    {
        var ids = new DefaultSnowflakeGenerator();
        var failing = false;
        var state = NewState(ids: new ScriptedGenerator(now => failing ? throw new InvalidOperationException("no more") : ids.Next(now)));
        var (_, channel, user) = Seed(state);
        var origin = state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "a")).Value;
        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, user.Id, "b")).ValueOrThrow();
        using var subscription = state.SubscribeGateway();
        var input = new CreateThreadInput(channel.Id, "topic", user.Id, MessageId: origin.Id);
        failing = true;

        Assert.Throws<InvalidOperationException>(() => Create(state, input));

        Assert.Empty(Drain(subscription));
        Assert.Null(state.FindChannel(origin.Id));
        failing = false;
        Assert.Equal(origin.Id, Create(state, input).Id);
    }

    [Fact]
    public void ThreadMemberWrites_PublishWhoCameAndWhoLeftBeforeTheSystemMessage()
    {
        var state = NewState();
        var (_, thread, _, bob) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();

        state.JoinThread(StateCaller.Fixture, thread, bob).ValueOrThrow();
        state.LeaveThread(StateCaller.Fixture, thread, bob).ValueOrThrow();
        state.AddThreadMember(StateCaller.Fixture, thread, bob).ValueOrThrow();
        state.RemoveThreadMember(StateCaller.Fixture, thread, bob).ValueOrThrow();

        Assert.Collection(
            Drain(subscription),
            c => AssertCame(c, bob),
            c => AssertLeft(c, bob),
            c => AssertCame(c, bob),
            c => Assert.Equal(1, Assert.IsType<MessageCreated>(c).Message.Type),
            c => AssertLeft(c, bob),
            c => Assert.Equal(2, Assert.IsType<MessageCreated>(c).Message.Type)
        );
    }

    [Fact]
    public void CreateMessage_ByAUserOutsideTheThread_PublishesTheirArrivalBeforeTheMessage()
    {
        var state = NewState();
        var (_, thread, _, bob) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(thread, bob, "a")).ValueOrThrow();

        Assert.Collection(Drain(subscription), c => AssertCame(c, bob), c => Assert.IsType<MessageCreated>(c));
    }

    [Fact]
    public void ThreadMemberWrites_WithoutEffect_PublishNothing()
    {
        var state = NewState();
        var (_, thread, owner, bob) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();

        Assert.False(state.JoinThread(StateCaller.Fixture, thread, owner).Value);
        Assert.False(state.AddThreadMember(StateCaller.Fixture, thread, owner).Value);
        Assert.False(state.LeaveThread(StateCaller.Fixture, thread, bob).Value);
        Assert.False(state.RemoveThreadMember(StateCaller.Fixture, thread, bob).Value);
        Assert.False(state.RemoveThreadMember(StateCaller.Fixture, thread, 999).Value);

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void CreateMessage_DeduplicatedByItsNonce_BringsNobodyIn()
    {
        var state = NewState();
        var (_, thread, _, bob) = SeedMembers(state);
        var input = new CreateMessageInput(thread, bob, "a", Nonce: "n", EnforceNonce: true);
        state.CreateMessage(StateCaller.Fixture, input).ValueOrThrow();
        state.LeaveThread(StateCaller.Fixture, thread, bob).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, input).ValueOrThrow();

        Assert.Empty(Drain(subscription));
        Assert.False(state.GetThreadMember(StateCaller.Fixture, thread, bob).IsSuccess);
    }

    [Fact]
    public void RemoveGuildMember_InAThread_LeavesItWithoutAThreadFact()
    {
        var state = NewState();
        var (guild, thread, _, bob) = SeedMembers(state);
        state.JoinThread(StateCaller.Fixture, thread, bob).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        state.RemoveGuildMember(StateCaller.Fixture, guild, bob).ValueOrThrow();

        Assert.IsType<MemberRemoved>(Assert.Single(Drain(subscription)));
        Assert.Equal(StateFailureKind.UnknownMember, state.GetThreadMember(StateCaller.Fixture, thread, bob).Failure.Kind);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("message")]
    public void ThreadMemberWrites_GeneratorFails_WriteNothing(string gesture)
    {
        var ids = new DefaultSnowflakeGenerator();
        var failing = false;
        var state = NewState(ids: new ScriptedGenerator(now => failing ? throw new InvalidOperationException("no more") : ids.Next(now)));
        var (_, thread, _, bob) = SeedMembers(state);
        var wasMember = gesture == "remove";
        if (wasMember)
        {
            state.JoinThread(StateCaller.Fixture, thread, bob).ValueOrThrow();
        }

        using var subscription = state.SubscribeGateway();
        failing = true;

        Assert.Throws<InvalidOperationException>(() =>
        {
            _ = gesture switch
            {
                "add" => state.AddThreadMember(StateCaller.Fixture, thread, bob).IsSuccess,
                "remove" => state.RemoveThreadMember(StateCaller.Fixture, thread, bob).IsSuccess,
                _ => state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(thread, bob, "a")).IsSuccess,
            };
        });

        Assert.Empty(Drain(subscription));
        Assert.Equal(wasMember, state.GetThreadMember(StateCaller.Fixture, thread, bob).IsSuccess);
    }

    [Fact]
    public void DueThread_IsArchivedByTheNextThreadOperation_WithItsFactBeforeThoseOfTheOperation()
    {
        var clock = new SettableTimeProvider(Start);
        var state = NewState(clock);
        var (_, thread, owner, _) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();
        clock.Now = Start.AddDays(2);

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(thread, owner, "back")).ValueOrThrow();

        Assert.Collection(
            Drain(subscription),
            c => AssertArchival(c, archived: true, unarchived: false),
            c => AssertArchival(c, archived: false, unarchived: true),
            c => Assert.IsType<MessageCreated>(c)
        );
    }

    [Fact]
    public void CreateMessage_ByAUserOutsideAnArchivedThread_ReopensItBeforeTheirArrival()
    {
        var state = NewState();
        var (_, thread, _, bob) = SeedMembers(state);
        state.SetThreadArchival(thread, archived: true, locked: false).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(thread, bob, "a")).ValueOrThrow();

        Assert.Collection(
            Drain(subscription),
            c => AssertArchival(c, archived: false, unarchived: true),
            c => AssertCame(c, bob),
            c => Assert.IsType<MessageCreated>(c)
        );
    }

    [Fact]
    public void SetThreadArchival_WithoutEffect_PublishesNothing()
    {
        var state = NewState();
        var (_, thread, _, _) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();

        Assert.False(state.SetThreadArchival(thread, archived: false, locked: false).Value);

        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void UpdateThread_Rename_PublishesTheUpdateBeforeTheSystemMessage()
    {
        var state = NewState();
        var (_, thread, _, _) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();

        state.UpdateThread(StateCaller.Fixture, new UpdateThreadInput(thread, Name: "renamed")).ValueOrThrow();

        Assert.Collection(
            Drain(subscription),
            c => Assert.Equal("renamed", Assert.IsType<ThreadUpdated>(c).Thread.Name),
            c => Assert.Equal(4, Assert.IsType<MessageCreated>(c).Message.Type)
        );
    }

    [Fact]
    public void UpdateThread_Rename_GeneratorFails_WritesNothing()
    {
        var ids = new DefaultSnowflakeGenerator();
        var failing = false;
        var state = NewState(ids: new ScriptedGenerator(now => failing ? throw new InvalidOperationException("no more") : ids.Next(now)));
        var (_, thread, _, _) = SeedMembers(state);
        using var subscription = state.SubscribeGateway();
        failing = true;

        Assert.Throws<InvalidOperationException>(() =>
            state.UpdateThread(StateCaller.Fixture, new UpdateThreadInput(thread, Name: "renamed", Archived: true))
        );

        Assert.Empty(Drain(subscription));
        var read = state.FindChannel(thread)!;
        Assert.Equal("topic", read.Name);
        Assert.False(read.Thread!.Archived);
    }

    [Fact]
    public void CreateThread_ArchivedAndLocked_PublishesTheCreationThenTheUpdate()
    {
        var state = NewState();
        var (_, channel, user) = Seed(state);
        using var subscription = state.SubscribeGateway();

        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", user.Id, Public: true, Archived: true, Locked: true));

        Assert.True(thread.Thread!.Archived);
        Assert.True(thread.Thread.Locked);
        Assert.Collection(
            Drain(subscription),
            c => Assert.IsType<ThreadCreated>(c),
            c => Assert.IsType<ThreadMembersUpdated>(c),
            c => Assert.IsType<MessageCreated>(c),
            c => Assert.Equal(thread, Assert.IsType<ThreadUpdated>(c).Thread)
        );
    }

    [Fact]
    public void ProjectGuild_CarriesTheActiveThreadsByAscendingId()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bot)).ValueOrThrow();
        var first = Create(state, new CreateThreadInput(channel.Id, "first", user.Id, Public: true));
        Create(state, new CreateThreadInput(channel.Id, "archived", user.Id, Public: true, Archived: true));
        var second = Create(state, new CreateThreadInput(channel.Id, "second", user.Id));
        state.JoinThread(StateCaller.Fixture, second.Id, bot).ValueOrThrow();

        var projection = Assert.Single(state.TakeProjection().BotGuilds);

        Assert.Equal([first.Id, second.Id], projection.Threads.Select(thread => thread.Id));
        Assert.Null(projection.Threads[0].Thread!.BotMember);
        Assert.Equal(bot, projection.Threads[1].Thread!.BotMember!.UserId);
    }

    [Fact]
    public void ProjectGuild_LeavesOutThePrivateThreadsTheBotIsNotIn()
    {
        var state = NewState();
        var (guild, channel, user) = Seed(state);
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bot)).ValueOrThrow();
        var seen = Create(state, new CreateThreadInput(channel.Id, "public", user.Id, Public: true));
        Create(state, new CreateThreadInput(channel.Id, "private", user.Id));

        var projection = Assert.Single(state.TakeProjection().BotGuilds);

        Assert.Equal(seen.Id, Assert.Single(projection.Threads).Id);
    }

    [Theory]
    [InlineData("parent message")]
    [InlineData("created thread")]
    [InlineData("interaction")]
    public void DueThread_IsArchivedByAnOperationElsewhereInItsGuild_BeforeTheFactsOfThatOperation(string operation)
    {
        var clock = new SettableTimeProvider(Start);
        var state = NewState(clock);
        var (_, thread, owner, bob) = SeedMembers(state);
        var parent = state.FindChannel(thread)!.ParentId!.Value;
        using var subscription = state.SubscribeGateway();
        clock.Now = Start.AddDays(2);

        switch (operation)
        {
            case "parent message":
                state.CreateMessage(StateCaller.Fixture, new CreateMessageInput(parent, owner, "a")).ValueOrThrow();
                break;
            case "created thread":
                Create(state, new CreateThreadInput(parent, "next", owner, Public: true, Archived: true));
                break;
            default:
                state.CreateSlashCommandInteraction(
                    new CreateSlashCommandInput("ping", null, null, bob, parent, "en-US", [], InteractionDelivery.Direct)
                );
                break;
        }

        var changes = Drain(subscription);
        AssertArchival(changes[0], archived: true, unarchived: false);
        Assert.Equal(thread, ((ThreadUpdated)changes[0]).Thread.Id);
        Assert.True(changes.Count > 1);
        Assert.DoesNotContain(changes.Skip(1), c => c is ThreadUpdated update && update.Thread.Id == thread);
    }

    [Theory]
    [InlineData("projection")]
    [InlineData("subscription")]
    [InlineData("interaction guild")]
    public void Projection_WithADueThread_ArchivesItAndLeavesItOut(string projection)
    {
        var clock = new SettableTimeProvider(Start);
        var state = NewState(clock);
        var (guild, thread, _, _) = SeedMembers(state);
        using var before = projection == "subscription" ? null : state.SubscribeGateway();
        clock.Now = Start.AddDays(2);

        using var after = projection == "subscription" ? state.SubscribeGateway() : null;
        var projected = projection switch
        {
            "projection" => Assert.Single(state.TakeProjection().BotGuilds),
            "subscription" => Assert.Single(after!.Initial.BotGuilds),
            _ => state.ProjectInteractionGuild(guild)!,
        };

        Assert.Empty(projected.Threads);
        Assert.True(state.FindChannel(thread)!.Thread!.Archived);
        if (after is null)
        {
            AssertArchival(Assert.Single(Drain(before!)), archived: true, unarchived: false);
        }
        else
        {
            // The new session is not told of an archival its projection already shows.
            Assert.Empty(Drain(after));
        }
    }

    [Fact]
    public void AddMember_OfTheBot_ArchivesTheDueThreadsBeforeTheGuildIsItsOwn()
    {
        var clock = new SettableTimeProvider(Start);
        var state = NewState(clock);
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var (guild, channel, owner) = Seed(state);
        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", owner.Id, Public: true)).Id;
        using var subscription = state.SubscribeGateway();
        clock.Now = Start.AddDays(2);

        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bot)).ValueOrThrow();

        Assert.True(state.FindChannel(thread)!.Thread!.Archived);
        var changes = Drain(subscription);
        var added = changes.FindIndex(c => c is MemberAdded);
        Assert.DoesNotContain(changes.Skip(added), c => c is ThreadUpdated);
        Assert.Empty(Assert.Single(changes.OfType<BotJoinedGuild>()).Guild.Threads);
    }

    [Fact]
    public void CreateMessage_DeduplicatedByItsNonce_DoesNotReopenAnArchivedThread()
    {
        var state = NewState();
        var (_, thread, owner, _) = SeedMembers(state);
        var input = new CreateMessageInput(thread, owner, "a", Nonce: "n", EnforceNonce: true);
        var first = state.CreateMessage(StateCaller.Fixture, input).Value;
        state.SetThreadArchival(thread, archived: true, locked: false).ValueOrThrow();
        using var subscription = state.SubscribeGateway();

        var again = state.CreateMessage(StateCaller.Fixture, input).Value;

        Assert.Equal(first.Id, again.Id);
        Assert.Empty(Drain(subscription));
        Assert.True(state.FindChannel(thread)!.Thread!.Archived);
    }

    private static void AssertArchival(StateChange change, bool archived, bool unarchived)
    {
        var update = Assert.IsType<ThreadUpdated>(change);
        Assert.Equal((archived, unarchived), (update.Thread.Thread!.Archived, update.Unarchived));
    }

    private static void AssertCame(StateChange change, ulong userId)
    {
        var members = Assert.IsType<ThreadMembersUpdated>(change);
        Assert.False(members.IsCreation);
        Assert.Equal(userId, Assert.Single(members.Added).Thread.UserId);
        Assert.Empty(members.RemovedIds);
    }

    private static void AssertLeft(StateChange change, ulong userId)
    {
        var members = Assert.IsType<ThreadMembersUpdated>(change);
        Assert.False(members.IsCreation);
        Assert.Empty(members.Added);
        Assert.Equal(userId, Assert.Single(members.RemovedIds));
    }

    // A public thread of its owner, with the bot and another user in the guild but not in the thread.
    private static (ulong Guild, ulong Thread, ulong Owner, ulong Other) SeedMembers(FakeDiscordState state)
    {
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var (guild, channel, owner) = Seed(state);
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bot)).ValueOrThrow();
        var bob = state.CreateUser(new CreateUserInput("bob")).Id;
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, bob)).ValueOrThrow();
        var thread = Create(state, new CreateThreadInput(channel.Id, "topic", owner.Id, Public: true));
        return (guild.Id, thread.Id, owner.Id, bob);
    }

    private static ChannelSnapshot Create(FakeDiscordState state, CreateThreadInput input) =>
        state.CreateThread(StateCaller.Fixture, input).Value;
}
