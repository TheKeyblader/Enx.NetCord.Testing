using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Emojis.EmojisTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary>The write and unit read routes of the guild emojis (M4-REST-04), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class GuildEmojiRouteTests
{
    private const string List = "GET /guilds/{guild_id}/emojis";
    private const string Create = "POST /guilds/{guild_id}/emojis";
    private const string Get = "GET /guilds/{guild_id}/emojis/{emoji_id}";
    private const string Modify = "PATCH /guilds/{guild_id}/emojis/{emoji_id}";
    private const string Delete = "DELETE /guilds/{guild_id}/emojis/{emoji_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(List)]
    public async Task CreateGuildEmojiAsync_Valid_AnswersWithoutUserAndIsReadBackWithIt()
    {
        // `user`: absent from the POST, present on the GET and the list (observed, UR-078).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildEmojiAsync(
            guild.Id,
            new GuildEmojiProperties("wave", PngImage) { AllowedRoles = [role] },
            cancellationToken: Ct
        );

        Assert.Equal("wave", created.Name);
        Assert.Null(created.Creator);
        Assert.False(created.Animated);
        Assert.Equal([role], created.AllowedRoles!);
        var response = discord.Recorded.Requests[^1];
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.ResponseBody!.Value.TryGetProperty("user", out _));
        var read = await rest.GetGuildEmojiAsync(guild.Id, created.Id, cancellationToken: Ct);
        Assert.Equal(discord.ApplicationId, read.Creator!.Id);
        Assert.Equal(created.Id, Assert.Single(await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct)).Id);
    }

    [Theory]
    [Parity(Create)]
    [InlineData("gif", true)]
    [InlineData("webp-animated", true)]
    [InlineData("webp", false)]
    [InlineData("png", false)]
    public async Task CreateGuildEmojiAsync_Image_IsAnimatedForAGifAndAnAnimatedWebP(string image, bool animated)
    {
        // Observed for an animated WebP (UR-078); a GIF is animated by its type (hypothesis for a still one).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var properties = image switch
        {
            "gif" => new ImageProperties(ImageFormat.Gif, Gif),
            "webp-animated" => new ImageProperties(ImageFormat.Webp, WebP(animated: true)),
            "webp" => new ImageProperties(ImageFormat.Webp, WebP(animated: false)),
            _ => PngImage,
        };

        var created = await rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("wave", properties), cancellationToken: Ct);

        Assert.Equal(animated, created.Animated);
    }

    [Fact]
    [Parity(Create)]
    [Parity(Modify)]
    public async Task CreateAndModifyGuildEmojiAsync_UnknownRoles_AreIgnored()
    {
        // Observed at the creation (`roles: ["1"]`, UR-078), extrapolated to the change.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Moderators");
        var elsewhere = discord.Seed.Guild("Other").Role("elsewhere");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildEmojiAsync(
            guild.Id,
            new GuildEmojiProperties("wave", PngImage) { AllowedRoles = [1, elsewhere] },
            cancellationToken: Ct
        );
        var modified = await rest.ModifyGuildEmojiAsync(guild.Id, created.Id, o => o.AllowedRoles = [role, 1], cancellationToken: Ct);

        Assert.Empty(created.AllowedRoles!);
        Assert.Equal([role], modified.AllowedRoles!);
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("a-b")]
    [InlineData("caf\u00e9")]
    public async Task CreateGuildEmojiAsync_NameOutsideThePattern_ReturnsStringTypeRegex(string name)
    {
        // Observed, UR-078.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties(name, PngImage), cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "name"));
        Assert.Equal(("STRING_TYPE_REGEX", "String value did not match validation regex."), (error.Code, error.Message));
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("""{}""", "name", "BASE_TYPE_REQUIRED")]
    [InlineData("""{}""", "image", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":"a","image":"data:image/png;base64,AAAA"}""", "name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"name":"wave","image":"nope"}""", "image", "IMAGE_INVALID")]
    [InlineData("""{"name":"wave","image":"data:image/bmp;base64,AAAA"}""", "image", "IMAGE_INVALID")]
    [InlineData("""{"name":"wave","image":"data:image/png;base64,AAAA","roles":["x"]}""", "roles", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"name":"wave","image":"data:image/png;base64,AAAA","roles":["1","1"]}""", "roles", "BASE_TYPE_ARRAY_UNIQUE")]
    public async Task SendRequest_InvalidBody_Returns50035(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/guilds/{guild.Id}/emojis", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var path = field == "roles" && code == "NUMBER_TYPE_COERCE" ? new[] { "roles", "0" } : [field];
        Assert.Contains(FieldErrors(exception, path), error => error.Code == code);
        Assert.Empty(discord.State.ListGuildEmojis(StateCaller.Fixture, guild.Id).Value);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50035")]
    public async Task CreateGuildEmojiAsync_ImageOver256KiB_Returns50035()
    {
        // The limit is documented (`emoji.mdx`), the field code is a hypothesis (UR-078).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var atTheLimit = new ImageProperties(ImageFormat.Png, new byte[256 * 1024]);
        var over = new ImageProperties(ImageFormat.Png, new byte[(256 * 1024) + 1]);

        await rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("fits", atTheLimit), cancellationToken: Ct);
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("big", over), cancellationToken: Ct)
        );

        Assert.Equal("BINARY_TYPE_MAX_SIZE", Assert.Single(FieldErrors(exception, "image")).Code);
    }

    [Fact]
    [Parity(Create)]
    [Parity("30008")]
    [Parity("30018")]
    public async Task CreateGuildEmojiAsync_FullSlots_RefusesTheBotPerKind()
    {
        // 50 and 50 without boost, statuses and messages: hypotheses (UR-078). The seed is not limited (ADR 0017, § 2).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var i = 0; i < 50; i++)
        {
            guild.Emoji($"still_{i}");
        }

        guild.Emoji("boosted");
        using var rest = discord.CreateRestClient();
        var gif = new ImageProperties(ImageFormat.Gif, Gif);

        var still = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("over", PngImage), cancellationToken: Ct)
        );
        for (var i = 0; i < 50; i++)
        {
            await rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties($"moving_{i}", gif), cancellationToken: Ct);
        }

        var animated = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("over", gif), cancellationToken: Ct)
        );

        AssertError(still, HttpStatusCode.BadRequest, 30008);
        Assert.Equal("Maximum number of emojis reached (50)", still.Error!.Message);
        AssertError(animated, HttpStatusCode.BadRequest, 30018);
        Assert.Equal("Maximum number of animated emojis reached (50)", animated.Error!.Message);
        Assert.Equal(101, (await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct)).Count);
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuildEmojiAsync_NameAndRoles_ChangesThemAndAnswersWithoutUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("Moderators");
        var emoji = guild.Emoji("wave", options: new() { Roles = [role] });
        guild.Emoji("other");
        using var rest = discord.CreateRestClient();

        var renamed = await rest.ModifyGuildEmojiAsync(guild.Id, emoji, o => o.Name = "other", cancellationToken: Ct);
        var cleared = await rest.ModifyGuildEmojiAsync(guild.Id, emoji, o => o.AllowedRoles = [], cancellationToken: Ct);

        Assert.Equal("other", renamed.Name); // two emojis of a guild may share a name (observed at the creation, UR-078)
        Assert.Equal([role], renamed.AllowedRoles!);
        Assert.Null(renamed.Creator);
        Assert.False(discord.Recorded.Requests[^1].ResponseBody!.Value.TryGetProperty("user", out _));
        Assert.Empty(cleared.AllowedRoles!);
        Assert.Empty((await rest.GetGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct)).AllowedRoles!);
    }

    [Fact]
    [Parity(Modify)]
    public async Task SendRequest_NullRoles_RemovesTheRestriction()
    {
        // `roles` is `?array` (`emoji.mdx`); NetCord never writes null.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var emoji = guild.Emoji("wave", options: new() { Roles = [guild.Role("Moderators")] });
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(
            HttpMethod.Patch,
            Json("""{"roles":null}"""),
            $"/guilds/{guild.Id}/emojis/{emoji}",
            cancellationToken: Ct
        );

        var read = await rest.GetGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct);
        Assert.Empty(read.AllowedRoles!);
        Assert.Equal("wave", read.Name);
    }

    [Fact]
    [Parity(Modify)]
    [Parity("50035")]
    public async Task ModifyGuildEmojiAsync_NameOutsideThePattern_Returns50035AndKeepsTheName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var emoji = guild.Emoji("wave");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildEmojiAsync(guild.Id, emoji, o => o.Name = "a-b", cancellationToken: Ct)
        );

        Assert.Equal("STRING_TYPE_REGEX", Assert.Single(FieldErrors(exception, "name")).Code);
        Assert.Equal("wave", (await rest.GetGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity(Delete)]
    [Parity("10014")]
    public async Task DeleteGuildEmojiAsync_Existing_RemovesItAndKeepsItsReactions()
    {
        // 204, then 404 10014 (observed, UR-078); a reaction keeps the name it was created with (hypothesis, UR-077).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var message = general.Message("hello", guild.Member("alice"));
        var emoji = guild.Emoji("wave");
        using var rest = discord.CreateRestClient();
        await rest.AddMessageReactionAsync(general.Id, message, new("wave", emoji), cancellationToken: Ct);

        await rest.DeleteGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);
        var read = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct));
        var again = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct));

        AssertError(read, HttpStatusCode.NotFound, 10014);
        AssertError(again, HttpStatusCode.NotFound, 10014);
        Assert.Empty(await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct));
        var reaction = Assert.Single((await rest.GetMessageAsync(general.Id, message, cancellationToken: Ct)).Reactions);
        Assert.Equal(("wave", (ulong?)emoji), (reaction.Emoji.Name, reaction.Emoji.Id));
    }

    [Fact]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("10014")]
    public async Task GuildEmojiRoutes_EmojiOfAnotherOwner_Return10014()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Other").Emoji("elsewhere");
        var application = discord.Seed.ApplicationEmoji("app");
        using var rest = discord.CreateRestClient();

        foreach (var id in new[] { elsewhere, application, 424242UL })
        {
            var read = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojiAsync(guild.Id, id, cancellationToken: Ct));
            var modify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildEmojiAsync(guild.Id, id, o => o.Name = "new_name", cancellationToken: Ct)
            );
            var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildEmojiAsync(guild.Id, id, cancellationToken: Ct));

            Assert.All([read, modify, delete], error => AssertError(error, HttpStatusCode.NotFound, 10014));
        }
    }

    [Fact]
    [Parity(Create)]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GuildEmojiRoutes_UnknownGuildOrGuildWithoutTheBot_JudgeTheBodyThenTheAccess()
    {
        // The order of a sub-resource of a guild is extrapolated from the two observed routes (UR-001, UR-019, to confirm in UR-132).
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var emoji = elsewhere.Emoji("wave");
        using var rest = discord.CreateRestClient();

        foreach (var (guildId, status, code) in new[] { (424242UL, 404, 10004), (elsewhere.Id, 403, 50001) })
        {
            var create = await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateGuildEmojiAsync(guildId, new GuildEmojiProperties("wave", PngImage), cancellationToken: Ct)
            );
            var read = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojiAsync(guildId, emoji, cancellationToken: Ct));
            var modify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildEmojiAsync(guildId, emoji, o => o.Name = "new_name", cancellationToken: Ct)
            );
            var delete = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildEmojiAsync(guildId, emoji, cancellationToken: Ct));
            var invalidCreate = await Assert.ThrowsAsync<RestException>(() =>
                rest.SendRequestAsync(HttpMethod.Post, Json("{}"), $"/guilds/{guildId}/emojis", cancellationToken: Ct)
            );
            var invalidModify = await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyGuildEmojiAsync(guildId, emoji, o => o.Name = "a-b", cancellationToken: Ct)
            );

            Assert.All([create, read, modify, delete], error => AssertError(error, (HttpStatusCode)status, code));
            Assert.All([invalidCreate, invalidModify], error => AssertError(error, HttpStatusCode.BadRequest, 50035));
        }
    }

    [Fact]
    [Parity(Create)]
    [Parity(Delete)]
    [Parity("http:401")]
    public async Task GuildEmojiRoutes_WithoutCredentials_Return401()
    {
        using var harness = CreateRealRoutesHarness();
        var guild = harness.Context.State.CreateGuild(new CreateGuildInput("Test", WithBot: true)).Value.Guild;
        using var anonymous = harness.CreateClient(rawToken: null);

        var create = await Assert.ThrowsAsync<RestException>(() =>
            anonymous.CreateGuildEmojiAsync(guild.Id, new GuildEmojiProperties("wave", PngImage), cancellationToken: Ct)
        );
        var delete = await Assert.ThrowsAsync<RestException>(() => anonymous.DeleteGuildEmojiAsync(guild.Id, 1, cancellationToken: Ct));

        AssertError(create, HttpStatusCode.Unauthorized, 0);
        AssertError(delete, HttpStatusCode.Unauthorized, 0);
    }

    [Fact]
    [Parity(Get)]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteRoleAsync_RoleOfAnEmoji_RemovesItFromTheEmoji()
    {
        // Hypothesis (UR-081).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var kept = guild.Role("kept");
        var deleted = guild.Role("deleted");
        var emoji = guild.Emoji("wave", options: new() { Roles = [deleted, kept] });
        using var rest = discord.CreateRestClient();

        await rest.DeleteGuildRoleAsync(guild.Id, deleted, cancellationToken: Ct);

        Assert.Equal([kept], (await rest.GetGuildEmojiAsync(guild.Id, emoji, cancellationToken: Ct)).AllowedRoles!);
    }

    private static StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");
}
