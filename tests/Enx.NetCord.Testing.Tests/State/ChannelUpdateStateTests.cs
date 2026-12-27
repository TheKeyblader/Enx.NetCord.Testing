using Enx.NetCord.Testing.State;
using Xunit;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.State;

/// <summary>The parent, conversion and per-type rules of <see cref="FakeDiscordState.UpdateChannel"/> (ADR 0013, § 2, § 5), below the REST layer.</summary>
public sealed class ChannelUpdateStateTests
{
    private static (FakeDiscordState State, GuildSnapshot Guild) NewGuild()
    {
        var state = NewState();
        return (state, state.CreateGuild(new CreateGuildInput("g")).Value.Guild);
    }

    private static ChannelSnapshot Create(FakeDiscordState state, ulong guildId, ChannelKind kind, string name, ulong? parentId = null) =>
        state.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guildId, kind, name, ParentId: parentId)).Value;

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public void UpdateChannel_MoveIntoACategory_PublishesTheChannelThenTheCategory()
    {
        // UR-009 (observed): two CHANNEL_UPDATE, the moved channel then the category it moved into.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general");
        using var subscription = state.SubscribeGateway();

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, ChangeParent: true, ParentId: lobby.Id));

        var changes = Drain(subscription).Cast<ChannelUpdated>().ToList();
        Assert.Equal([general.Id, lobby.Id], changes.Select(c => c.Channel.Id));
        Assert.Equal(changes[0].Number + 1, changes[1].Number);
        Assert.Equal(lobby.Id, changes[0].Channel.ParentId);
        Assert.Equal(lobby, changes[1].Channel);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task UpdateChannel_ConversionAndMoveIntoACategory_PublishesTheConvertedChannelThenTheCategory()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);
        var lobby = guild.Category("lobby");
        var general = guild.TextChannel("general");
        using var subscription = discord.State.SubscribeGateway();

        var result = discord.State.UpdateChannel(
            StateCaller.Bot,
            new UpdateChannelInput(general.Id, Type: 5, ChangeParent: true, ParentId: lobby.Id)
        );

        Assert.True(result.IsSuccess);
        var changes = Drain(subscription).Cast<ChannelUpdated>().ToList();
        Assert.Equal([general.Id, lobby.Id], changes.Select(c => c.Channel.Id));
        Assert.Equal((ChannelKind.GuildAnnouncement, (ulong?)lobby.Id), (changes[0].Channel.Kind, changes[0].Channel.ParentId));
        Assert.Equal(ChannelKind.GuildCategory, changes[1].Channel.Kind);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public void UpdateChannel_ValidParentWithARefusedField_PublishesNothingAndKeepsTheParent()
    {
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var voice = Create(state, guild.Id, ChannelKind.GuildVoice, "voice");
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(
            StateCaller.Fixture,
            new UpdateChannelInput(voice.Id, ChangeParent: true, ParentId: lobby.Id, Bitrate: 96001)
        );

        Assert.Equal(StateFailureKind.ChannelBitrateTooHigh, result.Failure.Kind);
        Assert.Null(state.FindChannel(voice.Id)!.ParentId);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public void UpdateChannel_MoveFromACategoryToAnother_PublishesNothingForTheOldOne()
    {
        // UR-009 only observed a move into a category: the fake publishes no fact for the one left.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var archive = Create(state, guild.Id, ChannelKind.GuildCategory, "archive");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general", lobby.Id);
        using var subscription = state.SubscribeGateway();

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, ChangeParent: true, ParentId: archive.Id));

        Assert.Equal([general.Id, archive.Id], Drain(subscription).Cast<ChannelUpdated>().Select(c => c.Channel.Id));
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public void UpdateChannel_CurrentParentSentAgain_PublishesNothingForTheCategory()
    {
        // UR-009 did not observe this case: only the channel is announced (UR-010).
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general", lobby.Id);
        using var subscription = state.SubscribeGateway();

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, ChangeParent: true, ParentId: lobby.Id));

        Assert.Equal(general.Id, Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))).Channel.Id);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("POST /guilds/{guild_id}/channels")]
    public void CreateGuildChannel_UnderACategory_PublishesNothingForTheCategory()
    {
        // UR-009 did not observe a creation under a category.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        using var subscription = state.SubscribeGateway();

        var general = Create(state, guild.Id, ChannelKind.GuildText, "general", lobby.Id);

        Assert.Equal(general.Id, Assert.IsType<ChannelCreated>(Assert.Single(Drain(subscription))).Channel.Id);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /guilds/{guild_id}/channels")]
    public void UpdateChannelPositions_MoveIntoACategory_PublishesNothingForTheCategory()
    {
        // UR-009 did not observe the dispatches of a batch that moves a channel.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general");
        using var subscription = state.SubscribeGateway();

        state.UpdateChannelPositions(
            StateCaller.Fixture,
            guild.Id,
            [new ChannelPlacement(general.Id, Position: null, Parent: Change<ulong?>.To(lobby.Id))]
        );

        Assert.Equal(general.Id, Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))).Channel.Id);
    }

    [Fact]
    [Parity("CHANNEL_UPDATE")]
    [Parity("PATCH /channels/{channel_id}")]
    public void UpdateChannel_ChangeParentWithoutAnId_LeavesTheCategoryAndPublishesOneUpdate()
    {
        // UR-009 did not observe a channel leaving its category: no fact for the category left.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general", lobby.Id);
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, ChangeParent: true)).Value;

        Assert.Null(result.ParentId);
        Assert.Null(state.FindChannel(general.Id)!.ParentId);
        Assert.Equal(general.Id, Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))).Channel.Id);
    }

    [Fact]
    public void UpdateChannel_ParentIdWithoutChangeParent_IsNotAMove()
    {
        // The flag is what says "the key was sent": an ID alone changes nothing.
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general");

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, ParentId: lobby.Id));

        Assert.Null(state.FindChannel(general.Id)!.ParentId);
    }

    [Fact]
    public void UpdateChannel_ChangeParentOfACategoryToNull_ChangesNothing()
    {
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        using var subscription = state.SubscribeGateway();

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(lobby.Id, ChangeParent: true));

        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))); // announced without a change (UR-010)
    }

    [Fact]
    public void UpdateChannel_FullCategoryAndSameParent_IsAccepted()
    {
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var children = Enumerable
            .Range(0, FakeDiscordState.MaxChannelsPerCategory)
            .Select(i => Create(state, guild.Id, ChannelKind.GuildText, $"c{i}", lobby.Id))
            .ToList();
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(
            StateCaller.Fixture,
            new UpdateChannelInput(children[0].Id, ChangeParent: true, ParentId: lobby.Id)
        );

        Assert.True(result.IsSuccess);
        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public void UpdateChannel_MoveIntoAFullCategory_IsChannelParentFull()
    {
        var (state, guild) = NewGuild();
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        for (var i = 0; i < FakeDiscordState.MaxChannelsPerCategory; i++)
        {
            Create(state, guild.Id, ChannelKind.GuildText, $"c{i}", lobby.Id);
        }

        var outsider = Create(state, guild.Id, ChannelKind.GuildVoice, "outsider");

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(outsider.Id, ChangeParent: true, ParentId: lobby.Id));

        Assert.Equal(new StateFailure(StateFailureKind.ChannelParentFull, lobby.Id), result.Failure);
    }

    [Fact]
    public void UpdateChannel_ParentRefusals_FollowTheOrderOfTheInvariants()
    {
        var (state, guild) = NewGuild();
        var other = state.CreateGuild(new CreateGuildInput("other")).Value.Guild;
        var foreign = Create(state, other.Id, ChannelKind.GuildCategory, "foreign");
        var lobby = Create(state, guild.Id, ChannelKind.GuildCategory, "lobby");
        var archive = Create(state, guild.Id, ChannelKind.GuildCategory, "archive");
        var rules = Create(state, guild.Id, ChannelKind.GuildText, "rules");

        StateFailure Refused(ulong channelId, ulong parentId) =>
            state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(channelId, ChangeParent: true, ParentId: parentId)).Failure;

        Assert.Equal(StateFailureKind.InvalidChannelParent, Refused(lobby.Id, 12345).Kind);
        Assert.Equal(StateFailureKind.InvalidChannelParent, Refused(rules.Id, foreign.Id).Kind);
        Assert.Equal(StateFailureKind.ChannelParentNotCategory, Refused(lobby.Id, rules.Id).Kind);
        Assert.Equal(StateFailureKind.ChannelCannotHaveParent, Refused(lobby.Id, archive.Id).Kind);
    }

    [Fact]
    public void UpdateChannel_Refusals_FollowTheOrderTypeParentNameTopicBitrateUserLimit()
    {
        var (state, guild) = NewGuild();
        var voice = Create(state, guild.Id, ChannelKind.GuildVoice, "voice");
        var text = Create(state, guild.Id, ChannelKind.GuildText, "text");

        StateFailureKind Refused(UpdateChannelInput input) => state.UpdateChannel(StateCaller.Fixture, input).Failure.Kind;

        var longTopic = new string('t', 1025);
        Assert.Equal(
            StateFailureKind.InvalidChannelType,
            Refused(
                new UpdateChannelInput(text.Id, Name: "", ChangeTopic: true, Topic: longTopic, Type: 2, ChangeParent: true, ParentId: 1)
            )
        );
        Assert.Equal(
            StateFailureKind.InvalidChannelParent,
            Refused(new UpdateChannelInput(text.Id, Name: "", ChangeTopic: true, Topic: longTopic, ChangeParent: true, ParentId: 1))
        );
        Assert.Equal(
            StateFailureKind.InvalidChannelName,
            Refused(new UpdateChannelInput(text.Id, Name: "", ChangeTopic: true, Topic: longTopic))
        );
        Assert.Equal(StateFailureKind.InvalidChannelTopic, Refused(new UpdateChannelInput(text.Id, ChangeTopic: true, Topic: longTopic)));
        Assert.Equal(StateFailureKind.ChannelBitrateTooHigh, Refused(new UpdateChannelInput(voice.Id, Bitrate: 96001, UserLimit: 100)));
        Assert.Equal(
            new StateFailure(StateFailureKind.InvalidChannelUserLimit, voice.Id, 99),
            state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(voice.Id, UserLimit: 100)).Failure
        );
    }

    [Fact]
    public void UpdateChannel_TextToAnnouncement_ConvertsInPlaceWithOneUpdate()
    {
        var (state, guild) = NewGuild();
        var general = state
            .CreateGuildChannel(
                StateCaller.Fixture,
                new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general", Topic: "hi", RateLimitPerUser: 30)
            )
            .Value;
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, Type: 5, Name: "news")).Value;

        // The conversion keeps the slowmode (observed, UR-010, step 1).
        Assert.Equal(
            (general.Id, ChannelKind.GuildAnnouncement, "news", "hi", 30),
            (result.Id, result.Kind, result.Name, result.Topic, result.RateLimitPerUser)
        );
        Assert.Equal(ChannelKind.GuildAnnouncement, state.FindChannel(general.Id)!.Kind);
        Assert.Equal(ChannelKind.GuildAnnouncement, Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))).Channel.Kind);
    }

    [Fact]
    public void UpdateChannel_RefusedConversion_WritesNothing()
    {
        var (state, guild) = NewGuild();
        var general = Create(state, guild.Id, ChannelKind.GuildText, "general");
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, Type: 2, Name: "renamed"));

        Assert.Equal(
            new StateFailure(StateFailureKind.InvalidChannelType, general.Id, Choices: EquatableArray<int>.From([0, 5])),
            result.Failure
        );
        Assert.Equal("general", state.FindChannel(general.Id)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData(0, new[] { 0, 5 })]
    [InlineData(5, new[] { 0, 5 })]
    public void UpdateChannel_RefusedTypeOfAFixtureCaller_CarriesTheTypeOfTheChannelAndItsConversionsAscending(int kind, int[] expected)
    {
        // ADR 0005, amendment 05C, § 5 (observed UR-004 § 2: the list is what this channel may be); a fixture caller is not checked against NEWS
        // (revision M1-ADR-05G, UR-065), so its list holds every conversion of the kind; 99 is neither.
        var (state, guild) = NewGuild();
        var channel = Create(state, guild.Id, (ChannelKind)kind, "subject");

        var result = state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(channel.Id, Type: 99));

        Assert.Equal(StateFailureKind.InvalidChannelType, result.Failure.Kind);
        Assert.Equal(expected, result.Failure.Choices.Items.AsEnumerable());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(13)]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(16)]
    public void UpdateChannel_AnotherTypeOnAKindThatNeverConverts_IsChannelTypeNotChangeable(int kind)
    {
        // UR-004, second run, 11.b (voice observed; stage, category, forum and media extrapolated, UR-010): whatever the type asked for, for any caller.
        var (state, guild) = NewGuild();
        var channel = Create(state, guild.Id, (ChannelKind)kind, "subject");

        foreach (var type in new[] { 0, 5, 99 })
        {
            Assert.Equal(
                new StateFailure(StateFailureKind.ChannelTypeNotChangeable, channel.Id),
                state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(channel.Id, Type: type)).Failure
            );
        }

        // The current type is not a change.
        Assert.True(state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(channel.Id, Type: kind)).IsSuccess);
    }

    [Fact]
    public async Task UpdateChannel_TextToAnnouncementByTheBot_IsInvalidChannelTypeListingOnlyText()
    {
        // The bot is not a fixture: a guild without NEWS refuses it (UR-004 § 2 and second run 2.a, 13.a).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var subscription = discord.State.SubscribeGateway();

        foreach (var type in new[] { 5, 2, 1 })
        {
            var result = discord.State.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(general.Id, Type: type, Name: "renamed"));

            Assert.Equal(
                new StateFailure(StateFailureKind.InvalidChannelType, general.Id, Choices: EquatableArray<int>.From([0])),
                result.Failure
            );
        }

        Assert.Equal("general", discord.State.FindChannel(general.Id)!.Name);
        Assert.Equal(ChannelKind.GuildText, discord.State.FindChannel(general.Id)!.Kind);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    public async Task UpdateChannel_AnnouncementByTheBot_ListsBothTypesAndConvertsToTextOneWay()
    {
        // The fake's choice (E18, to confirm in a Community guild: UR-010): the entry into type 5 is what NEWS gives, 5 -> 0 is accepted.
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var subscription = discord.State.SubscribeGateway();

        var refused = discord.State.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(news.Id, Type: 2));
        Assert.Equal(
            new StateFailure(StateFailureKind.InvalidChannelType, news.Id, Choices: EquatableArray<int>.From([0, 5])),
            refused.Failure
        );
        Assert.Empty(Drain(subscription));

        var converted = discord.State.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(news.Id, Type: 0)).Value;
        Assert.Equal(ChannelKind.GuildText, converted.Kind);
        Assert.Equal(ChannelKind.GuildText, Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription))).Channel.Kind);

        // Now a text channel: it does not come back.
        Assert.Equal(
            new StateFailure(StateFailureKind.InvalidChannelType, news.Id, Choices: EquatableArray<int>.From([0])),
            discord.State.UpdateChannel(StateCaller.Bot, new UpdateChannelInput(news.Id, Type: 5)).Failure
        );
    }

    [Fact]
    public async Task UpdateChannel_TextToAnnouncementByAFixtureCaller_StillConverts()
    {
        // The filter is a check on what the bot asks, not an invariant of the state: the seed and the test commands are not subject to it.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");

        var result = discord.State.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(general.Id, Type: 5)).Value;

        Assert.Equal(ChannelKind.GuildAnnouncement, result.Kind);
    }

    [Fact]
    public void ConvertibleTo_EveryKind_IsTextAndAnnouncementOnly()
    {
        Assert.Equal([ChannelKind.GuildAnnouncement], ChannelTraits.ConvertibleTo(ChannelKind.GuildText).ToArray());
        Assert.Equal([ChannelKind.GuildText], ChannelTraits.ConvertibleTo(ChannelKind.GuildAnnouncement).ToArray());
        foreach (
            var kind in Enum.GetValues<ChannelKind>().Where(kind => kind is not (ChannelKind.GuildText or ChannelKind.GuildAnnouncement))
        )
        {
            Assert.True(ChannelTraits.ConvertibleTo(kind).IsEmpty, $"{kind} converts to nothing");
        }
    }

    [Fact]
    public void TypeChoicesOf_TheKindAndItsAllowedConversions_AreAscending()
    {
        Assert.Equal([0, 5], ChannelTraits.TypeChoicesOf(ChannelKind.GuildText, [ChannelKind.GuildAnnouncement]).Items.AsEnumerable());
        Assert.Equal([0], ChannelTraits.TypeChoicesOf(ChannelKind.GuildText, []).Items.AsEnumerable());
        Assert.Equal([0, 5], ChannelTraits.TypeChoicesOf(ChannelKind.GuildAnnouncement, [ChannelKind.GuildText]).Items.AsEnumerable());
    }

    [Fact]
    public void UpdateChannel_VoiceFields_UpdateTheBlockAndNothingElse()
    {
        var (state, guild) = NewGuild();
        var voice = Create(state, guild.Id, ChannelKind.GuildVoice, "voice");

        var result = state
            .UpdateChannel(
                StateCaller.Fixture,
                new UpdateChannelInput(
                    voice.Id,
                    Bitrate: 8000,
                    UserLimit: 5,
                    ChangeRtcRegion: true,
                    RtcRegion: "us-east",
                    VideoQualityMode: 2
                )
            )
            .Value;

        Assert.Equal(new VoiceSettings(8000, 5, "us-east", 2), result.Voice);
        Assert.Null(result.Forum);
    }

    [Fact]
    public void UpdateChannel_SameVoiceValues_StillPublishOneChannelUpdated()
    {
        var (state, guild) = NewGuild();
        var voice = Create(state, guild.Id, ChannelKind.GuildVoice, "voice");
        using var subscription = state.SubscribeGateway();

        state.UpdateChannel(StateCaller.Fixture, new UpdateChannelInput(voice.Id, Bitrate: 64000, UserLimit: 0, ChangeRtcRegion: true));

        Assert.IsType<ChannelUpdated>(Assert.Single(Drain(subscription)));
    }

    [Fact]
    public void UpdateChannel_ForumFields_UpdateTheForumBlockAndLayoutIsTypeFifteenOnly()
    {
        var (state, guild) = NewGuild();
        var forum = Create(state, guild.Id, ChannelKind.GuildForum, "forum");
        var media = Create(state, guild.Id, ChannelKind.GuildMedia, "media");

        var forumResult = state
            .UpdateChannel(
                StateCaller.Fixture,
                new UpdateChannelInput(forum.Id, ChangeDefaultSortOrder: true, DefaultSortOrder: 1, DefaultForumLayout: 2)
            )
            .Value;
        var mediaResult = state
            .UpdateChannel(
                StateCaller.Fixture,
                new UpdateChannelInput(media.Id, ChangeDefaultSortOrder: true, DefaultSortOrder: 1, DefaultForumLayout: 2)
            )
            .Value;

        Assert.Equal(new ForumSettings(1, 2), forumResult.Forum);
        Assert.Equal(new ForumSettings(1, 0), mediaResult.Forum);
    }

    [Fact]
    public void UpdateChannel_ThreadDefaults_AreForTextAndForumFamiliesOnly()
    {
        var (state, guild) = NewGuild();
        var text = Create(state, guild.Id, ChannelKind.GuildText, "text");
        var voice = Create(state, guild.Id, ChannelKind.GuildVoice, "voice");

        var textResult = state
            .UpdateChannel(
                StateCaller.Fixture,
                new UpdateChannelInput(text.Id, DefaultAutoArchiveDuration: 4320, DefaultThreadRateLimitPerUser: 15)
            )
            .Value;
        var voiceResult = state
            .UpdateChannel(
                StateCaller.Fixture,
                new UpdateChannelInput(voice.Id, DefaultAutoArchiveDuration: 4320, DefaultThreadRateLimitPerUser: 15)
            )
            .Value;

        Assert.Equal((4320, 15), (textResult.DefaultAutoArchiveDuration, textResult.DefaultThreadRateLimitPerUser));
        Assert.Equal((null, null), (voiceResult.DefaultAutoArchiveDuration, voiceResult.DefaultThreadRateLimitPerUser));
    }

    [Fact]
    public void UpdateChannel_ParentAndConversionOnADm_AreIgnored()
    {
        var state = NewState();
        var alice = state.CreateUser(new CreateUserInput("alice"));
        var dm = state.GetOrCreateDmChannel(new CreateDmChannelInput(alice.Id)).Value.Channel;
        using var subscription = state.SubscribeGateway();

        var result = state.UpdateChannel(
            StateCaller.Fixture,
            new UpdateChannelInput(dm.Id, Type: 5, ChangeParent: true, ParentId: 12345, Bitrate: 96001)
        );

        Assert.True(result.IsSuccess);
        Assert.Empty(Drain(subscription));
    }
}
