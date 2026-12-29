using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Channels.ChannelsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The order of the refusals of the message, pin, reaction and typing routes under <c>/channels/{channel_id}</c> (ADR 0005, amendments 05C
/// and 05I), through the real NetCord <see cref="RestClient"/>: the form of the path and of the query, then the channel and the access, then
/// the form of the body, then the message, then the emoji. The recipient routes are covered by <c>GroupDmRecipientTests</c>.
/// </summary>
/// <remarks>
/// Observed on Discord, and nothing more: <c>POST …/messages</c> with the body <c>{}</c> answers <c>10003</c> and <c>50001</c> before
/// <c>50006</c> (UR-011); <c>GET …/messages</c> judges the query before the channel (UR-011); <c>PUT …/reactions/{emoji_name}/@me</c> judges
/// the message ID before the channel, and answers <c>10003</c> and <c>10008</c> before the emoji (UR-014);
/// <c>PATCH /channels/{channel_id}</c> answers <c>10003</c> before <c>50109</c>, and <c>10003</c> and <c>50001</c> before the <c>50035</c>
/// of the body (UR-004). The rest is extrapolated (E1, E3, E4, E7).
/// </remarks>
public sealed class ChannelRouteRefusalOrderTests
{
    private const string ListMessages = "GET /channels/{channel_id}/messages";
    private const string CreateMessage = "POST /channels/{channel_id}/messages";
    private const string BulkDelete = "POST /channels/{channel_id}/messages/bulk-delete";
    private const string GetMessage = "GET /channels/{channel_id}/messages/{message_id}";
    private const string EditMessage = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string DeleteMessage = "DELETE /channels/{channel_id}/messages/{message_id}";
    private const string Crosspost = "POST /channels/{channel_id}/messages/{message_id}/crosspost";
    private const string ListPins = "GET /channels/{channel_id}/messages/pins";
    private const string Pin = "PUT /channels/{channel_id}/messages/pins/{message_id}";
    private const string Unpin = "DELETE /channels/{channel_id}/messages/pins/{message_id}";
    private const string ClearAll = "DELETE /channels/{channel_id}/messages/{message_id}/reactions";
    private const string ListReactions = "GET /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}";
    private const string ClearEmoji = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}";
    private const string AddOwn = "PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me";
    private const string RemoveOwn = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me";
    private const string RemoveUser = "DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/{user_id}";
    private const string Typing = "POST /channels/{channel_id}/typing";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // --- The channel and the access come before the body, the message and the emoji ----------------------------------------------------

    [Theory]
    [Parity(ListMessages)]
    [Parity(CreateMessage)]
    [Parity(BulkDelete)]
    [Parity(GetMessage)]
    [Parity(EditMessage)]
    [Parity(DeleteMessage)]
    [Parity(Crosspost)]
    [Parity("10003")]
    [Parity("50001")]
    [InlineData("GET", "/messages", null)]
    [InlineData("POST", "/messages", "{}")]
    [InlineData("POST", "/messages", "{")]
    [InlineData("POST", "/messages/bulk-delete", """{"messages":[]}""")]
    [InlineData("GET", "/messages/1", null)]
    [InlineData("PATCH", "/messages/1", "[]")]
    [InlineData("DELETE", "/messages/1", null)]
    [InlineData("POST", "/messages/1/crosspost", null)]
    public Task MessageRoutes_UnknownOrUnreachableChannel_AnswerTheChannelErrorBeforeAnythingElse(
        string method,
        string suffix,
        string? body
    ) => AssertChannelErrorsAsync(method, suffix, body);

    [Theory]
    [Parity(ListPins)]
    [Parity(Pin)]
    [Parity(Unpin)]
    [Parity(Typing)]
    [Parity("10003")]
    [Parity("50001")]
    [InlineData("GET", "/messages/pins", null)]
    [InlineData("PUT", "/messages/pins/1", null)]
    [InlineData("DELETE", "/messages/pins/1", null)]
    [InlineData("POST", "/typing", null)]
    public Task PinAndTypingRoutes_UnknownOrUnreachableChannel_AnswerTheChannelErrorBeforeAnythingElse(
        string method,
        string suffix,
        string? body
    ) => AssertChannelErrorsAsync(method, suffix, body);

    [Theory]
    [Parity(ClearAll)]
    [Parity(ListReactions)]
    [Parity(ClearEmoji)]
    [Parity(AddOwn)]
    [Parity(RemoveOwn)]
    [Parity(RemoveUser)]
    [Parity("10003")]
    [Parity("50001")]
    [InlineData("DELETE", "/messages/1/reactions", null)]
    [InlineData("GET", "/messages/1/reactions/abc", null)]
    [InlineData("DELETE", "/messages/1/reactions/abc", null)]
    [InlineData("PUT", "/messages/1/reactions/abc/@me", null)]
    [InlineData("DELETE", "/messages/1/reactions/abc/@me", null)]
    [InlineData("DELETE", "/messages/1/reactions/abc/1", null)]
    public Task ReactionRoutes_UnknownOrUnreachableChannel_AnswerTheChannelErrorBeforeAnythingElse(
        string method,
        string suffix,
        string? body
    ) => AssertChannelErrorsAsync(method, suffix, body);

    [Theory]
    [Parity("GET /channels/{channel_id}/thread-members")]
    [Parity("GET /channels/{channel_id}/thread-members/{user_id}")]
    [Parity("PUT /channels/{channel_id}/thread-members/{user_id}")]
    [Parity("DELETE /channels/{channel_id}/thread-members/{user_id}")]
    [Parity("PUT /channels/{channel_id}/thread-members/@me")]
    [Parity("DELETE /channels/{channel_id}/thread-members/@me")]
    [Parity("10003")]
    [Parity("50001")]
    [InlineData("GET", "/thread-members", null)]
    [InlineData("GET", "/thread-members/1", null)]
    [InlineData("PUT", "/thread-members/1", null)]
    [InlineData("DELETE", "/thread-members/1", null)]
    [InlineData("PUT", "/thread-members/@me", null)]
    [InlineData("DELETE", "/thread-members/@me", null)]
    public Task ThreadMemberRoutes_UnknownOrUnreachableChannel_AnswerTheChannelErrorBeforeAnythingElse(
        string method,
        string suffix,
        string? body
    ) => AssertChannelErrorsAsync(method, suffix, body);

    // --- The form of the IDs of the path comes before the channel (UR-014, E7) ---------------------------------------------------------

    [Theory]
    [Parity(GetMessage)]
    [Parity(EditMessage)]
    [Parity(DeleteMessage)]
    [Parity(Crosspost)]
    [Parity(Pin)]
    [Parity(Unpin)]
    [Parity(ClearAll)]
    [Parity(ListReactions)]
    [Parity(ClearEmoji)]
    [Parity(AddOwn)]
    [Parity(RemoveOwn)]
    [Parity(RemoveUser)]
    [Parity("50035")]
    [InlineData("GET", "/messages/abc", null)]
    [InlineData("PATCH", "/messages/abc", """{"content":true}""")]
    [InlineData("DELETE", "/messages/abc", null)]
    [InlineData("POST", "/messages/abc/crosspost", null)]
    [InlineData("PUT", "/messages/pins/abc", null)]
    [InlineData("DELETE", "/messages/pins/abc", null)]
    [InlineData("DELETE", "/messages/abc/reactions", null)]
    [InlineData("GET", "/messages/abc/reactions/x", null)]
    [InlineData("DELETE", "/messages/abc/reactions/x", null)]
    [InlineData("PUT", "/messages/abc/reactions/x/@me", null)]
    [InlineData("DELETE", "/messages/abc/reactions/x/@me", null)]
    [InlineData("DELETE", "/messages/abc/reactions/x/1", null)]
    public async Task ChannelRoutes_MalformedMessageIdUnderAnUnknownChannel_Return50035AloneForThePath(
        string method,
        string suffix,
        string? body
    )
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, method, "/channels/1" + suffix, body);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "message_id")).Code);
        Assert.False(HasFieldError(exception, "content"));
    }

    [Fact]
    [Parity(RemoveUser)]
    [Parity("50035")]
    public async Task RemoveUserReaction_MalformedUserIdUnderAnUnknownChannel_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, "DELETE", "/channels/1/messages/2/reactions/x/def", null);

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "user_id")).Code);
    }

    // --- The form of the query comes before the channel (UR-011, E4) -----------------------------------------------------------------

    [Theory]
    [Parity(ListMessages)]
    [Parity(ListPins)]
    [Parity(ListReactions)]
    [Parity("50035")]
    [InlineData("/messages")]
    [InlineData("/messages/pins")]
    [InlineData("/messages/1/reactions/abc")]
    public async Task ListRoutes_InvalidQueryOnAnUnknownChannel_Return50035(string suffix)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route("/channels/1" + suffix), "?limit=abc", cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "limit")).Code);
    }

    [Fact]
    [Parity(ListReactions)]
    [Parity("50035")]
    public async Task GetReactions_MalformedMessageIdAndInvalidQuery_ReportsOnlyThePath()
    {
        // UR-160 (observed 2026-12-27 on this route, extrapolated to the others): the query is only read for a valid path.
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route("/channels/1/messages/abc/reactions/x"), "?limit=abc", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "message_id")).Code);
        var tree = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors");
        Assert.Equal(["message_id"], tree.EnumerateObject().Select(field => field.Name));
    }

    [Theory]
    [Parity("50035")]
    // Routes without a scope read their path and query in their validator: the same rule (UR-160, extrapolated).
    [InlineData("GET", "/applications/abc/commands", "?with_localizations=abc", "application_id")]
    [InlineData("GET", "/webhooks/abc/token/messages/@original", "?thread_id=abc", "webhook_id")]
    [InlineData("POST", "/interactions/abc/token/callback", "?with_response=abc", "interaction_id")]
    [InlineData("POST", "/webhooks/abc/token", "?wait=abc", "webhook_id")]
    [InlineData("PATCH", "/webhooks/abc/token/messages/@original", "?thread_id=abc", "webhook_id")]
    public async Task UnscopedRoutes_MalformedIdAndInvalidQuery_ReportOnlyThePath(
        string method,
        string path,
        string query,
        string parameter
    )
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(new HttpMethod(method), Route(path), query, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        var tree = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors");
        Assert.Equal([parameter], tree.EnumerateObject().Select(field => field.Name));
    }

    [Fact]
    [Parity(ListReactions)]
    [Parity("50035")]
    public async Task GetReactions_MalformedMessageIdAndOutOfBoundsLimit_ReportsOnlyTheMessageId()
    {
        // A conversion error cuts the constraints of the other parameters (UR-074, extrapolated here).
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var bound = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route("/channels/1/messages/2/reactions/x"), "?limit=0", cancellationToken: Ct)
        );
        var cut = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route("/channels/1/messages/abc/reactions/x"), "?limit=0", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(bound, "limit")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(cut, "message_id")).Code);
        Assert.False(HasFieldError(cut, "limit"));
    }

    // --- The message comes before the emoji (UR-014, E3) -----------------------------------------------------------------------------

    [Theory]
    [Parity(AddOwn)]
    [Parity(ListReactions)]
    [Parity(ClearEmoji)]
    [Parity(RemoveOwn)]
    [Parity(RemoveUser)]
    [Parity("10008")]
    [InlineData("PUT", "/reactions/abc/@me")]
    [InlineData("GET", "/reactions/abc")]
    [InlineData("DELETE", "/reactions/abc")]
    [InlineData("DELETE", "/reactions/abc/@me")]
    [InlineData("DELETE", "/reactions/abc/1")]
    public async Task ReactionRoutes_UnknownMessageAndSegmentThatIsNoEmoji_Return10008(string method, string suffix)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, method, $"/channels/{general.Id}/messages/424242{suffix}", null);

        Assert.Equal((HttpStatusCode.NotFound, 10008), (exception.StatusCode, exception.Error!.Code));
    }

    private static async Task AssertChannelErrorsAsync(string method, string suffix, string? body)
    {
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var unknown = await FailAsync(rest, method, "/channels/1" + suffix, body);
        var denied = await FailAsync(rest, method, $"/channels/{hidden.Id}{suffix}", body);

        Assert.Equal((HttpStatusCode.NotFound, 10003), (unknown.StatusCode, unknown.Error!.Code));
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (denied.StatusCode, denied.Error!.Code));
    }

    // The path is already built: NetCord takes it as a route without arguments.
    private static FormattableString Route(string path) => FormattableStringFactory.Create(path);

    private static async Task<RestException> FailAsync(RestClient rest, string method, string path, string? body) =>
        await Assert.ThrowsAsync<RestException>(async () =>
        {
            var verb = new HttpMethod(method);
            if (body is null)
            {
                await using var empty = await rest.SendRequestAsync(verb, Route(path), cancellationToken: Ct);
            }
            else
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                await using var stream = await rest.SendRequestAsync(verb, content, Route(path), cancellationToken: Ct);
            }
        });
}
