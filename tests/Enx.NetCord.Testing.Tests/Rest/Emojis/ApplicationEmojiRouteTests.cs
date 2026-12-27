using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary>The application emoji routes (M4-REST-04), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ApplicationEmojiRouteTests
{
    private const string List = "GET /applications/{application_id}/emojis";
    private const string Create = "POST /applications/{application_id}/emojis";
    private const string Get = "GET /applications/{application_id}/emojis/{emoji_id}";
    private const string Modify = "PATCH /applications/{application_id}/emojis/{emoji_id}";
    private const string Delete = "DELETE /applications/{application_id}/emojis/{emoji_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    public async Task CreateApplicationEmojiAsync_Valid_AnswersWithoutUserAndIsReadBackWithTheBot()
    {
        // `user`: absent from the POST, the bot on the GET and the list (observed, UR-079).
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateApplicationEmojiAsync(
            discord.ApplicationId,
            new ApplicationEmojiProperties("wave", new ImageProperties(ImageFormat.Gif, Gif)),
            cancellationToken: Ct
        );

        Assert.Equal(("wave", true), (created.Name, created.Animated));
        Assert.Null(created.Creator);
        var response = discord.Recorded.Requests[^1];
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.ResponseBody!.Value.TryGetProperty("user", out _));
        var read = await rest.GetApplicationEmojiAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        Assert.Equal(discord.ApplicationId, read.Creator!.Id);
        var listed = Assert.Single(await rest.GetApplicationEmojisAsync(discord.ApplicationId, cancellationToken: Ct));
        Assert.Equal((created.Id, discord.ApplicationId), (listed.Id, listed.Creator!.Id));
    }

    [Fact]
    [Parity(List)]
    public async Task GetApplicationEmojisAsync_SeededAndGuildEmojis_ReturnsTheApplicationOnesInCreationOrder()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.ApplicationEmoji("zed");
        discord.Seed.Guild("Test").Emoji("guild_one");
        var second = discord.Seed.ApplicationEmoji("alpha");
        using var rest = discord.CreateRestClient();

        var emojis = await rest.GetApplicationEmojisAsync(discord.ApplicationId, cancellationToken: Ct);

        Assert.Equal([first, second], emojis.Select(e => e.Id));
    }

    [Fact]
    [Parity(Create)]
    [Parity(Modify)]
    [Parity("50035")]
    public async Task CreateAndModifyApplicationEmojiAsync_TakenName_Returns50035()
    {
        // Code and message observed, another case accepted (UR-079).
        await using var discord = FakeDiscord.Create();
        discord.Seed.ApplicationEmoji("wave");
        var other = discord.Seed.ApplicationEmoji("party");
        using var rest = discord.CreateRestClient();

        var create = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateApplicationEmojiAsync(discord.ApplicationId, new ApplicationEmojiProperties("wave", PngImage), cancellationToken: Ct)
        );
        var modify = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyApplicationEmojiAsync(discord.ApplicationId, other, o => o.Name = "wave", cancellationToken: Ct)
        );
        var otherCase = await rest.CreateApplicationEmojiAsync(
            discord.ApplicationId,
            new ApplicationEmojiProperties("Wave", PngImage),
            cancellationToken: Ct
        );

        Assert.All([create, modify], exception =>
        {
            var error = Assert.Single(FieldErrors(exception, "name"));
            Assert.Equal("APPLICATION_EMOJI_NAME_ALREADY_TAKEN", error.Code);
            Assert.Equal(
                "An emoji named wave already exists for this application. Applications can not have duplicate emoji names.",
                error.Message
            );
        });
        Assert.Equal("Wave", otherCase.Name);
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("""{"image":"data:image/png;base64,AAAA"}""", "name", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":"wave"}""", "image", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":"a-b","image":"data:image/png;base64,AAAA"}""", "name", "STRING_TYPE_REGEX")]
    [InlineData("""{"name":"wave","image":42}""", "image", "BASE_TYPE_BAD_TYPE")]
    public async Task SendRequest_InvalidBody_Returns50035(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/applications/{discord.ApplicationId}/emojis", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Empty(await rest.GetApplicationEmojisAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyApplicationEmojiAsync_Name_RenamesAndAnswersWithoutUser()
    {
        await using var discord = FakeDiscord.Create();
        var emoji = discord.Seed.ApplicationEmoji("wave");
        using var rest = discord.CreateRestClient();

        var renamed = await rest.ModifyApplicationEmojiAsync(discord.ApplicationId, emoji, o => o.Name = "party", cancellationToken: Ct);
        var same = await rest.ModifyApplicationEmojiAsync(discord.ApplicationId, emoji, o => o.Name = "party", cancellationToken: Ct);

        Assert.Equal(("party", "party"), (renamed.Name, same.Name));
        Assert.Null(renamed.Creator);
        Assert.Equal("party", (await rest.GetApplicationEmojiAsync(discord.ApplicationId, emoji, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity(Delete)]
    [Parity("10014")]
    public async Task DeleteApplicationEmojiAsync_Existing_RemovesItThenReturns10014()
    {
        // 204, then 404 10014 on GET and DELETE (observed, UR-079).
        await using var discord = FakeDiscord.Create();
        var emoji = discord.Seed.ApplicationEmoji("wave");
        var guildEmoji = discord.Seed.Guild("Test").Emoji("guild_one");
        using var rest = discord.CreateRestClient();

        await rest.DeleteApplicationEmojiAsync(discord.ApplicationId, emoji, cancellationToken: Ct);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);

        foreach (var id in new[] { emoji, guildEmoji })
        {
            var read = await Assert.ThrowsAsync<RestException>(() =>
                rest.GetApplicationEmojiAsync(discord.ApplicationId, id, cancellationToken: Ct)
            );
            var modify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyApplicationEmojiAsync(discord.ApplicationId, id, o => o.Name = "other", cancellationToken: Ct)
            );
            var delete = await Assert.ThrowsAsync<RestException>(() =>
                rest.DeleteApplicationEmojiAsync(discord.ApplicationId, id, cancellationToken: Ct)
            );
            Assert.All([read, modify, delete], error => AssertError(error, HttpStatusCode.NotFound, 10014));
        }
    }

    [Fact]
    [Parity(List)]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("10002")]
    public async Task ApplicationEmojiRoutes_UnknownApplication_Return10002()
    {
        // Observed for `GET /applications/1/emojis` (UR-079), extrapolated to the other routes.
        await using var discord = FakeDiscord.Create();
        var emoji = discord.Seed.ApplicationEmoji("wave");
        using var rest = discord.CreateRestClient();

        var list = await Assert.ThrowsAsync<RestException>(() => rest.GetApplicationEmojisAsync(1, cancellationToken: Ct));
        var create = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateApplicationEmojiAsync(1, new ApplicationEmojiProperties("new_one", PngImage), cancellationToken: Ct)
        );
        var read = await Assert.ThrowsAsync<RestException>(() => rest.GetApplicationEmojiAsync(1, emoji, cancellationToken: Ct));
        var modify = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyApplicationEmojiAsync(1, emoji, o => o.Name = "other", cancellationToken: Ct)
        );
        var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteApplicationEmojiAsync(1, emoji, cancellationToken: Ct));

        Assert.All([list, create, read, modify, delete], error => AssertError(error, HttpStatusCode.NotFound, 10002));
        Assert.Equal("Unknown Application", list.Error!.Message);
    }

    [Fact]
    [Parity(List)]
    [Parity("20012")]
    public async Task GetApplicationEmojisAsync_InjectedForeignApplication_Returns20012()
    {
        // The fake holds one application: the answer Discord gives for another bot's (observed, UR-079) is injected.
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(
            "GET /applications/{application_id}/emojis",
            RestEffect.Error(HttpStatusCode.Forbidden, 20012)
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationEmojisAsync(discord.ApplicationId, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 20012);
    }

    [Fact]
    [Parity(Create)]
    [Parity("30008")]
    public async Task CreateApplicationEmojiAsync_2000Emojis_Returns30008()
    {
        // The limit is documented, the status and the message are hypotheses (UR-079).
        await using var discord = FakeDiscord.Create();
        for (var i = 0; i < 2000; i++)
        {
            discord.Seed.ApplicationEmoji($"emoji_{i}");
        }

        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateApplicationEmojiAsync(discord.ApplicationId, new ApplicationEmojiProperties("more", PngImage), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 30008);
        Assert.Equal("Maximum number of emojis reached (2000)", exception.Error!.Message);
    }

    [Fact]
    [Parity(List)]
    [Parity(Create)]
    [Parity("http:401")]
    public async Task ApplicationEmojiRoutes_WithoutCredentials_Return401()
    {
        using var harness = CreateRealRoutesHarness();
        using var anonymous = harness.CreateClient(rawToken: null);

        var list = await Assert.ThrowsAsync<RestException>(() => anonymous.GetApplicationEmojisAsync(1, cancellationToken: Ct));
        var create = await Assert.ThrowsAsync<RestException>(() =>
            anonymous.CreateApplicationEmojiAsync(1, new ApplicationEmojiProperties("wave", PngImage), cancellationToken: Ct)
        );

        AssertError(list, HttpStatusCode.Unauthorized, 0);
        AssertError(create, HttpStatusCode.Unauthorized, 0);
    }

    [Fact]
    [Parity(Get)]
    [Parity("50035")]
    public async Task SendRequest_IdsThatAreNotSnowflakes_ReportsBothTogether()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/applications/{"abc"}/emojis/{"def"}", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "application_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "emoji_id")).Code);
    }

    private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");
}
