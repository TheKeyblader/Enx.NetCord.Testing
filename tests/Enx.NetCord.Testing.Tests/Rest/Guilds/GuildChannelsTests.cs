using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Guilds;

/// <summary>
/// <c>GET</c> and <c>POST /guilds/{guild_id}/channels</c> through the real NetCord <see cref="RestClient"/>
/// (the <c>PATCH</c> of positions is in <see cref="GuildChannelPositionsTests"/>).
/// </summary>
public sealed class GuildChannelsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    public async Task GetGuildChannelsAsync_MixedTypes_ReturnsEveryChannelTypedByAscendingId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        var text = lobby.TextChannel("general", options: new() { Topic = "Hello", Slowmode = 5 });
        var news = lobby.AnnouncementChannel("news");
        var voice = lobby.VoiceChannel("voice");
        var stage = guild.StageChannel("stage");
        var forum = guild.ForumChannel("forum");
        using var rest = discord.CreateRestClient();

        var channels = await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([lobby.Id, text.Id, news.Id, voice.Id, stage.Id, forum.Id], channels.Select(c => c.Id));
        Assert.IsType<CategoryGuildChannel>(channels[0]);
        var readText = Assert.IsType<TextGuildChannel>(channels[1]);
        Assert.Equal(("Hello", 5, lobby.Id), (readText.Topic, readText.Slowmode, readText.ParentId));
        Assert.IsType<AnnouncementGuildChannel>(channels[2]);
        Assert.Equal(64000, Assert.IsType<VoiceGuildChannel>(channels[3]).Bitrate);
        Assert.IsType<StageGuildChannel>(channels[4]);
        Assert.IsType<ForumGuildChannel>(channels[5]);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    public async Task GetGuildChannelsAsync_OtherGuildsAndDirectMessages_AreNotListed()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        discord.Seed.Guild("Other").TextChannel("elsewhere");
        using var rest = discord.CreateRestClient();
        await rest.GetDMChannelAsync(discord.Seed.User("alice"), cancellationToken: Ct);

        var channels = await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([general.Id], channels.Select(c => c.Id));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    public async Task GetGuildChannelsAsync_GuildWithoutChannels_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
        Assert.Equal(JsonValueKind.Array, discord.Recorded.Requests[^1].ResponseBody!.Value.ValueKind);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GetGuildChannelsAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        elsewhere.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelsAsync(424242, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelsAsync(elsewhere.Id, cancellationToken: Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_TextChannel_ReturnsItRereadsItAndPublishesChannelCreated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var existing = guild.TextChannel("first");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("general", ChannelType.TextGuildChannel)
            {
                Topic = "Hello",
                Slowmode = 10,
                Nsfw = true,
            },
            cancellationToken: Ct
        );

        var text = Assert.IsType<TextGuildChannel>(created);
        Assert.Equal((guild.Id, "general", "Hello", 10, true), (text.GuildId, text.Name, text.Topic, text.Slowmode, text.Nsfw));
        Assert.Equal(1, text.Position); // one more than the first text channel (ADR 0013, § 4)
        Assert.Equal("general", Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(created.Id, cancellationToken: Ct)).Name);
        Assert.Equal([existing.Id, created.Id], (await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct)).Select(c => c.Id));
        var attempt = discord.Recorded.Requests.Single(r => r.Method == "POST");
        Assert.Equal(HttpStatusCode.Created, attempt.StatusCode);
        var change = Assert.IsType<ChannelCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal((created.Id, guild.Id), (change.Channel.Id, change.Channel.GuildId));
    }

    [Theory]
    [InlineData(ChannelType.TextGuildChannel, 0)]
    [InlineData(ChannelType.VoiceGuildChannel, 2)]
    [InlineData(ChannelType.CategoryChannel, 4)]
    [InlineData(ChannelType.AnnouncementGuildChannel, 5)]
    [InlineData(ChannelType.StageGuildChannel, 13)]
    [InlineData(ChannelType.ForumGuildChannel, 15)]
    [InlineData(ChannelType.MediaForumGuildChannel, 16)]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_EachChannelType_IsCreatedWithTheTypeOfTheRequest(ChannelType type, int expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(guild.Id, new GuildChannelProperties("channel", type), cancellationToken: Ct);

        Assert.Equal(expected, (int)discord.State.FindChannel(created.Id)!.Kind);
        Assert.Equal(created.GetType(), (await rest.GetChannelAsync(created.Id, cancellationToken: Ct)).GetType()); // read back as the same NetCord type
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_VoiceChannelWithSettings_StoresThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("voice", ChannelType.VoiceGuildChannel)
            {
                Bitrate = 96000,
                UserLimit = 5,
                RtcRegion = "rotterdam",
                VideoQualityMode = VideoQualityMode.Full,
                ParentId = lobby.Id,
                Position = 3,
                Topic = "ignored: a voice channel has no topic",
            },
            cancellationToken: Ct
        );

        var voice = Assert.IsType<VoiceGuildChannel>(created);
        Assert.Equal(
            (96000, 5, "rotterdam", lobby.Id, 3),
            (voice.Bitrate, voice.UserLimit, voice.RtcRegion, voice.ParentId, voice.Position)
        );
        Assert.Equal(VideoQualityMode.Full, voice.VideoQualityMode);
        Assert.Null(discord.State.FindChannel(voice.Id)!.Topic);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_PositionDefaults_AreCountedPerSortingGroup()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var text = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("t", ChannelType.TextGuildChannel),
            cancellationToken: Ct
        );
        var voice = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("v", ChannelType.VoiceGuildChannel),
            cancellationToken: Ct
        );
        var secondText = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("t2", ChannelType.TextGuildChannel),
            cancellationToken: Ct
        );
        var category = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("c", ChannelType.CategoryChannel),
            cancellationToken: Ct
        );

        Assert.Equal((0, 0, 1, 0), (text.Position, voice.Position, secondText.Position, category.Position));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_ForumWithThreadDefaults_ReadsThemBack()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("help", ChannelType.ForumGuildChannel)
            {
                Topic = "Guidelines",
                DefaultAutoArchiveDuration = ThreadArchiveDuration.OneDay,
                DefaultThreadSlowmode = 30,
                DefaultSortOrder = SortOrderType.CreationDate,
                DefaultForumLayout = ForumLayoutType.GalleryView,
            },
            cancellationToken: Ct
        );

        var forum = Assert.IsType<ForumGuildChannel>(created);
        Assert.Equal(("Guidelines", 30), (forum.Topic, forum.DefaultThreadSlowmode));
        Assert.Equal((SortOrderType.CreationDate, ForumLayoutType.GalleryView), (forum.DefaultSortOrder, forum.DefaultForumLayout));
        Assert.Equal(1440, discord.State.FindChannel(forum.Id)!.DefaultAutoArchiveDuration);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_AnnouncementWithSlowmode_AppliesTheSlowmode()
    {
        // A PATCH applies it (observed, UR-010, step 6); the creation is extrapolated.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("news", ChannelType.AnnouncementGuildChannel) { Slowmode = 30 },
            cancellationToken: Ct
        );

        Assert.Equal(30, Assert.IsType<AnnouncementGuildChannel>(created).Slowmode);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_ParentCategory_PutsTheChannelInIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lobby = guild.Category("Lobby");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildChannelAsync(
            guild.Id,
            new GuildChannelProperties("general", ChannelType.TextGuildChannel) { ParentId = lobby.Id },
            cancellationToken: Ct
        );

        Assert.Equal(lobby.Id, Assert.IsType<TextGuildChannel>(created).ParentId);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task CreateGuildChannelAsync_InvalidParents_Return50035OnParentIdAndCreateNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var rules = guild.TextChannel("rules");
        var lobby = guild.Category("Lobby");
        var otherCategory = discord.Seed.Guild("Other").Category("Elsewhere");
        for (var i = 0; i < FakeDiscordState.MaxChannelsPerCategory; i++)
        {
            lobby.TextChannel($"c{i}");
        }

        using var rest = discord.CreateRestClient();
        var before = discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id).Value.Length;

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", ChannelType.TextGuildChannel) { ParentId = 424242 }, cancellationToken: Ct)
        );
        var notCategory = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", ChannelType.TextGuildChannel) { ParentId = rules.Id }, cancellationToken: Ct)
        );
        var otherGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(
                guild.Id,
                new("x", ChannelType.TextGuildChannel) { ParentId = otherCategory.Id },
                cancellationToken: Ct
            )
        );
        var categoryInCategory = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", ChannelType.CategoryChannel) { ParentId = lobby.Id }, cancellationToken: Ct)
        );
        var full = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", ChannelType.TextGuildChannel) { ParentId = lobby.Id }, cancellationToken: Ct)
        );

        // The codes observed at PATCH /channels/{channel_id} (UR-008), extrapolated to the creation under a parent.
        Assert.Equal("CHANNEL_PARENT_INVALID", Assert.Single(FieldErrors(unknown, "parent_id")).Code);
        Assert.Equal("CHANNEL_PARENT_INVALID_TYPE", Assert.Single(FieldErrors(notCategory, "parent_id")).Code);
        Assert.Equal("CHANNEL_PARENT_INVALID", Assert.Single(FieldErrors(otherGuild, "parent_id")).Code);
        Assert.Equal("CHANNEL_PARENT_INVALID_PARENT", Assert.Single(FieldErrors(categoryInCategory, "parent_id")).Code);
        Assert.Equal("CHANNEL_PARENT_MAX_CHANNELS", Assert.Single(FieldErrors(full, "parent_id")).Code);
        Assert.Equal(before, discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id).Value.Length);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("30013")]
    public async Task CreateGuildChannelAsync_GuildWith500Channels_Returns30013AndAllocatesNoId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        // Ten categories hold 490 channels (a category takes at most 50): 500 channels in all.
        var categories = Enumerable.Range(0, 10).Select(i => guild.Category($"cat{i}")).ToList();
        for (var i = 0; i < FakeDiscordState.MaxChannelsPerGuild - categories.Count; i++)
        {
            categories[i / FakeDiscordState.MaxChannelsPerCategory].TextChannel($"c{i}");
        }

        Assert.Equal(FakeDiscordState.MaxChannelsPerGuild, discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id).Value.Length);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(
                guild.Id,
                new GuildChannelProperties("one-too-many", ChannelType.TextGuildChannel),
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 30013);
        Assert.Equal("Maximum number of guild channels reached (500)", exception.Error!.Message);
        Assert.Equal(FakeDiscordState.MaxChannelsPerGuild, discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id).Value.Length);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task CreateGuildChannelAsync_BoundsOfTheType_AreRefusedWithTheCatalogErrors()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var bitrate = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("v", ChannelType.VoiceGuildChannel) { Bitrate = 96001 }, cancellationToken: Ct)
        );
        var stageBitrate = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("s", ChannelType.StageGuildChannel) { Bitrate = 64001 }, cancellationToken: Ct)
        );
        var voiceLimit = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("v", ChannelType.VoiceGuildChannel) { UserLimit = 100 }, cancellationToken: Ct)
        );
        var topic = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(
                guild.Id,
                new("t", ChannelType.TextGuildChannel) { Topic = new string('t', 1025) },
                cancellationToken: Ct
            )
        );

        // Observed at the PATCH of a channel (UR-010), extrapolated to the creation.
        Assert.Equal("int32 value should be less than or equal to 96000.", Assert.Single(FieldErrors(bitrate, "bitrate")).Message);
        Assert.Equal("int32 value should be less than or equal to 64000.", Assert.Single(FieldErrors(stageBitrate, "bitrate")).Message);
        Assert.Equal("NUMBER_TYPE_MAX", Assert.Single(FieldErrors(voiceLimit, "user_limit")).Code);
        Assert.Equal("Must be 1024 or fewer in length.", Assert.Single(FieldErrors(topic, "topic")).Message);
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));

        // The forum topic goes up to 4096.
        await rest.CreateGuildChannelAsync(
            guild.Id,
            new("f", ChannelType.ForumGuildChannel) { Topic = new string('t', 4096) },
            cancellationToken: Ct
        );
        var forumTopic = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(
                guild.Id,
                new("f2", ChannelType.ForumGuildChannel) { Topic = new string('t', 4097) },
                cancellationToken: Ct
            )
        );
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(forumTopic, "topic")).Code);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task CreateGuildChannelAsync_InvalidNameAndType_Return50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var empty = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("", ChannelType.TextGuildChannel), cancellationToken: Ct)
        );
        var tooLong = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new(new string('n', 101), ChannelType.TextGuildChannel), cancellationToken: Ct)
        );
        var outside = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", (ChannelType)99), cancellationToken: Ct)
        );

        // An empty name has the two codes observed for the update of a channel (UR-004 § 5); at creation it is an extrapolation (E12, to confirm: UR-010).
        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(empty, "name").Select(error => error.Code));
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(tooLong, "name")).Code);

        // Phase 1: a type outside the channel types of the docs is ENUM_TYPE_COERCE, alone (UR-004, second run, 7.a observed for the update,
        // extrapolated to creation, E14).
        var enumeration = Assert.Single(FieldErrors(outside, "type"));
        Assert.Equal(("ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value."), (enumeration.Code, enumeration.Message));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50024")]
    [InlineData(ChannelType.DirectoryGuildChannel)] // 14: observed on Discord, 2026-12-03 (UR-004, second run, 12.b).
    public async Task CreateGuildChannelAsync_TypeOfTheListTheFakeDoesNotCreate_Returns50024WithoutAnErrorsTree(ChannelType type)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", type), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50024), (exception.StatusCode, exception.Error!.Code));
        Assert.False(discord.Recorded.Requests[^1].ResponseBody!.Value.TryGetProperty("errors", out _));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData(6, "sku_id", "CHANNEL_STORE_SKU_INVALID", "Store (and only) channels need an associated SKU")]
    [InlineData(21, "application_id", "APP_CHANNEL_REQUIRES_APPLICATION", "App channels need an associated application")]
    public async Task CreateGuildChannelAsync_StoreOrAppChannel_Returns50035NamingWhatItMisses(
        int type,
        string field,
        string code,
        string message
    )
    {
        // Observed on Discord (UR-004, fourth run).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", (ChannelType)type), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        var error = Assert.Single(FieldErrors(exception, field));
        Assert.Equal((code, message), (error.Code, error.Message));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData(ChannelType.DMChannel)] // 1: observed on Discord, 2026-12-06 (UR-004, third run, 12.g).
    [InlineData(ChannelType.GroupDMChannel)] // 3: observed (UR-004, fourth run), as 11; 10 and 12 extrapolated at the creation.
    [InlineData((ChannelType)17)] // 17 and 20: in the enumeration (observed at the update), the list of ten is extrapolated.
    [InlineData((ChannelType)20)]
    [InlineData(ChannelType.AnnouncementGuildThread)]
    [InlineData(ChannelType.PublicGuildThread)]
    [InlineData(ChannelType.PrivateGuildThread)]
    public async Task CreateGuildChannelAsync_TypeOfTheEnumerationOutsideTheList_Returns50035BaseTypeChoicesWithTheTenValues(
        ChannelType type
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", type), cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21)."), (error.Code, error.Message));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData("""{"name":"x","type":"x"}""", "NUMBER_TYPE_COERCE", "Value \"x\" is not int32.")] // UR-004, third run, 7.c (the update); extrapolated to creation.
    [InlineData("""{"name":"x","type":[]}""", "ENUM_TYPE_COERCE", "Value \"[]\" is not a valid enum value.")] // Observed at the update.
    [InlineData("""{"name":"x","type":"99"}""", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.")]
    public async Task SendRequest_PostWithATypeThatIsNotOfTheEnumeration_Returns50035OnType(string body, string code, string message)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/guilds/{guild.Id}/channels", cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task SendRequest_PostWithAStringTypeOfTheList_IsReadTolerantly()
    {
        // UR-004, third run, 7.j and 7.k (observed for the update): "+0" and " 0" are the type 0; extrapolated to creation.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(
            HttpMethod.Post,
            Json("""{"name":"a","type":"+0"}"""),
            $"/guilds/{guild.Id}/channels",
            cancellationToken: Ct
        );
        await rest.SendRequestAsync(
            HttpMethod.Post,
            Json("""{"name":"b","type":" 2"}"""),
            $"/guilds/{guild.Id}/channels",
            cancellationToken: Ct
        );

        var channels = (await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct))
            .OrderBy(channel => channel.Name, StringComparer.Ordinal)
            .ToList();
        Assert.IsType<TextGuildChannel>(channels[0]);
        Assert.IsType<VoiceGuildChannel>(channels[1]);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task SendRequest_PostWithAnEmptyNameAndATypeOutsideTheList_ReportsBothInOneForm()
    {
        // The list of ten values is a constraint of the schema, gathered with the other constraints (observed, UR-004, fourth run).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"name":"","type":1}"""), $"/guilds/{guild.Id}/channels", cancellationToken: Ct)
        );

        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(exception, "name").Select(error => error.Code));
        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task SendRequest_PostWithAConversionErrorAndAnEmptyName_ReportsTheConversionAlone()
    {
        // UR-074, observed at the creation (UR-004, fourth run).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"name":"","rate_limit_per_user":"x"}"""),
                $"/guilds/{guild.Id}/channels",
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "rate_limit_per_user")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(exception, "name"));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task CreateGuildChannelAsync_TypeOutsideTheEnumerationWithAnEmptyName_ReportsTheTypeAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"name":"","type":99}"""), $"/guilds/{guild.Id}/channels", cancellationToken: Ct)
        );

        Assert.Equal("ENUM_TYPE_COERCE", Assert.Single(FieldErrors(exception, "type")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(exception, "name"));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_AnnouncementChannel_IsStillCreatedUntilTheNewsFeatureIsModeled()
    {
        // The gap kept by the revision M1-ADR-05G (E19, UR-007; to observe: UR-010): the fake refuses the conversion text -> announcement
        // like a guild without NEWS (UR-065) but creates a type 5, the response of Discord to which is neither documented nor observed.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var news = await rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct);

        Assert.IsType<AnnouncementGuildChannel>(news);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task CreateGuildChannelAsync_EmptyNameAndType14_ReportsTheNameAloneBecauseTheTypeIsPhaseTwo()
    {
        // The same two phases as the update (UR-004 § 5, extrapolated to creation, E12): the form first, the type only once the form is valid.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"name":"","type":14}"""), $"/guilds/{guild.Id}/channels", cancellationToken: Ct)
        );

        Assert.Equal(["BASE_TYPE_BAD_LENGTH", "CHANNEL_NAME_INVALID"], FieldErrors(exception, "name").Select(error => error.Code));
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(exception, "type"));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    public async Task SendRequest_PostWithoutNameOrWithWrongTypes_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var missing = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("""{"type":0}"""), $"/guilds/{guild.Id}/channels", cancellationToken: Ct)
        );
        var wrongTypes = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"name":"x","nsfw":"yes","position":-1,"user_limit":"many"}"""),
                $"/guilds/{guild.Id}/channels",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(missing, "name")).Code);
        Assert.Equal("BOOLEAN_TYPE_CONVERT", Assert.Single(FieldErrors(wrongTypes, "nsfw")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(wrongTypes, "user_limit")).Code);

        // UR-074: the conversions cut the bound of `position` (extrapolated to creation).
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(wrongTypes, "position"));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task CreateGuildChannelAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001AndCreateNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(424242, new("x", ChannelType.TextGuildChannel), cancellationToken: Ct)
        );
        var denied = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(elsewhere.Id, new("x", ChannelType.TextGuildChannel), cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Empty(discord.State.ListGuildChannels(StateCaller.Fixture, elsewhere.Id).Value);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    public async Task CreateGuildChannelAsync_RefusedRequests_DoNotConsumeASnowflake()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", ChannelType.TextGuildChannel) { ParentId = 424242 }, cancellationToken: Ct)
        );
        await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("v", ChannelType.VoiceGuildChannel) { Bitrate = 96001 }, cancellationToken: Ct)
        );
        var created = await rest.CreateGuildChannelAsync(guild.Id, new("ok", ChannelType.TextGuildChannel), cancellationToken: Ct);
        var fresh = FakeDiscord.Create();
        await using (fresh)
        {
            var other = fresh.Seed.Guild("Test");
            using var otherRest = fresh.CreateRestClient();
            var expected = await otherRest.CreateGuildChannelAsync(
                other.Id,
                new("ok", ChannelType.TextGuildChannel),
                cancellationToken: Ct
            );

            Assert.Equal(expected.Id, created.Id);
        }
    }
}
