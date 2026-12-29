using System.Net;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class ProbeHttpHandlerTests
{
    private static readonly string BotToken = FakeTokens.Bot();

    private sealed class Rig
    {
        public Rig(Func<HttpRequestMessage, HttpResponseMessage> respond, int budget = InvalidResponseBudget.DefaultLimit)
        {
            Time = new DelayClock(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
            Journal = new MemoryJournal(time: Time);
            var configuration = Ids.Configuration();
            Runtime = new RestRuntime(
                Journal.Redactor,
                new ProbeCredentials(Journal.Redactor, BotToken),
                TargetPolicy.From(configuration),
                "DiscordBot (https://example.com, 1.0.0)"
            )
            {
                Journal = Journal.Writer,
                Budget = new InvalidResponseBudget(budget),
            };
            Stub = new StubHandler(respond);
            Handler = new ProbeHttpHandler(Stub, Runtime, Time);
            Transport = new HandlerRestTransport(new HttpMessageInvoker(Handler));
        }

        public DelayClock Time { get; }

        public MemoryJournal Journal { get; }

        public RestRuntime Runtime { get; }

        public StubHandler Stub { get; }

        public ProbeHttpHandler Handler { get; }

        public HandlerRestTransport Transport { get; }

        public Task<ProbeRestResponse> SendAsync(ProbeRestRequest request) =>
            Transport.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static ProbeRestRequest Get(
        string path,
        string step = "1",
        bool expect429 = false,
        ProbeAuth auth = ProbeAuth.Bot,
        int[]? expected = null,
        bool cleanup = false
    ) => new(HttpMethod.Get, path, path, [], [], null, auth, step, expect429, expected?.ToHashSet(), cleanup);

    private static HttpResponseMessage Ok() => StubHandler.Reply(HttpStatusCode.OK, "{}");

    [Fact]
    public async Task SendAsync_Request_CarriesTheBotCredentialsAndTheNeutralUserAgent_ButTheJournalHasNeitherToken()
    {
        var rig = new Rig(_ => Ok());

        var response = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.Equal(200, response.Status);
        var seen = Assert.Single(rig.Stub.Seen);
        Assert.Equal("Bot " + BotToken, seen.Headers.GetValues("Authorization").Single());
        Assert.Equal("DiscordBot (https://example.com, 1.0.0)", seen.Headers.UserAgent.ToString());
        Assert.Equal($"https://discord.com/api/v10/channels/{Ids.CH1}", seen.RequestUri!.ToString());
        Assert.DoesNotContain(BotToken, rig.Journal.Text);
        Assert.DoesNotContain("uthorization", rig.Journal.Text);
        Assert.Equal("bot", rig.Journal.Of("rest").Single()["auth"]!.GetValue<string>());
    }

    // MP-UR088: the invites that were there before the run reach neither the caller nor the journal, and no code is written in clear.
    [Fact]
    public async Task SendAsync_ListOfInvites_KeepsThoseOfTheRunOnly_WithTheirCodeMasked()
    {
        var channel = "700000000000000001";
        var rig = new Rig(_ =>
            StubHandler.Reply(
                HttpStatusCode.OK,
                """[{"code":"theirCode1","channel":{"id":"700000000000000002"}},{"code":"ownCode123","channel":{"id":"700000000000000001"}}]"""
            )
        );
        rig.Runtime.Policy.Record(HttpMethod.Post, $"/guilds/{Ids.G1}/channels", GuardPayload.Of("{}"), null, $$"""{"id":"{{channel}}"}""");

        var response = await rig.SendAsync(Get($"/guilds/{Ids.G1}/invites"));

        Assert.DoesNotContain("theirCode1", response.BodyText, StringComparison.Ordinal);
        Assert.Contains("ownCode123", response.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("theirCode1", rig.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("700000000000000002", rig.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("ownCode123", rig.Journal.Text, StringComparison.Ordinal);
        Assert.Contains("<redacted:invite#1>", rig.Journal.Text, StringComparison.Ordinal);
    }

    // A code of 7 characters cannot be registered: it is masked in the body and in the path, and the answer is left as it came.
    [Fact]
    public async Task SendAsync_ShortInviteCodeAndVanityCode_AreMaskedWhereTheySit()
    {
        var rig = new Rig(_ =>
            StubHandler.Reply(HttpStatusCode.OK, """{"code":"abc1234","guild":{"id":"1","vanity_url_code":"my-server"}}""")
        );

        // The route of a request is written with the labels of its holes, its path with their values.
        var response = await rig.SendAsync(
            new(HttpMethod.Get, "/invites/abc1234", "/invites/{code}", [], [], null, ProbeAuth.Bot, "1", false, null, false)
        );

        Assert.Contains("abc1234", response.BodyText, StringComparison.Ordinal);
        Assert.Contains("my-server", response.BodyText, StringComparison.Ordinal);
        Assert.DoesNotContain("abc1234", rig.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("my-server", rig.Journal.Text, StringComparison.Ordinal);
        var entry = Assert.Single(rig.Journal.Of("rest"));
        Assert.Equal("/invites/<redacted:invite>", entry["path"]!.GetValue<string>());
        Assert.Equal("<redacted:invite>", entry["response_body"]!["code"]!.GetValue<string>());
        Assert.Equal("<redacted:vanity-code>", entry["response_body"]!["guild"]!["vanity_url_code"]!.GetValue<string>());
    }

    [Fact]
    public async Task SendAsync_AuditLogChangeOfACode_IsMasked()
    {
        var body =
            """{"audit_log_entries":[{"changes":[{"key":"code","new_value":"abc1234"},{"key":"vanity_url_code","old_value":"my-server"}]}]}""";
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.OK, body));

        var response = await rig.SendAsync(Get("/guilds/1/audit-logs"));

        Assert.Equal(body, response.BodyText);
        Assert.DoesNotContain("abc1234", rig.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("my-server", rig.Journal.Text, StringComparison.Ordinal);
    }

    // The code of an error is a number, and an unset vanity code stays null: neither is rewritten.
    [Fact]
    public async Task SendAsync_AnErrorAndANullVanityCode_AreWrittenAsTheyCame()
    {
        var body = """{"code":10006,"message":"Unknown Invite","guild":{"vanity_url_code":null}}""";
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.NotFound, body));

        await rig.SendAsync(Get("/invites/abcdefgh12"));

        var entry = Assert.Single(rig.Journal.Of("rest"));
        Assert.Equal(body, entry["response_body"]!.ToJsonString());
    }

    [Fact]
    public async Task SendAsync_AuthNone_SendsNoAuthorizationHeader()
    {
        var rig = new Rig(_ => Ok());

        await rig.SendAsync(Get("/gateway", auth: ProbeAuth.None));

        Assert.False(rig.Stub.Seen.Single().Headers.Contains("Authorization"));
        Assert.Equal("none", rig.Journal.Of("rest").Single()["auth"]!.GetValue<string>());
    }

    [Fact]
    public async Task SendAsync_SecondBotWithoutItsToken_IsRefusedAndNothingIsSent()
    {
        var rig = new Rig(_ => Ok());

        var response = await rig.SendAsync(Get("/users/@me", auth: ProbeAuth.SecondBot));

        Assert.Equal(RestFailure.Refused, response.Failure);
        Assert.Empty(rig.Stub.Seen);
    }

    [Theory]
    [InlineData("https://evil.example/api/v10/users/@me")]
    [InlineData("http://discord.com/api/v10/users/@me")]
    [InlineData("https://discord.com/api/v9/users/@me")]
    [InlineData("https://discord.com/other/users/@me")]
    [InlineData("https://discord.com@evil.example/api/v10/users/@me")]
    [InlineData("https://discord.com:8443/api/v10/users/@me")]
    [InlineData("https://cdn.discord.com/api/v10/users/@me")]
    public async Task SendAsync_UriOutsideTheFrozenHost_IsRefusedBeforeAnythingIsSent(string uri)
    {
        var rig = new Rig(_ => Ok());
        using var message = new HttpRequestMessage(HttpMethod.Get, uri);
        message.Options.Set(ProbeHttpHandler.RequestKey, Get("/users/@me"));
        message.Options.Set(ProbeHttpHandler.OutcomeKey, new ProbeRequestOutcome());

        await Assert.ThrowsAsync<ProbeGuardException>(() =>
            new HttpMessageInvoker(rig.Handler).SendAsync(message, TestContext.Current.CancellationToken)
        );

        Assert.Empty(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_RequestNotDescribedByTheProbe_IsRefused()
    {
        var rig = new Rig(_ => Ok());
        using var message = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/users/@me");

        await Assert.ThrowsAsync<ProbeGuardException>(() =>
            new HttpMessageInvoker(rig.Handler).SendAsync(message, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task SendAsync_GuildOutsideTheWhitelist_IsRefusedAsAnUnsafeTarget()
    {
        var rig = new Rig(_ => Ok());

        var response = await rig.SendAsync(Get("/guilds/999999999999999999/channels"));

        Assert.Equal(RestFailure.Refused, response.Failure);
        Assert.Contains("whitelist", response.FailureReason);
        Assert.DoesNotContain("999999999999999999", response.FailureReason);
        Assert.Empty(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_ChannelThatIsNeitherConfiguredNorCreated_IsRefused_ButTheSentinelIsNot()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.NotFound, """{"code":10003,"message":"Unknown Channel"}"""));

        var stranger = await rig.SendAsync(Get("/channels/999999999999999999"));
        var sentinel = await rig.SendAsync(Get("/channels/1"));

        Assert.Equal(RestFailure.Refused, stranger.Failure);
        Assert.Equal(404, sentinel.Status);
    }

    [Fact]
    public async Task SendAsync_CreatedAndCapturedIds_AreAllowedOnceTheRunKnowsThem()
    {
        var rig = new Rig(_ => Ok());
        var created = "600000000000000001";
        Assert.Equal(RestFailure.Refused, (await rig.SendAsync(Get($"/channels/{created}"))).Failure);

        rig.Runtime.Policy.AllowCreated(created);

        Assert.Equal(200, (await rig.SendAsync(Get($"/channels/{created}"))).Status);
    }

    [Fact]
    public void Check_BanOrKick_NeverTargetsTheOperatorNorAnAccountOutsideUsers()
    {
        var policy = TargetPolicy.From(Ids.Configuration());
        policy.KnowBot(Ids.Bot);
        policy.AllowCaptured("700000000000000001");

        Assert.Throws<ProbeGuardException>(() => policy.Check(HttpMethod.Put, $"/guilds/{Ids.G1}/bans/{Ids.Operator}", null));
        Assert.Throws<ProbeGuardException>(() => policy.Check(HttpMethod.Delete, $"/guilds/{Ids.G1}/members/{Ids.Operator}", null));
        Assert.Throws<ProbeGuardException>(() => policy.Check(HttpMethod.Put, $"/guilds/{Ids.G1}/bans/700000000000000001", null));
        policy.Check(HttpMethod.Put, $"/guilds/{Ids.G1}/bans/{Ids.Second}", null);
        policy.Check(HttpMethod.Get, $"/guilds/{Ids.G1}/bans/{Ids.Operator}", null);
    }

    [Fact]
    public void Check_DirectMessage_IsOnlyOpenedWithAConfiguredAccount()
    {
        var policy = TargetPolicy.From(Ids.Configuration());
        policy.KnowBot(Ids.Bot);

        policy.Check(HttpMethod.Post, "/users/@me/channels", $$"""{"recipient_id":"{{Ids.Operator}}"}""");
        policy.Check(HttpMethod.Post, "/users/@me/channels", """{"recipient_id":"1"}""");
        Assert.Throws<ProbeGuardException>(() =>
            policy.Check(HttpMethod.Post, "/users/@me/channels", """{"recipient_id":"800000000000000001"}""")
        );
    }

    [Fact]
    public async Task SendAsync_429_IsWaitedForThroughTheClockAndReplayed()
    {
        var calls = 0;
        var rig = new Rig(_ =>
            ++calls == 1
                ? StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"message":"slow down","retry_after":1.5,"global":false}""")
                : Ok()
        );
        var started = rig.Time.GetUtcNow();

        var response = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));

        Assert.Equal(200, response.Status);
        Assert.Equal(2, response.Attempts);
        Assert.True(rig.Time.GetUtcNow() - started >= TimeSpan.FromSeconds(1.5));
        var wait = rig.Journal.Of("rest.wait").Single(e => e["cause"]!.GetValue<string>() == "429");
        Assert.Equal(1500, wait["wait_ms"]!.GetValue<long>());
        Assert.Equal([429, 200], rig.Journal.Of("rest").Select(e => e["status"]!.GetValue<int>()));
        Assert.Equal([1, 2], rig.Journal.Of("rest").Select(e => e["attempt"]!.GetValue<int>()));
        Assert.Equal(1, rig.Runtime.Budget.Count);
    }

    [Fact]
    public async Task SendAsync_RetryAfterHeader_IsUsedWhenTheBodyHasNone()
    {
        var calls = 0;
        var rig = new Rig(_ => ++calls == 1 ? StubHandler.Reply(HttpStatusCode.TooManyRequests, "not json", ("Retry-After", "2")) : Ok());

        await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));

        Assert.Equal(2000, rig.Journal.Of("rest.wait").Single(e => e["cause"]!.GetValue<string>() == "429")["wait_ms"]!.GetValue<long>());
    }

    [Fact]
    public async Task SendAsync_429ThreeTimesInARow_IsReplayedThreeTimesThenReportedAsRateLimited()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":0.5}"""));

        var response = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));

        Assert.Equal(RestFailure.RateLimited, response.Failure);
        Assert.Equal(4, response.Attempts);
        Assert.Equal(4, rig.Stub.Seen.Count);
        Assert.Equal(3, rig.Journal.Of("rest.wait").Count(e => e["cause"]!.GetValue<string>() == "429"));
    }

    [Fact]
    public async Task SendAsync_StepThatExpectsA429_GetsItAsAResultAndNeverReplaysIt()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":3,"global":false}"""));

        var response = await rig.SendAsync(Get($"/channels/{Ids.CH1}", expect429: true));

        Assert.Equal(429, response.Status);
        Assert.Equal(RestFailure.None, response.Failure);
        Assert.Single(rig.Stub.Seen);
        Assert.Empty(rig.Journal.Of("rest.wait"));
    }

    [Fact]
    public async Task SendAsync_RetryAfterBeyondThePatience_IsNotWaitedFor()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":3600}"""));

        var response = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.Equal(RestFailure.RateLimited, response.Failure);
        Assert.Single(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_RemainingZero_WaitsTheResetAfterBeforeTheNextRequestOnTheSameRoute()
    {
        var calls = 0;
        var rig = new Rig(_ =>
            ++calls == 1
                ? StubHandler.Reply(HttpStatusCode.OK, "{}", ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset-After", "2.0"))
                : Ok()
        );
        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var afterFirst = rig.Time.GetUtcNow();

        await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));

        Assert.True(rig.Time.GetUtcNow() - afterFirst >= TimeSpan.FromSeconds(2));
        Assert.Contains(rig.Journal.Of("rest.wait"), e => e["cause"]!.GetValue<string>() == "bucket");
    }

    // The roles of a guild share a bucket; two guilds do not.
    [Theory]
    [InlineData("/guilds/100000000000000001/roles/200000000000000001", "/guilds/100000000000000001/roles/200000000000000002", true)]
    [InlineData("/guilds/100000000000000001/roles/200000000000000001", "/guilds/100000000000000002/roles/200000000000000001", false)]
    [InlineData(
        "/channels/100000000000000001/messages/200000000000000001/reactions/%F0%9F%91%8D/@me",
        "/channels/100000000000000001/messages/200000000000000002/reactions/%E2%9D%A4/@me",
        true
    )]
    [InlineData("/channels/100000000000000001/messages", "/channels/100000000000000002/messages", false)]
    public async Task SendAsync_BucketSpent_IsSharedByTheRoutesThatDifferByAMinorParameterOnly(string first, string second, bool shared)
    {
        var calls = 0;
        var rig = new Rig(_ =>
            ++calls == 1
                ? StubHandler.Reply(HttpStatusCode.OK, "{}", ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset-After", "60"))
                : Ok()
        );
        rig.Runtime.Policy.AllowCaptured("100000000000000001");
        rig.Runtime.Policy.AllowCaptured("100000000000000002");
        rig.Runtime.Policy.AllowCaptured("200000000000000001");
        rig.Runtime.Policy.AllowCaptured("200000000000000002");
        await rig.SendAsync(Get(first));
        var started = rig.Time.GetUtcNow();

        var response = await rig.Time.CompleteAsync(rig.SendAsync(Get(second)));

        Assert.Equal(200, response.Status);
        Assert.Equal(shared, rig.Time.GetUtcNow() - started >= TimeSpan.FromSeconds(60));
    }

    private static List<string> Listen(Rig rig)
    {
        var lines = new List<string>();
        rig.Runtime.Notify = lines.Add;
        return lines;
    }

    // The case of UR-024: a creation quota announced 48 h away was waited for in silence.
    [Fact]
    public async Task SendAsync_429WithAWaitOfTwoDays_IsAnnounced_AndTheNextRequestOfTheRouteDoesNotLeave()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":172740,"global":false}"""));
        var lines = Listen(rig);
        var started = rig.Time.GetUtcNow();

        var refused = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var held = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.Equal(RestFailure.RateLimited, refused.Failure);
        Assert.Contains("47 h 59 min", refused.FailureReason);
        Assert.Equal(RestFailure.RateLimited, held.Failure);
        Assert.StartsWith("not sent:", held.FailureReason);
        Assert.Contains($"GET /channels/{Ids.CH1}", held.FailureReason);
        Assert.Single(rig.Stub.Seen);
        Assert.Equal(started, rig.Time.GetUtcNow());
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.StartsWith("[not waited]", line));
        Assert.All(rig.Journal.Of("rest.wait"), e => Assert.False(e["waited"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task SendAsync_BucketSpentForTwoDays_HoldsTheNextRequestOfTheRouteOnly()
    {
        var calls = 0;
        var rig = new Rig(_ =>
            ++calls == 1
                ? StubHandler.Reply(HttpStatusCode.OK, "{}", ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset-After", "172800"))
                : Ok()
        );
        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        var held = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));
        var other = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}")));

        Assert.Equal(RestFailure.RateLimited, held.Failure);
        Assert.Contains("48 h 0 min", held.FailureReason);
        Assert.Equal(200, other.Status);
        Assert.Equal(2, rig.Stub.Seen.Count);
    }

    [Fact]
    public async Task SendAsync_GlobalLimitBeyondTheCap_HoldsEveryRoute()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":3600,"global":true}"""));
        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        var held = await rig.SendAsync(Get($"/channels/{Ids.CH2}"));

        Assert.Equal(RestFailure.RateLimited, held.Failure);
        Assert.Contains("global limit", held.FailureReason);
        Assert.Single(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_WaitWithinTheCap_IsSaidWithItsDurationAndRoute_AndThePacingIsNot()
    {
        var calls = 0;
        var rig = new Rig(_ => ++calls == 1 ? StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":90}""") : Ok());
        var lines = Listen(rig);

        await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));
        await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}")));

        var line = Assert.Single(lines);
        Assert.StartsWith($"[wait] 1 min 30 s before GET /channels/{Ids.CH1} (429)", line);
    }

    [Fact]
    public async Task SendAsync_Cleanup_SitsThroughAWiderCapThanAStep()
    {
        var calls = 0;
        var rig = new Rig(_ =>
            ++calls == 1
                ? StubHandler.Reply(HttpStatusCode.OK, "{}", ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset-After", "600"))
                : Ok()
        );
        var lines = Listen(rig);
        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var started = rig.Time.GetUtcNow();

        var step = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var cleanup = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}", cleanup: true)));

        Assert.Equal(RestFailure.RateLimited, step.Failure);
        Assert.Equal(200, cleanup.Status);
        Assert.True(rig.Time.GetUtcNow() - started >= TimeSpan.FromMinutes(10));
        Assert.Contains(lines, line => line.StartsWith("[wait] 10 min 0 s", StringComparison.Ordinal));
    }

    // The cleanup of a run sends without a token that Ctrl+C cancels: the line must not promise that it stops.
    [Theory]
    [InlineData(true, "Ctrl+C stops the run")]
    [InlineData(false, "the cleanup goes on, Ctrl+C does not stop it")]
    public async Task SendAsync_Wait_SaysWhatCtrlCDoes(bool cancellable, string expected)
    {
        var calls = 0;
        var rig = new Rig(_ => ++calls == 1 ? StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":90}""") : Ok());
        var lines = Listen(rig);
        using var source = new CancellationTokenSource();
        var token = cancellable ? source.Token : CancellationToken.None;

        await rig.Time.CompleteAsync(rig.Transport.SendAsync(Get($"/channels/{Ids.CH1}", cleanup: !cancellable), token));

        Assert.EndsWith(expected, Assert.Single(lines));
    }

    [Fact]
    public async Task SendAsync_TwoRequests_AreSpacedByThePacing()
    {
        var rig = new Rig(_ => Ok());
        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var afterFirst = rig.Time.GetUtcNow();

        await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}")));

        Assert.True(rig.Time.GetUtcNow() - afterFirst >= TimeSpan.FromMilliseconds(250));
        Assert.Equal("pacing", rig.Journal.Of("rest.wait").Single()["cause"]!.GetValue<string>());
    }

    [Fact]
    public async Task SendAsync_ConcurrentCalls_AreSentOneAtATime()
    {
        var rig = new Rig(_ => Ok());

        var first = rig.SendAsync(Get($"/channels/{Ids.CH1}"));
        var second = rig.SendAsync(Get($"/channels/{Ids.CH2}"));
        await rig.Time.CompleteAsync(Task.WhenAll(first, second));

        Assert.Equal(1, rig.Stub.MaxInFlight);
        Assert.Equal(2, rig.Stub.Seen.Count);
    }

    [Fact]
    public async Task SendAsync_UnexpectedUnauthorized_StopsTheRun()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.Unauthorized, """{"message":"401: Unauthorized","code":0}"""));

        var error = await Assert.ThrowsAsync<ProbeAbortException>(() => rig.SendAsync(Get($"/users/@me")));

        Assert.Contains("401", error.Message);
    }

    [Fact]
    public async Task SendAsync_ExpectedUnauthorized_IsAResult()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.Unauthorized, """{"message":"Invalid Webhook Token","code":50027}"""));
        // The runner registers the secrets of a route before it builds the request.
        rig.Journal.Redactor.Register("abcdefgh", "webhook-token");

        var response = await rig.SendAsync(Get("/webhooks/1/abcdefgh", expected: [401, 404], auth: ProbeAuth.None));

        Assert.Equal(401, response.Status);
    }

    [Fact]
    public async Task SendAsync_BudgetOfInvalidResponses_StopsTheRunWhenSpent_ButNotTheCleanup()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.Forbidden, """{"message":"Missing Access","code":50001}"""), budget: 3);
        for (var i = 0; i < 2; i++)
        {
            await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}")));
        }

        await Assert.ThrowsAsync<ProbeAbortException>(() => rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}"))));
        await Assert.ThrowsAsync<ProbeAbortException>(() => rig.SendAsync(Get($"/channels/{Ids.CH2}")));
        var cleanup = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH2}", cleanup: true)));

        Assert.Equal(403, cleanup.Status);
        Assert.Equal(4, rig.Runtime.Budget.Count);
    }

    /// <summary>A handler that never answers: it only returns when its token is canceled.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        /// <summary>Completes once the handler hangs, with the token of the attempt it hangs on.</summary>
        public TaskCompletionSource<CancellationToken> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Reached.TrySetResult(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task SendAsync_AttemptThatNeverAnswers_TimesOutOnTheVirtualClockAndIsNotRetried()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
        var journal = new MemoryJournal(time: time);
        var hanging = new HangingHandler();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, BotToken),
            TargetPolicy.From(Ids.Configuration()),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = journal.Writer,
            AttemptTimeout = TimeSpan.FromSeconds(30),
        };
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(hanging, runtime, time)));
        var token = TestContext.Current.CancellationToken;

        var sending = transport.SendAsync(Get($"/channels/{Ids.CH1}"), token);
        var attempt = await hanging.Reached.Task.WaitAsync(TestWait.Guard, token);
        time.Advance(TimeSpan.FromSeconds(30) - TimeSpan.FromMilliseconds(1));
        Assert.False(attempt.IsCancellationRequested, "the attempt must not time out before its 30 s");
        time.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(attempt.IsCancellationRequested, "the attempt must time out at its 30 s");
        var response = await sending.WaitAsync(TestWait.Guard, token);

        Assert.Equal(RestFailure.Network, response.Failure);
        Assert.Contains("timeout", response.FailureReason);
        Assert.Equal(1, hanging.Calls);
    }

    /// <summary>A body that never arrives, and that remembers whether it was disposed.</summary>
    private sealed class StalledContent : HttpContent
    {
        public bool Disposed { get; private set; }

        /// <summary>Completes once the body is being read.</summary>
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Reached.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            length = -1;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task SendAsync_BodyThatStallsAfterTheHeaders_TimesOutAndDisposesTheResponse()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero));
        var journal = new MemoryJournal(time: time);
        var content = new StalledContent();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, BotToken),
            TargetPolicy.From(Ids.Configuration()),
            "ua"
        )
        {
            Journal = journal.Writer,
        };
        var stub = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));

        var token = TestContext.Current.CancellationToken;

        var sending = transport.SendAsync(Get($"/channels/{Ids.CH1}"), token);
        await content.Reached.Task.WaitAsync(TestWait.Guard, token);
        time.Advance(runtime.AttemptTimeout);
        var response = await sending.WaitAsync(TestWait.Guard, token);

        Assert.Equal(RestFailure.Network, response.Failure);
        Assert.True(content.Disposed);
    }

    [Fact]
    public async Task SendAsync_AttemptTimeout_DoesNotCoverTheWaitForA429()
    {
        var calls = 0;
        var rig = new Rig(_ => ++calls == 1 ? StubHandler.Reply(HttpStatusCode.TooManyRequests, """{"retry_after":120}""") : Ok());

        var response = await rig.Time.CompleteAsync(rig.SendAsync(Get($"/channels/{Ids.CH1}")));

        Assert.Equal(200, response.Status);
        Assert.Equal(2, response.Attempts);
        Assert.Equal(
            120_000,
            rig.Journal.Of("rest.wait").Single(e => e["cause"]!.GetValue<string>() == "429")["wait_ms"]!.GetValue<long>()
        );
    }

    [Fact]
    public async Task SendAsync_CallerCancellation_IsNotReportedAsATimeout()
    {
        var time = new FakeTimeProvider();
        var journal = new MemoryJournal(time: time);
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, BotToken),
            TargetPolicy.From(Ids.Configuration()),
            "ua"
        )
        {
            Journal = journal.Writer,
        };
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(new HangingHandler(), runtime, time)));
        using var cancellation = new CancellationTokenSource();

        var pending = transport.SendAsync(Get($"/channels/{Ids.CH1}"), cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    [Fact]
    public async Task SendAsync_ServerError_IsReturnedWithoutReplay()
    {
        var rig = new Rig(_ => StubHandler.Reply(HttpStatusCode.InternalServerError, """{"message":"oops"}"""));

        var response = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.Equal(500, response.Status);
        Assert.Equal(1, response.Attempts);
        Assert.Single(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_NetworkError_IsReportedAsInconclusiveMaterial_NotRetried()
    {
        var rig = new Rig(_ => throw new HttpRequestException("connection reset"));

        var response = await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.Equal(RestFailure.Network, response.Failure);
        Assert.Single(rig.Stub.Seen);
    }

    [Fact]
    public async Task SendAsync_WebhookTokenInAResponse_IsRegisteredBeforeTheEntryIsWritten()
    {
        const string Secret = "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789_-abcdefghijklmnop";
        var rig = new Rig(_ =>
            StubHandler.Reply(
                HttpStatusCode.OK,
                $$"""{"id":"1","token":"{{Secret}}","url":"https://discord.com/api/webhooks/100000000000000001/{{Secret}}"}"""
            )
        );

        await rig.SendAsync(Get($"/channels/{Ids.CH1}"));

        Assert.DoesNotContain(Secret, rig.Journal.Text);
        Assert.Contains("<redacted:webhook-token#1>", rig.Journal.Text);
    }

    [Fact]
    public async Task SendAsync_JournalEntry_HasTheFieldsOfTheAdr()
    {
        var rig = new Rig(_ =>
            StubHandler.Reply(
                HttpStatusCode.BadRequest,
                """{"code":50035,"errors":{"x":{"_errors":[]}}}""",
                ("X-RateLimit-Remaining", "4"),
                ("Set-Cookie", "a=b")
            )
        );
        var request = new ProbeRestRequest(
            HttpMethod.Patch,
            $"/channels/{Ids.CH1}",
            "/channels/{channel}",
            [],
            [],
            """{"rate_limit_per_user":-1}""",
            ProbeAuth.Bot,
            "1.a"
        );

        await rig.SendAsync(request);

        var entry = rig.Journal.Of("rest").Single();
        Assert.Equal("1.a", entry["step"]!.GetValue<string>());
        Assert.Equal("raw", entry["via"]!.GetValue<string>());
        Assert.Equal("PATCH", entry["method"]!.GetValue<string>());
        Assert.Equal("/channels/{channel}", entry["route"]!.GetValue<string>());
        Assert.Equal(400, entry["status"]!.GetValue<int>());
        Assert.Equal(-1, entry["request_body"]!["rate_limit_per_user"]!.GetValue<int>());
        Assert.Equal("4", entry["response_headers"]!["x-ratelimit-remaining"]!.GetValue<string>());
        Assert.Null(entry["response_headers"]!["set-cookie"]);
    }
}
