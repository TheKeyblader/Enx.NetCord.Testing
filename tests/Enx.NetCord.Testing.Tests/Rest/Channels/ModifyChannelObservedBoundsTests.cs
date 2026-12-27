using System.Collections.Concurrent;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// <c>PATCH /channels/{channel_id}</c> as observed on Discord on 2026-12-10 (UR-010): the announcement, slowmode, thread default and
/// dispatch behaviours.
/// </summary>
public sealed class ModifyChannelObservedBoundsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<JsonDocument> PatchAsync(RestClient rest, ulong channelId, string body) =>
        ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{channelId}", cancellationToken: Ct), Ct);

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("CHANNEL_UPDATE")]
    public async Task ModifyGuildChannelAsync_WithoutAChange_TheGatewayClientStillReceivesOneChannelUpdatePerPatch()
    {
        // Observed (UR-010): every accepted PATCH produces a CHANNEL_UPDATE, 14 out of 14, then 19 out of 19.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds });
        var updated = new ConcurrentQueue<IGuildChannel>();
        client.GuildChannelUpdate += channel =>
        {
            updated.Enqueue(channel);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.ModifyGuildChannelAsync(general.Id, o => o.Name = "general", cancellationToken: Ct);
        await client.Rest.ModifyGuildChannelAsync(general.Id, _ => { }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(general.Id, "general"), (general.Id, "general")], updated.Select(c => (c.Id, c.Name)));
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGuildChannelAsync_SlowmodeOnAnAnnouncement_IsApplied()
    {
        // Observed (UR-010, step 6).
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelAsync(news.Id, o => o.Slowmode = 5, cancellationToken: Ct);

        var read = Assert.IsType<AnnouncementGuildChannel>(await rest.GetChannelAsync(news.Id, cancellationToken: Ct));
        Assert.Equal(5, read.Slowmode);
    }

    [Fact]
    [Parity("field:channel")]
    [Parity("field:resolved")]
    public async Task Materialize_AnAnnouncementWithSlowmode_CarriesItInTheChannelAndTheResolvedChannel()
    {
        // Extrapolated from the REST read of the channel (UR-010): no interaction payload was observed.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = discord.Seed.User("alice");
        guild.Member(alice);
        var news = guild.AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(news.Id, o => o.Slowmode = 5, cancellationToken: Ct);

        var (_, payload) = discord.Interactions.Materialize(
            discord.Interactions.SlashCommand("move", alice, news.Id).WithChannel("where", news.Id),
            InteractionDelivery.Direct
        );

        using var json = JsonDocument.Parse(payload);
        var resolved = json.RootElement.GetProperty("data").GetProperty("resolved").GetProperty("channels");
        Assert.Equal(5, json.RootElement.GetProperty("channel").GetProperty("rate_limit_per_user").GetInt32());
        Assert.Equal(5, resolved.GetProperty($"{news.Id}").GetProperty("rate_limit_per_user").GetInt32());
    }

    [Theory]
    [Parity("PATCH /channels/{channel_id}")]
    [InlineData("text")]
    [InlineData("announcement")]
    public async Task SendRequest_PatchWithANullThreadSlowmode_LeavesTheFieldAbsentUntilItIsSet(string family)
    {
        // Observed (UR-010, steps 5 and 7): absent from a text or announcement channel until it is set.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var channelId = family == "text" ? guild.TextChannel("general").Id : guild.AnnouncementChannel("news").Id;
        using var rest = discord.CreateRestClient();

        using var unset = await PatchAsync(rest, channelId, """{"default_thread_rate_limit_per_user":null}""");
        using var set = await PatchAsync(rest, channelId, """{"default_thread_rate_limit_per_user":5}""");

        Assert.False(unset.RootElement.TryGetProperty("default_thread_rate_limit_per_user", out _));
        Assert.Equal(5, set.RootElement.GetProperty("default_thread_rate_limit_per_user").GetInt32());
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    [Parity("50035")]
    public async Task SendRequest_PatchWithALongTopicAndAnInvalidSlowmode_ReportsBothAtOnce()
    {
        // Observed (UR-010, step 8): the length of the topic is judged with the form of the body.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            PatchAsync(rest, general.Id, $$"""{"topic":"{{new string('t', 1025)}}","rate_limit_per_user":-1}""")
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "topic")).Code);
        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(exception, "rate_limit_per_user")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}")]
    public async Task ModifyGroupDMChannelAsync_WithoutAChange_PublishesNothing()
    {
        // Not observed: only guild channels announce a PATCH without a change.
        await using var discord = FakeDiscord.Create();
        var group = discord.Seed.GroupDMChannel([discord.Seed.User("alice")], "team");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGroupDMChannelAsync(group.Id, o => o.Name = "team", cancellationToken: Ct);

        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50035")]
    [InlineData(ChannelType.ForumGuildChannel, 4097, "Must be 4096 or fewer in length.")]
    [InlineData(ChannelType.TextGuildChannel, 1025, "Must be 1024 or fewer in length.")]
    [InlineData(ChannelType.VoiceGuildChannel, 1025, "Must be 1024 or fewer in length.")]
    public async Task CreateGuildChannelAsync_TopicAboveTheBoundOfTheType_IsAStructuralError(ChannelType type, int length, string message)
    {
        // Extrapolated from the PATCH (UR-010, step 2).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildChannelAsync(guild.Id, new("x", type) { Topic = new string('t', length) }, cancellationToken: Ct)
        );

        Assert.Equal(message, Assert.Single(FieldErrors(exception, "topic")).Message);
        Assert.Empty(discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id).Value);
    }
}
