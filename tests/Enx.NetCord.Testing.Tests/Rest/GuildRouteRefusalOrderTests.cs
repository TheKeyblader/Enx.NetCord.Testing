using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The order of the refusals of the routes under <c>/guilds/{guild_id}</c> (ADR 0005, amendment 05I), through the real NetCord
/// <see cref="RestClient"/>: the form of the path and of the query first; then, for the guild itself, the access before the body, and for
/// its sub-resources the body before the access. The emoji and sticker routes are also covered by their own tests.
/// </summary>
/// <remarks>
/// Observed on Discord, and nothing more: <c>PATCH /guilds/{guild_id}</c> with <c>{"name":""}</c> answers <c>10004</c>, and
/// <c>POST …/channels</c> with the same body on a guild without the bot answers <c>50035</c> (UR-001);
/// <c>PATCH …/members/{user_id}</c> with an invalid timeout answers <c>50035</c> before <c>10004</c> (UR-019). The order of every other
/// sub-resource, and of the path and the query under a guild, is extrapolated (to confirm, UR-132). <c>{user}</c> is an existing user; a
/// user that does not exist answers <c>10013</c> before the guild and the body on <c>GET</c> and <c>PATCH …/members/{user_id}</c>
/// (observed, UR-019).
/// </remarks>
public sealed class GuildRouteRefusalOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The guild itself: the access before the body ---------------------------------------------------------------------------------

    [Theory]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("PATCH /guilds/{guild_id}")]
    [Parity("10004")]
    [InlineData("GET", null)]
    [InlineData("PATCH", """{"name":""}""")]
    [InlineData("PATCH", "{")]
    [InlineData("PATCH", "[]")]
    public async Task GuildItself_UnknownOrWithoutTheBot_Return10004BeforeTheBody(string method, string? body)
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await FailAsync(rest, method, "/guilds/1", body);
        var hidden = await FailAsync(rest, method, $"/guilds/{elsewhere.Id}", body);

        Assert.Equal((HttpStatusCode.NotFound, 10004), (unknown.StatusCode, unknown.Error!.Code));
        Assert.Equal((HttpStatusCode.NotFound, 10004), (hidden.StatusCode, hidden.Error!.Code));
    }

    // --- The sub-resources: the body before the access --------------------------------------------------------------------------------

    [Theory]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("PATCH /guilds/{guild_id}/channels")]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/@me")]
    [Parity("POST /guilds/{guild_id}/members-search")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("10004")]
    [Parity("50001")]
    [Parity("50035")]
    [InlineData("POST", "/channels", """{"name":""}""", """{"name":"general"}""", false)]
    [InlineData("PATCH", "/channels", "{}", """[{"id":"1","position":1}]""", false)]
    [InlineData("POST", "/roles", """{"color":"x"}""", "{}", false)]
    [InlineData("PATCH", "/roles", "{}", """[{"id":"1","position":1}]""", false)]
    [InlineData("PATCH", "/roles/1", """{"color":"x"}""", """{"name":"x"}""", false)]
    [InlineData("PATCH", "/members/@me", """{"nick":"0123456789012345678901234567890123"}""", """{"nick":"x"}""", false)]
    [InlineData("POST", "/members-search", """{"limit":0}""", "{}", false)]
    [InlineData("PATCH", "/members/{user}", """{"communication_disabled_until":"tomorrow"}""", """{"nick":"x"}""", true)]
    [InlineData("PUT", "/members/{user}", "{}", """{"access_token":"token"}""", true)]
    [InlineData("PUT", "/bans/{user}", """{"delete_message_seconds":-1}""", "{}", false)]
    [InlineData("POST", "/bulk-ban", "{}", """{"user_ids":["1"]}""", false)]
    [InlineData("POST", "/auto-moderation/rules", "{}", """{"name":"x","event_type":1,"trigger_type":1,"actions":[{"type":1}]}""", false)]
    [InlineData("PATCH", "/auto-moderation/rules/1", """{"name":""}""", """{"name":"x"}""", false)]
    public async Task SubResourcesWithABody_UnknownOrWithoutTheBot_JudgeTheBodyThenTheAccess(
        string method,
        string suffix,
        string invalidBody,
        string validBody,
        bool hidden
    )
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        suffix = WithUser(suffix, discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        foreach (var guildId in new[] { 1UL, elsewhere.Id })
        {
            var invalid = await FailAsync(rest, method, $"/guilds/{guildId}{suffix}", invalidBody);
            var notJson = await FailAsync(rest, method, $"/guilds/{guildId}{suffix}", "{");

            Assert.Equal((HttpStatusCode.BadRequest, 50035), (invalid.StatusCode, invalid.Error!.Code));
            Assert.Equal((HttpStatusCode.BadRequest, 50109), (notJson.StatusCode, notJson.Error!.Code));
        }

        await AssertAccessAsync(rest, method, elsewhere.Id, suffix, validBody, hidden);
    }

    [Theory]
    [Parity("GET /guilds/{guild_id}/preview")]
    [Parity("GET /guilds/{guild_id}/channels")]
    [Parity("GET /guilds/{guild_id}/members")]
    [Parity("GET /guilds/{guild_id}/members/search")]
    [Parity("GET /guilds/{guild_id}/members/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}")]
    [Parity("GET /guilds/{guild_id}/roles")]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    [Parity("GET /guilds/{guild_id}/invites")]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("GET /guilds/{guild_id}/stickers")]
    [Parity("10004")]
    [Parity("50001")]
    [InlineData("GET", "/preview", true)]
    [InlineData("GET", "/channels", false)]
    [InlineData("GET", "/members", false)]
    [InlineData("GET", "/members/search?query=a", true)]
    [InlineData("GET", "/members/{user}", true)]
    [InlineData("DELETE", "/members/{user}", false)]
    [InlineData("PUT", "/members/{user}/roles/1", true)]
    [InlineData("DELETE", "/members/{user}/roles/1", false)]
    [InlineData("GET", "/roles", true)]
    [InlineData("GET", "/roles/1", false)]
    [InlineData("DELETE", "/roles/1", false)]
    [InlineData("GET", "/bans", false)]
    [InlineData("GET", "/bans/{user}", false)]
    [InlineData("DELETE", "/bans/{user}", false)]
    [InlineData("GET", "/invites", false)]
    [InlineData("GET", "/emojis", false)]
    [InlineData("GET", "/stickers", false)]
    [InlineData("GET", "/auto-moderation/rules", false)]
    [InlineData("GET", "/auto-moderation/rules/1", false)]
    [InlineData("DELETE", "/auto-moderation/rules/1", false)]
    public async Task SubResourcesWithoutABody_UnknownOrWithoutTheBot_ReturnTheAccessError(string method, string suffix, bool hidden)
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        suffix = WithUser(suffix, discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        await AssertAccessAsync(rest, method, elsewhere.Id, suffix, null, hidden);
    }

    // --- The user of a member before the guild and the body (UR-019) -----------------------------------------------------------------

    [Theory]
    [Parity("GET /guilds/{guild_id}/members/{user_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("10013")]
    [InlineData("GET", null)]
    [InlineData("PATCH", """{"nick":"x"}""")]
    [InlineData("PATCH", """{"nick":123}""")]
    [InlineData("PATCH", """{"communication_disabled_until":"tomorrow"}""")]
    [InlineData("PATCH", "{")]
    public async Task MemberRoutes_UserThatDoesNotExist_Return10013BeforeTheGuildAndTheBody(string method, string? body)
    {
        // UR-019: observed in the guild of the bot and in a guild without it, with a body of valid JSON and a wrong type. The unknown guild
        // is extrapolated, and so is 10013 before an unreadable body ("{", otherwise 50109): to confirm (UR-237).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        foreach (var guildId in new[] { guild.Id, elsewhere.Id, 1UL })
        {
            var refused = await FailAsync(rest, method, $"/guilds/{guildId}/members/1", body);

            Assert.Equal((HttpStatusCode.NotFound, 10013), (refused.StatusCode, refused.Error!.Code));
        }
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("10013")]
    public async Task ModifyMember_UserThatDoesNotExist_LeavesTheInterceptionRuleArmed()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(
            "PATCH /guilds/{guild_id}/members/{user_id}",
            RestEffect.Error(HttpStatusCode.InternalServerError)
        );

        var unknown = await FailAsync(rest, "PATCH", $"/guilds/{guild.Id}/members/1", """{"nick":"x"}""");
        var injected = await FailAsync(rest, "PATCH", $"/guilds/{guild.Id}/members/{alice}", """{"nick":"x"}""");

        Assert.Equal(10013, unknown.Error!.Code);
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
    }

    // --- The form of the path and of the query before the body and the access ---------------------------------------------------------

    [Theory]
    [Parity("GET /guilds/{guild_id}")]
    [Parity("GET /guilds/{guild_id}/members")]
    [Parity("GET /guilds/{guild_id}/members/search")]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("50035")]
    [InlineData("/guilds/1", "?with_counts=x", "with_counts")]
    [InlineData("/guilds/1/members", "?limit=abc", "limit")]
    [InlineData("/guilds/1/members/search", "", "query")]
    [InlineData("/guilds/1/bans", "?limit=abc", "limit")]
    public async Task ListRoutes_InvalidQueryOnAnUnknownGuild_Return50035(string path, string query, string parameter)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route(path), query, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal([parameter], ErrorKeys(discord));
    }

    [Theory]
    [Parity("GET /guilds/{guild_id}/members")]
    [Parity("GET /guilds/{guild_id}/members/search")]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("50035")]
    [InlineData("/guilds/abc/members")]
    [InlineData("/guilds/abc/members/search")]
    [InlineData("/guilds/abc/bans")]
    public async Task ListRoutes_MalformedIdAndInvalidQuery_ReportOnlyThePath(string path)
    {
        // UR-160 (observed on a channel route, extrapolated here): the query is only read for a valid path.
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route(path), "?limit=abc", cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(["guild_id"], ErrorKeys(discord));
    }

    [Theory]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50035")]
    [InlineData("PATCH", "/guilds/abc/roles/def", """{"color":"x"}""", "role_id")]
    [InlineData("PATCH", "/guilds/abc/members/def", "{", "user_id")]
    [InlineData("PUT", "/guilds/abc/bans/def", """{"delete_message_seconds":-1}""", "user_id")]
    public async Task SubResources_MalformedIds_AreReportedTogetherWithoutTheBody(string method, string path, string body, string second)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, method, path, body);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "guild_id")).Code);
        Assert.Equal(["guild_id", second], ErrorKeys(discord));
    }

    [Theory]
    [Parity("GET /guilds/{guild_id}/members/{user_id}")]
    [Parity("PATCH /guilds/{guild_id}/members/{user_id}")]
    [Parity("50035")]
    [InlineData("GET", null)]
    [InlineData("PATCH", """{"nick":"x"}""")]
    public async Task MemberRoutes_MalformedGuildIdAndUserThatDoesNotExist_Return50035(string method, string? body)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, method, "/guilds/abc/members/1", body);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(["guild_id"], ErrorKeys(discord));
    }

    // --- Interception ------------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity("POST /guilds/{guild_id}/channels")]
    [Parity("50001")]
    public async Task Intercept_RequestRefusedByTheAccessAfterTheBody_LeavesTheRuleArmed()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept("POST /guilds/{guild_id}/channels", RestEffect.Error(HttpStatusCode.InternalServerError));

        var denied = await FailAsync(rest, "POST", $"/guilds/{elsewhere.Id}/channels", """{"name":"general"}""");
        var injected = await FailAsync(rest, "POST", $"/guilds/{guild.Id}/channels", """{"name":"general"}""");

        Assert.Equal(50001, denied.Error!.Code);
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
    }

    private static async Task AssertAccessAsync(RestClient rest, string method, ulong elsewhere, string suffix, string? body, bool hidden)
    {
        var unknown = await FailAsync(rest, method, "/guilds/1" + suffix, body);
        var withoutBot = await FailAsync(rest, method, $"/guilds/{elsewhere}{suffix}", body);

        Assert.Equal((HttpStatusCode.NotFound, 10004), (unknown.StatusCode, unknown.Error!.Code));
        Assert.Equal(
            hidden ? (HttpStatusCode.NotFound, 10004) : (HttpStatusCode.Forbidden, 50001),
            (withoutBot.StatusCode, withoutBot.Error!.Code)
        );
    }

    private static string WithUser(string suffix, ulong userId) =>
        suffix.Replace("{user}", userId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    private static IEnumerable<string> ErrorKeys(FakeDiscord discord) =>
        discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors").EnumerateObject().Select(field => field.Name);

    // The path is already built: NetCord takes it as a route without arguments.
    private static FormattableString Route(string path) => FormattableStringFactory.Create(path);

    // A query written in the path is split off: NetCord takes it apart from the route.
    private static async Task<RestException> FailAsync(RestClient rest, string method, string path, string? body) =>
        await Assert.ThrowsAsync<RestException>(async () =>
        {
            var verb = new HttpMethod(method);
            var queryStart = path.IndexOf('?', StringComparison.Ordinal);
            var route = queryStart < 0 ? path : path[..queryStart];
            var query = queryStart < 0 ? null : path[queryStart..];
            if (body is null)
            {
                await using var empty = await rest.SendRequestAsync(verb, Route(route), query, cancellationToken: Ct);
            }
            else
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                await using var stream = await rest.SendRequestAsync(verb, content, Route(route), query, cancellationToken: Ct);
            }
        });
}
