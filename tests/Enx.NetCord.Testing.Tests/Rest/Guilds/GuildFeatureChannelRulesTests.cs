using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Guilds;

/// <summary>
/// The channel types that depend on the features of the guild for the bot (M4-REST-10, ADR 0018, § 3): the creation of the types 5, 13
/// and 16, and the conversion text &lt;-&gt; announcement. The seed is not checked. Observed on Discord: UR-010; that <c>NEWS</c> alone opens
/// the type 5 and <c>COMMUNITY</c> alone the type 13 is a hypothesis (UR-176).
/// </summary>
public sealed class GuildFeatureChannelRulesTests
{
    private const string TypesWithoutAnnouncement = "Value must be one of {0, 2, 4, 6, 13, 14, 15, 16, 21}.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData]
    [InlineData(GuildFeatures.Community)]
    public async Task CreateGuildChannelAsync_AnnouncementWithoutNews_Returns50035WithTheTypesBetweenBraces(params string[] features)
    {
        // Message observed on Discord, 2026-12-10 (UR-010).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: features);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("news", ChannelType.AnnouncementGuildChannel), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var error = Assert.Single(FieldErrors(exception, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", TypesWithoutAnnouncement), (error.Code, error.Message));
        Assert.Empty(Drain(subscription));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50024")]
    [InlineData(ChannelType.StageGuildChannel)]
    [InlineData(ChannelType.StageGuildChannel, GuildFeatures.News)]
    [InlineData(ChannelType.MediaForumGuildChannel)]
    [InlineData(ChannelType.MediaForumGuildChannel, GuildFeatures.Community, GuildFeatures.News)]
    public async Task CreateGuildChannelAsync_StageWithoutCommunityOrMediaAnywhere_Returns50024WithoutAnErrorsTree(
        ChannelType type,
        params string[] features
    )
    {
        // Observed on Discord, 2026-12-10 (UR-010): the stage without any feature, the media channel with and without them.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: features);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", type), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50024);
        Assert.False(discord.Recorded.Requests[^1].ResponseBody!.Value.TryGetProperty("errors", out _));
        Assert.Empty(Drain(subscription));
        Assert.Empty(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [InlineData(ChannelType.AnnouncementGuildChannel, GuildFeatures.News)]
    [InlineData(ChannelType.StageGuildChannel, GuildFeatures.Community)]
    [InlineData(ChannelType.ForumGuildChannel)]
    public async Task CreateGuildChannelAsync_TypeItsFeatureOpens_CreatesItAndDispatchesChannelCreate(
        ChannelType type,
        params string[] features
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: features);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var created = await client.Rest.CreateGuildChannelAsync(guild.Id, new("x", type), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var read = await client.Rest.GetChannelAsync(created.Id, cancellationToken: Ct);
        Assert.Equal(created.GetType(), read.GetType());
        Assert.Equal(created.GetType(), client.Cache.Guilds[guild.Id].Channels[created.Id].GetType());
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("CHANNEL_CREATE");
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [InlineData(ChannelType.AnnouncementGuildChannel, GuildFeatures.News)]
    [InlineData(ChannelType.StageGuildChannel, GuildFeatures.Community)]
    public async Task CreateGuildChannelAsync_FeatureGivenThenTakenAway_FollowsTheGuildAtTheRequest(ChannelType type, string feature)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        guild.SetFeatures([feature]);
        var created = await rest.CreateGuildChannelAsync(guild.Id, new("first", type), cancellationToken: Ct);
        guild.SetFeatures([]);
        await Assert.ThrowsAsync<RestException>(() => rest.CreateGuildChannelAsync(guild.Id, new("second", type), cancellationToken: Ct));

        // The channel that depended on the feature stays.
        Assert.Equal(created.Id, Assert.Single(await rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct)).Id);
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData(5)]
    [InlineData(13)]
    [InlineData(16)]
    public async Task SendRequest_PostWithAnEmptyNameAndARefusedType_ReportsTheNameAlone(int type)
    {
        // The refusal of the type reads the state: it comes after the form (hypothesis, UR-176).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json($$"""{"name":"","type":{{type}}}"""),
                $"/guilds/{guild.Id}/channels",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.NotEmpty(FieldErrors(exception, "name"));
        Assert.False(HasFieldError(exception, "type"));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [InlineData(ChannelType.AnnouncementGuildChannel, 50035)]
    [InlineData(ChannelType.StageGuildChannel, 50024)]
    [InlineData(ChannelType.MediaForumGuildChannel, 50024)]
    public async Task CreateGuildChannelAsync_RefusedTypeUnderAnUnknownParent_ReportsTheType(ChannelType type, int code)
    {
        // Before the parent, like the refusals of the other types (hypothesis, UR-176).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", type) { ParentId = 424242 }, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, code);
        Assert.False(discord.Recorded.Requests[^1].ResponseBody!.Value.GetRawText().Contains("parent_id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateGuildChannel_Fixture_IsNotSubjectToTheFeatures()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");

        foreach (var kind in new[] { ChannelKind.GuildAnnouncement, ChannelKind.GuildStageVoice, ChannelKind.GuildMedia })
        {
            var result = discord.State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, kind, "x"));

            Assert.True(result.TryGetValue(out _));
        }
    }

    // ---- conversion ----

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_GuildWithNews_ConvertsBothWaysAndKeepsTheSlowmode()
    {
        // Observed on Discord, 2026-12-10 (UR-010, steps 1, 9.d and 9.e).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test", features: [GuildFeatures.News]).TextChannel("general", options: new() { Slowmode = 30 });
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        foreach (
            var type in new[] { ChannelType.AnnouncementGuildChannel, ChannelType.TextGuildChannel, ChannelType.AnnouncementGuildChannel }
        )
        {
            var converted = await client.Rest.ModifyGuildChannelAsync(general.Id, o => o.ChannelType = type, cancellationToken: Ct);
            var read = await client.Rest.GetChannelAsync(general.Id, cancellationToken: Ct);

            Assert.Equal(converted.GetType(), read.GetType());
            Assert.Equal(30, Assert.IsAssignableFrom<TextGuildChannel>(read).Slowmode);
            Assert.Equal(type is ChannelType.AnnouncementGuildChannel, read is AnnouncementGuildChannel);
        }

        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(3, discord.Recorded.GatewayFrames.ShouldHaveDispatched("CHANNEL_UPDATE").Count);
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyGuildChannelAsync_GuildWithNewsAnotherType_ListsBothTypes(bool announcement)
    {
        // "(0, 5)" observed for a text channel of a guild with NEWS (UR-010, 7.k) and for an announcement channel (9.c).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: [GuildFeatures.News]);
        var channelId = announcement ? guild.AnnouncementChannel("news").Id : guild.TextChannel("general").Id;
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildChannelAsync(channelId, o => o.ChannelType = ChannelType.VoiceGuildChannel, cancellationToken: Ct)
        );

        Assert.Equal("Value must be one of (0, 5).", Assert.Single(FieldErrors(exception, "type")).Message);
    }
}
