using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The guild operations of M1-REST-06 (update, reads, channel placement) and the channel-name bounds of M1-DEBT-06, below the REST layer.</summary>
public sealed class GuildStateTests
{
    // The bot administrates the guild through @everyone: no managed role of its own, and nothing is refused to it (ADR 0019).
    private static (FakeDiscordState State, GuildSnapshot Guild, ulong BotId) NewGuildWithBot()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("g", WithBot: true)).Value.Guild;
        var everyone = new UpdateRoleInput(guild.Id, guild.Id, Permissions: (ulong)global::NetCord.Permissions.Administrator);
        state.UpdateGuildRole(StateCaller.Fixture, everyone).ValueOrThrow();
        return (state, guild, bot);
    }

    private static ChannelSnapshot Channel(FakeDiscordState state, ulong guildId, ChannelKind kind, string name, ulong? parentId = null) =>
        state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guildId, kind, name, ParentId: parentId)).Value;

    [Theory]
    [InlineData("")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789x")]
    [Parity("50035")]
    public void CreateGuildChannel_NameOutsideOneToHundred_IsRefusedAndAllocatesNoId(string name)
    {
        var generator = new ScriptedGenerator(timestamp => IdAt(timestamp, 1));
        var state = NewState(ids: generator);
        var guild = state.CreateGuild(new CreateGuildInput("g", Id: 1000)).Value.Guild;
        var calls = generator.Calls;

        var result = state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, name));

        Assert.Equal(StateFailureKind.InvalidChannelName, result.Failure.Kind);
        Assert.Equal(calls, generator.Calls);
        Assert.Empty(state.ListGuildChannels(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    public void CreateGuildChannel_NameOfExactlyOneAndHundredCodePoints_IsAccepted()
    {
        var (state, guild, _) = NewGuildWithBot();

        var one = Channel(state, guild.Id, ChannelKind.GuildText, "a");
        var emojis = string.Concat(Enumerable.Repeat("😀", 100)); // 100 code points, 200 UTF-16 units
        var hundred = Channel(state, guild.Id, ChannelKind.GuildText, emojis);

        Assert.Equal(["a", emojis], new[] { one.Name, hundred.Name });
    }

    [Fact]
    public void CreateGuildChannel_RefusalOrder_IsTypeThenParentThenNameThenTopicThenVoiceBounds()
    {
        var (state, guild, _) = NewGuildWithBot();

        // Everything wrong at once: the type is judged first, then the parent, then the name, then the topic.
        var type = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, (ChannelKind)14, "", ParentId: 424242, Topic: new string('t', 5000))
        );
        var parent = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "", ParentId: 424242, Topic: new string('t', 5000))
        );
        var name = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "", Topic: new string('t', 5000))
        );
        var topic = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "x", Topic: new string('t', 5000))
        );
        var bitrate = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildVoice, "v", Voice: new VoiceSettings(96001, 100, null, null))
        );
        var userLimit = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildStageVoice, "s", Voice: new VoiceSettings(64000, 10001, null, null))
        );

        Assert.Equal(
            [
                StateFailureKind.CannotExecuteOnChannelType,
                StateFailureKind.InvalidChannelParent,
                StateFailureKind.InvalidChannelName,
                StateFailureKind.InvalidChannelTopic,
                StateFailureKind.ChannelBitrateTooHigh,
                StateFailureKind.InvalidChannelUserLimit,
            ],
            new[]
            {
                type.Failure.Kind,
                parent.Failure.Kind,
                name.Failure.Kind,
                topic.Failure.Kind,
                bitrate.Failure.Kind,
                userLimit.Failure.Kind,
            }
        );
        Assert.Equal(10000, userLimit.Failure.Limit);
        Assert.Empty(state.ListGuildChannels(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    public void CreateGuildChannel_TopicOfAForumAndOfAChannelWithoutTopic_FollowTheTypeTraits()
    {
        var (state, guild, _) = NewGuildWithBot();

        var forum = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildForum, "f", Topic: new string('t', 4096))
        );
        var voice = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildVoice, "v", Topic: new string('t', 5000))
        );
        var text = state.CreateGuildChannel(
            StateCaller.Fixture,
            new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "t", Topic: new string('t', 1025))
        );

        Assert.True(forum.IsSuccess);
        Assert.True(voice.IsSuccess); // a topic on a voice channel is ignored, not judged
        Assert.Null(voice.Value.Topic);
        Assert.Equal(StateFailureKind.InvalidChannelTopic, text.Failure.Kind);
    }

    [Fact]
    public void CreateGuildChannel_ThreadDefaults_AreStoredOnTheFamiliesThatHaveThem()
    {
        var (state, guild, _) = NewGuildWithBot();

        var text = state
            .CreateGuildChannel(
                StateCaller.Fixture,
                new CreateGuildChannelInput(
                    guild.Id,
                    ChannelKind.GuildText,
                    "t",
                    DefaultAutoArchiveDuration: 60,
                    DefaultThreadRateLimitPerUser: 9
                )
            )
            .Value;
        var voice = state
            .CreateGuildChannel(
                StateCaller.Fixture,
                new CreateGuildChannelInput(
                    guild.Id,
                    ChannelKind.GuildVoice,
                    "v",
                    DefaultAutoArchiveDuration: 60,
                    DefaultThreadRateLimitPerUser: 9
                )
            )
            .Value;

        Assert.Equal((60, 9), (text.DefaultAutoArchiveDuration, text.DefaultThreadRateLimitPerUser));
        Assert.Equal((null, null), (voice.DefaultAutoArchiveDuration, voice.DefaultThreadRateLimitPerUser));
    }

    [Fact]
    public void UpdateChannel_NameOfMoreThanHundredCodePoints_IsRefused()
    {
        var (state, guild, _) = NewGuildWithBot();
        var channel = Channel(state, guild.Id, ChannelKind.GuildText, "general");

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(channel.Id, Name: new string('n', 101)));

        Assert.Equal(StateFailureKind.InvalidChannelName, result.Failure.Kind);
        Assert.Equal("general", state.FindChannel(channel.Id)!.Name);
    }

    [Fact]
    public void GetGuildDetails_Guild_CarriesRolesAndMemberCount()
    {
        var (state, guild, bot) = NewGuildWithBot();
        var alice = state.CreateUser(new CreateUserInput("alice"));
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice.Id)).ValueOrThrow();
        var role = state.CreateRole(StateCaller.Fixture, new CreateRoleInput(guild.Id, "mods")).Value;

        var details = state.GetGuildDetails(StateCaller.Bot, guild.Id).Value;

        Assert.Equal(3, details.MemberCount); // the bot, the owner and alice
        Assert.Equal([guild.Id, role.Id], details.Roles.Select(r => r.Id));
        Assert.Equal(guild.Id, details.Guild.Id);
        Assert.NotEqual(0UL, bot);
    }

    [Fact]
    public void OwnerId_EveryProjectionOfAGuild_ReportsTheStoredOwnerWhoIsAMember()
    {
        var (state, guild, bot) = NewGuildWithBot();
        var alice = state.CreateUser(new CreateUserInput("alice"));
        var owned = state.CreateGuild(new CreateGuildInput("owned", OwnerId: alice.Id)).Value.Guild;
        using var subscription = state.SubscribeGateway();

        var update = state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, Name: "renamed")).Value.Guild;

        Assert.NotEqual(bot, guild.OwnerId); // the default owner is a synthetic user, not the bot
        Assert.NotEqual(0UL, guild.OwnerId);
        Assert.Equal(guild.OwnerId, state.FindGuild(guild.Id)!.OwnerId);
        Assert.Equal(guild.OwnerId, state.GetGuild(StateCaller.Bot, guild.Id).Value.OwnerId);
        Assert.Equal(guild.OwnerId, update.OwnerId);
        Assert.Equal(guild.OwnerId, Assert.IsType<GuildUpdated>(Assert.Single(Drain(subscription))).Guild.OwnerId);
        Assert.Equal(guild.OwnerId, state.TakeProjection().Guilds.Single(g => g.Id == guild.Id).OwnerId);
        Assert.Equal(alice.Id, owned.OwnerId);
        Assert.NotNull(state.FindMember(guild.Id, guild.OwnerId));
        Assert.NotNull(state.FindMember(owned.Id, alice.Id));
    }

    [Fact]
    public void CreateGuild_NoOwner_CreatesTheOwnerAfterTheGuildAndPublishesTheUserFirst()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        using var subscription = state.SubscribeGateway();

        var creation = state.CreateGuild(new CreateGuildInput("g")).Value;

        var owner = state.FindUser(creation.Guild.OwnerId)!;
        Assert.Equal("owner", owner.Username);
        Assert.False(owner.IsBot);
        Assert.True(creation.Guild.OwnerId > creation.Guild.Id);
        Assert.Equal(creation.OwnerMember, state.FindMember(creation.Guild.Id, owner.Id));
        Assert.Null(creation.BotMember);
        var facts = Drain(subscription);
        Assert.Equal(owner, Assert.IsType<UserCreated>(facts[0]).User);
        Assert.Equal(creation.OwnerMember, Assert.IsType<GuildCreated>(facts[1]).OwnerMember);
        Assert.Equal(2, facts.Count);
    }

    [Fact]
    public void CreateGuild_WithOwnerId_AllocatesNothingForTheOwnerAndTheOwnerJoins()
    {
        var counter = 0UL;
        var ids = new ScriptedGenerator(timestamp => IdAt(timestamp, ++counter));
        var state = NewState(ids: ids);
        state.CreateBotIdentity(new CreateBotIdentityInput("bot", Id: 1));
        var alice = state.CreateUser(new CreateUserInput("alice", Id: 2));
        var calls = ids.Calls;

        var creation = state.CreateGuild(new CreateGuildInput("g", OwnerId: alice.Id)).Value;

        Assert.Equal(calls + 1, ids.Calls);
        Assert.Equal(alice.Id, creation.Guild.OwnerId);
        Assert.Equal((creation.Guild.Id, alice.Id), (creation.OwnerMember.GuildId, creation.OwnerMember.UserId));
    }

    [Fact]
    public void CreateGuild_OwnerIdAllocatedEqualToTheExplicitGuildId_ThrowsAndCreatesNothing()
    {
        var ids = new ScriptedGenerator(timestamp => IdAt(timestamp, 5));
        var state = NewState(ids: ids);
        using var subscription = state.SubscribeGateway();

        var exception = Assert.Throws<InvalidOperationException>(() => state.CreateGuild(new CreateGuildInput("g", Id: IdAt(Start, 5))));

        Assert.Contains("collides with the guild's explicit ID", exception.Message, StringComparison.Ordinal);
        Assert.Empty(Drain(subscription));
        var projection = state.TakeProjection();
        Assert.Empty(projection.Guilds);
        Assert.Empty(projection.Users);
    }

    [Fact]
    public void CreateGuild_DefaultGenerator_AllocatesTheOwnerRightAfterTheGuildAndTheNextIdAfterTheOwner()
    {
        var state = NewState();

        var guild = state.CreateGuild(new CreateGuildInput("g")).Value.Guild;
        var next = state.CreateUser(new CreateUserInput("alice")).Id;

        Assert.Equal(guild.Id + 1, guild.OwnerId);
        Assert.Equal(guild.OwnerId + 1, next);
    }

    [Fact]
    public void CreateGuild_UnknownOwner_FailsBeforeAnyAllocation()
    {
        var ids = new ScriptedGenerator(timestamp => IdAt(timestamp, 1));
        var state = NewState(ids: ids);
        using var subscription = state.SubscribeGateway();

        var result = state.CreateGuild(new CreateGuildInput("g", OwnerId: 999));

        Assert.Equal(new StateFailure(StateFailureKind.UnknownUser, 999), result.Failure);
        Assert.Equal(0, ids.Calls);
        Assert.Empty(Drain(subscription));
        Assert.Empty(state.TakeProjection().Guilds);
    }

    [Fact]
    public void CreateGuild_BotOwnerWithBot_HasASingleMembership()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;

        var creation = state.CreateGuild(new CreateGuildInput("g", OwnerId: bot, WithBot: true)).Value;

        Assert.Equal(bot, creation.Guild.OwnerId);
        Assert.Equal(creation.BotMember, creation.OwnerMember);
        Assert.Equal([bot], state.ListGuildMembers(StateCaller.Fixture, creation.Guild.Id).Value.Select(m => m.UserId));
    }

    [Fact]
    public void CreateGuild_BotOwnerWithoutBot_ThrowsBeforeAnyCommit()
    {
        var state = NewState();
        var bot = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;

        Assert.Throws<ArgumentException>(() => state.CreateGuild(new CreateGuildInput("g", OwnerId: bot)));

        Assert.Empty(state.TakeProjection().Guilds);
    }

    [Fact]
    [Parity("10004")]
    public void GetGuildDetails_UnknownGuildAndGuildWithoutTheBot_AreBothUnknownForTheBotButReadableByTheFixture()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var elsewhere = state.CreateGuild(new CreateGuildInput("elsewhere")).Value.Guild;

        Assert.Equal(StateFailureKind.UnknownGuild, state.GetGuildDetails(StateCaller.Bot, 999).Failure.Kind);
        Assert.Equal(StateFailureKind.UnknownGuild, state.GetGuildDetails(StateCaller.Bot, elsewhere.Id).Failure.Kind);
        Assert.True(state.GetGuildDetails(StateCaller.Fixture, elsewhere.Id).IsSuccess);
    }

    [Fact]
    public void UpdateGuild_SameValues_CommitsAndPublishesNothing()
    {
        var (state, guild, _) = NewGuildWithBot();
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateGuild(
            StateCaller.Bot,
            new UpdateGuildInput(guild.Id, Name: "g", AfkTimeout: GuildSettings.DefaultAfkTimeout, VerificationLevel: 0)
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void UpdateGuild_ChannelSettingOfTheRightType_IsStoredAndAnInvalidOneRefusesTheWholeUpdate()
    {
        var (state, guild, _) = NewGuildWithBot();
        var voice = Channel(state, guild.Id, ChannelKind.GuildVoice, "afk");
        var news = Channel(state, guild.Id, ChannelKind.GuildAnnouncement, "news");
        var category = Channel(state, guild.Id, ChannelKind.GuildCategory, "cat");
        var forum = Channel(state, guild.Id, ChannelKind.GuildForum, "forum");
        var stage = Channel(state, guild.Id, ChannelKind.GuildStageVoice, "stage");

        var accepted = state.UpdateGuild(
            StateCaller.Bot,
            new UpdateGuildInput(guild.Id, AfkChannel: Change<ulong?>.To(voice.Id), SystemChannel: Change<ulong?>.To(news.Id))
        );
        var categoryAsSystem = state.UpdateGuild(
            StateCaller.Bot,
            new UpdateGuildInput(guild.Id, Name: "renamed", SystemChannel: Change<ulong?>.To(category.Id))
        );
        var forumAsRules = state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, RulesChannel: Change<ulong?>.To(forum.Id)));
        var stageAsAfk = state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, AfkChannel: Change<ulong?>.To(stage.Id)));

        Assert.Equal((voice.Id, news.Id), (accepted.Value.Guild.Settings.AfkChannelId, accepted.Value.Guild.Settings.SystemChannelId));
        Assert.Equal(("system_channel_id", category.Id), (categoryAsSystem.Failure.Field, categoryAsSystem.Failure.ResourceId));
        Assert.Equal("rules_channel_id", forumAsRules.Failure.Field);
        Assert.Equal("afk_channel_id", stageAsAfk.Failure.Field);
        Assert.Equal("g", state.FindGuild(guild.Id)!.Name);
    }

    [Fact]
    public void UpdateGuild_NullChannelSetting_ClearsItAndPublishesOneGuildUpdated()
    {
        var (state, guild, _) = NewGuildWithBot();
        var system = Channel(state, guild.Id, ChannelKind.GuildText, "system");
        state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, SystemChannel: Change<ulong?>.To(system.Id)));
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(guild.Id, SystemChannel: Change<ulong?>.To(null)));

        Assert.Null(result.Value.Guild.Settings.SystemChannelId);
        Assert.IsType<GuildUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public void UpdateGuild_GuildWithoutTheBot_IsHiddenForTheBotAndNothingChanges()
    {
        var state = NewState();
        state.CreateBotIdentity(new CreateBotIdentityInput("bot"));
        var elsewhere = state.CreateGuild(new CreateGuildInput("elsewhere")).Value.Guild;

        var result = state.UpdateGuild(StateCaller.Bot, new UpdateGuildInput(elsewhere.Id, Name: "hijacked"));

        Assert.Equal(StateFailureKind.UnknownGuild, result.Failure.Kind);
        Assert.Equal("elsewhere", state.FindGuild(elsewhere.Id)!.Name);
    }

    [Fact]
    public void DeleteChannel_ChannelThatSeveralSettingsPointTo_ClearsAllInTheSameCommit()
    {
        var (state, guild, _) = NewGuildWithBot();
        var shared = Channel(state, guild.Id, ChannelKind.GuildText, "shared");
        var other = Channel(state, guild.Id, ChannelKind.GuildText, "other");
        state.UpdateGuild(
            StateCaller.Bot,
            new UpdateGuildInput(
                guild.Id,
                SystemChannel: Change<ulong?>.To(shared.Id),
                RulesChannel: Change<ulong?>.To(shared.Id),
                PublicUpdatesChannel: Change<ulong?>.To(other.Id)
            )
        );
        using var subscription = state.SubscribeGateway();

        state.DeleteChannel(StateCaller.Bot, shared.Id).ValueOrThrow();

        var settings = state.FindGuild(guild.Id)!.Settings;
        Assert.Equal((null, null, other.Id), (settings.SystemChannelId, settings.RulesChannelId, settings.PublicUpdatesChannelId));
        // Observed (UR-016): GUILD_UPDATE, already without the reference, comes before CHANNEL_DELETE.
        Assert.Equal([typeof(GuildUpdated), typeof(ChannelDeleted)], Drain(subscription).Select(change => change.GetType()));
    }

    [Fact]
    public void UpdateChannelPositions_EveryEntryCarryingAParentCounts()
    {
        var (state, guild, _) = NewGuildWithBot();
        var lobby = Channel(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var archive = Channel(state, guild.Id, ChannelKind.GuildCategory, "archive");
        var inside = Channel(state, guild.Id, ChannelKind.GuildText, "inside", lobby.Id);
        var other = Channel(state, guild.Id, ChannelKind.GuildText, "other");

        // Observed (UR-009): the same channel named twice, and an entry naming the current parent, each count.
        var twice = state.UpdateChannelPositions(
            StateCaller.Bot,
            guild.Id,
            [
                new ChannelPlacement(other.Id, null, Change<ulong?>.To(lobby.Id)),
                new ChannelPlacement(other.Id, 4, Change<ulong?>.To(archive.Id)),
            ]
        );
        var current = state.UpdateChannelPositions(
            StateCaller.Bot,
            guild.Id,
            [
                new ChannelPlacement(inside.Id, null, Change<ulong?>.To(lobby.Id)),
                new ChannelPlacement(other.Id, null, Change<ulong?>.To(archive.Id)),
            ]
        );
        var one = state.UpdateChannelPositions(
            StateCaller.Bot,
            guild.Id,
            [new ChannelPlacement(other.Id, 4, Change<ulong?>.To(archive.Id)), new ChannelPlacement(inside.Id, 2, default)]
        );

        Assert.Equal(StateFailureKind.TooManyParentChanges, twice.Failure.Kind);
        Assert.Equal(StateFailureKind.TooManyParentChanges, current.Failure.Kind);
        Assert.Equal(2, one.Value);
        var moved = state.FindChannel(other.Id)!;
        Assert.Equal((archive.Id, 4), (moved.ParentId, moved.Position));
    }

    [Fact]
    public void UpdateChannelPositions_CategoryGivenAParent_IsRefusedWithTheCategoryRule()
    {
        var (state, guild, _) = NewGuildWithBot();
        var lobby = Channel(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var other = Channel(state, guild.Id, ChannelKind.GuildCategory, "other");

        var result = state.UpdateChannelPositions(
            StateCaller.Bot,
            guild.Id,
            [new ChannelPlacement(other.Id, null, Change<ulong?>.To(lobby.Id))]
        );

        Assert.Equal(StateFailureKind.ChannelCannotHaveParent, result.Failure.Kind);
    }

    [Fact]
    public void UpdateChannelPositions_SequenceOfEntries_IsAppliedInOrderSoTheLastPositionWins()
    {
        var (state, guild, _) = NewGuildWithBot();
        var a = Channel(state, guild.Id, ChannelKind.GuildText, "a");

        // Back to where it was: no net change.
        var result = state.UpdateChannelPositions(
            StateCaller.Bot,
            guild.Id,
            [new ChannelPlacement(a.Id, 5, default), new ChannelPlacement(a.Id, 0, default)]
        );

        Assert.Equal(0, result.Value);
        Assert.Equal(0, state.FindChannel(a.Id)!.Position);
    }

    // ----- Application installed without the bot (amendment 04L) ------------------------------

    private static bool IsInstalled(FakeDiscordState state, ulong botId, ulong guildId) =>
        state.ListApplicationCommands(StateCaller.Bot, botId, guildId).IsSuccess;

    [Fact]
    public void InstallApplication_GuildWithoutTheBot_IsTrueThenFalseAndPublishesOneFact()
    {
        var state = NewState();
        var botId = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("elsewhere")).Value.Guild;
        using var subscription = state.SubscribeGateway();

        var first = state.InstallApplication(StateCaller.Fixture, guild.Id);
        var second = state.InstallApplication(StateCaller.Fixture, guild.Id);

        Assert.Equal((true, false), (first.Value, second.Value));
        Assert.Equal(guild.Id, Assert.IsType<ApplicationInstalled>(Assert.Single(Drain(subscription))).GuildId);
        Assert.True(IsInstalled(state, botId, guild.Id));
        Assert.Null(state.FindMember(guild.Id, botId));
    }

    [Fact]
    public void InstallApplication_GuildOfTheBot_IsFalseAndPublishesNothing()
    {
        var (state, guild, _) = NewGuildWithBot();
        using var subscription = state.SubscribeGateway();

        var result = state.InstallApplication(StateCaller.Fixture, guild.Id);

        Assert.False(result.Value);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("10004")]
    public void InstallApplication_UnknownGuild_IsUnknownGuild()
    {
        var (state, _, _) = NewGuildWithBot();
        using var subscription = state.SubscribeGateway();

        var result = state.InstallApplication(StateCaller.Fixture, 999);

        Assert.Equal(new StateFailure(StateFailureKind.UnknownGuild, 999), result.Failure);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public void InstallApplication_WithoutBotIdentity_Throws()
    {
        var state = NewState();
        var guild = state.CreateGuild(new CreateGuildInput("g")).Value.Guild;

        var exception = Assert.Throws<InvalidOperationException>(() => state.InstallApplication(StateCaller.Fixture, guild.Id));

        Assert.Equal("The application cannot be installed: the bot identity does not exist yet.", exception.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InstallApplication_BotJoinsThenLeavesOrIsRemoved_TheInstallationEnds(bool leaves)
    {
        var state = NewState();
        var botId = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("elsewhere")).Value.Guild;
        state.InstallApplication(StateCaller.Fixture, guild.Id).ValueOrThrow();
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, botId)).ValueOrThrow();

        // Hypothesis, to confirm (UR-135): the departure of the bot ends the installation, although it preceded the bot.
        var gone = leaves ? state.LeaveGuild(StateCaller.Bot, guild.Id) : state.RemoveGuildMember(StateCaller.Fixture, guild.Id, botId);

        Assert.True(gone.Value);
        Assert.False(IsInstalled(state, botId, guild.Id));
        Assert.True(state.InstallApplication(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    public void InstallApplication_AnotherMemberIsRemoved_TheApplicationStaysInstalled()
    {
        var state = NewState();
        var botId = state.CreateBotIdentity(new CreateBotIdentityInput("bot")).User.Id;
        var guild = state.CreateGuild(new CreateGuildInput("elsewhere")).Value.Guild;
        var alice = state.CreateUser(new CreateUserInput("alice"));
        state.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice.Id)).ValueOrThrow();
        state.InstallApplication(StateCaller.Fixture, guild.Id).ValueOrThrow();

        state.RemoveGuildMember(StateCaller.Fixture, guild.Id, alice.Id).ValueOrThrow();

        Assert.True(IsInstalled(state, botId, guild.Id));
    }

    [Fact]
    public void UpdateChannelPositions_NullPlacementList_Throws()
    {
        var (state, guild, _) = NewGuildWithBot();

        Assert.Throws<ArgumentNullException>(() => state.UpdateChannelPositions(StateCaller.Bot, guild.Id, null!));
    }
}
