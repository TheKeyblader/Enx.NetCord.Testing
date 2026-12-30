using System.Net;
using System.Text;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Rest.Users;
using Microsoft.Extensions.Time.Testing;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// Step 2 bis of the pipeline (ADR 0005, amendment 05C, § 2 and § 4, and amendment 05I, § 1), through the real NetCord <see cref="RestClient"/>.
/// Stand-in bindings isolate the mechanism from the real routes; their handler resolves the scope again under the lock of the state, as a real
/// operation must.
/// </summary>
public sealed class RouteScopePipelineTests
{
    private const string ChannelKey = "PATCH /channels/{channel_id}";
    private const string GuildHiddenKey = "PATCH /guilds/{guild_id}";
    private const string GuildDeniedKey = "POST /guilds/{guild_id}/roles";

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static RestResult Answer<T>(StateResult<T> result) =>
        result.IsSuccess ? RestResult.NoContent() : DiscordError.FromStateFailure(result.Failure);

    private static FakeDiscord CreateFake(ScopeProbe probe, FakeDiscordOptions? options = null)
    {
        RouteBinding[] bindings =
        [
            RouteBinding.Of(
                ChannelKey,
                request =>
                {
                    probe.Handled++;
                    return Answer(request.State.ResolveChannelScope(StateCaller.Bot, request.Scope.Id));
                },
                probe.Validate,
                scope: RouteScope.Channel(RoutePermissions.None)
            ),
            RouteBinding.Of(
                GuildHiddenKey,
                request =>
                {
                    probe.Handled++;
                    return Answer(request.State.ResolveGuildScope(StateCaller.Bot, request.Scope.Id, GuildAccessProfile.Hidden));
                },
                probe.Validate,
                scope: RouteScope.Guild(GuildAccessProfile.Hidden, RouteScopeOrder.BeforeValidation, RoutePermissions.None)
            ),
            RouteBinding.Of(
                GuildDeniedKey,
                request =>
                {
                    probe.Handled++;
                    return Answer(request.State.ResolveGuildScope(StateCaller.Bot, request.Scope.Id, GuildAccessProfile.Denied));
                },
                probe.Validate,
                scope: RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.BeforeValidation, RoutePermissions.None)
            ),
        ];
        return FakeDiscord.Create(options, RouteTable.Create(RouteInventory.All, bindings));
    }

    private static async Task<RestException> FailAsync(RestClient rest, HttpMethod method, string path, string body) =>
        await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(method, Json(body), Route(path), cancellationToken: Ct)
        );

    // The path is already built from IDs: NetCord takes it as a route without arguments.
    private static FormattableString Route(string path) => System.Runtime.CompilerServices.FormattableStringFactory.Create(path);

    private static async Task SucceedAsync(RestClient rest, HttpMethod method, string path, string body)
    {
        await using var stream = await rest.SendRequestAsync(method, Json(body), Route(path), cancellationToken: Ct);
        Assert.NotNull(stream);
    }

    [Fact]
    public async Task Channel_UnknownWithInvalidBody_AnswersUnknownChannelBeforeValidating()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, "/channels/1", BadBody);

        Assert.Equal((HttpStatusCode.NotFound, 10003), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(0, probe.Validations);
        Assert.Equal(0, probe.Handled);
        Assert.Equal(HttpStatusCode.NotFound, discord.Recorded.Requests[^1].StatusCode);
    }

    [Fact]
    public async Task Channel_UnknownWithABodyThatIsNotJson_AnswersUnknownChannelBeforeTheJsonError()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, "/channels/1", "{");

        Assert.Equal((HttpStatusCode.NotFound, 10003), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(0, probe.Validations);
    }

    [Fact]
    public async Task Channel_VisibleWithABodyThatIsNotJson_AnswersTheJsonErrorAfterTheScope()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", "{");

        Assert.Equal((HttpStatusCode.BadRequest, 50109), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(1, probe.Validations);
    }

    [Fact]
    public async Task Channel_OfAGuildWithoutTheBotAndInvalidBody_AnswersMissingAccessBeforeValidating()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("hidden");
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, $"/channels/{hidden.Id}", BadBody);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(0, probe.Validations);
        Assert.Equal(0, probe.Handled);
    }

    [Fact]
    public async Task Channel_VisibleWithInvalidBody_ValidatesAfterTheScopeAndNeverReachesTheHandler()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", BadBody);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(1, probe.Validations);
        Assert.Equal(0, probe.Handled);
        Assert.Equal([new ResolvedRouteScope(general.Id, ChannelSchema.Guild)], probe.Scopes);
    }

    [Fact]
    public async Task Channel_WithAMalformedId_AnswersTheFieldErrorBeforeAnyStateRead()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(rest, HttpMethod.Patch, "/channels/abc", "{}");

        var error = Assert.Single(UsersTestSupport.FieldErrors(exception, "channel_id"));
        Assert.Equal("NUMBER_TYPE_COERCE", error.Code);
        Assert.Equal(0, probe.Validations);
    }

    [Fact]
    public async Task Channel_OfEveryNature_ExposesItsIdAndSchemaToTheValidator()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var group = discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")], "Raid");
        using var rest = discord.CreateRestClient();

        await SucceedAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", "{}");
        await SucceedAsync(rest, HttpMethod.Patch, $"/channels/{dm.Id}", "{}");
        await SucceedAsync(rest, HttpMethod.Patch, $"/channels/{group.Id}", "{}");

        Assert.Equal(
            [
                new ResolvedRouteScope(general.Id, ChannelSchema.Guild),
                new ResolvedRouteScope(dm.Id, ChannelSchema.Dm),
                new ResolvedRouteScope(group.Id, ChannelSchema.GroupDm),
            ],
            probe.Scopes
        );
        Assert.Equal(3, probe.Handled);
    }

    [Fact]
    public async Task Guild_HiddenProfile_AnswersUnknownGuildForAnUnknownGuildAndOneWithoutTheBot()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await FailAsync(rest, HttpMethod.Patch, "/guilds/1", BadBody);
        var withoutBot = await FailAsync(rest, HttpMethod.Patch, $"/guilds/{elsewhere.Id}", BadBody);

        Assert.Equal((HttpStatusCode.NotFound, 10004), (unknown.StatusCode, unknown.Error!.Code));
        Assert.Equal((HttpStatusCode.NotFound, 10004), (withoutBot.StatusCode, withoutBot.Error!.Code));
        Assert.Equal(0, probe.Validations);
    }

    [Fact]
    public async Task Guild_DeniedProfile_AnswersMissingAccessForAGuildWithoutTheBot()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await FailAsync(rest, HttpMethod.Post, "/guilds/1/roles", BadBody);
        var withoutBot = await FailAsync(rest, HttpMethod.Post, $"/guilds/{elsewhere.Id}/roles", BadBody);

        Assert.Equal((HttpStatusCode.NotFound, 10004), (unknown.StatusCode, unknown.Error!.Code));
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (withoutBot.StatusCode, withoutBot.Error!.Code));
        Assert.Equal(0, probe.Validations);
    }

    [Theory]
    [InlineData("PATCH", "/guilds/{0}")]
    [InlineData("POST", "/guilds/{0}/roles")]
    public async Task Guild_OfTheBot_ExposesItsIdWithoutASchemaAndValidatesAfterwards(string method, string template)
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await FailAsync(
            rest,
            new HttpMethod(method),
            string.Format(System.Globalization.CultureInfo.InvariantCulture, template, guild.Id),
            BadBody
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal([new ResolvedRouteScope(guild.Id, null)], probe.Scopes);
    }

    [Fact]
    public async Task Guild_AfterValidation_JudgesTheBodyBeforeTheAccessAndResolvesTheScopeOnlyOnSuccess()
    {
        // ADR 0005, amendment 05I, § 2 and § 3.
        var validations = 0;
        var scopes = new List<ResolvedRouteScope?>();
        var binding = RouteBinding.Of(
            GuildDeniedKey,
            request =>
            {
                scopes.Add(request.Scope);
                return RestResult.NoContent();
            },
            request =>
            {
                validations++;
                var unresolved = Assert.Throws<InvalidOperationException>(() => request.Scope);
                Assert.Contains("not resolved yet", unresolved.Message, StringComparison.Ordinal);
                _ = request.GetRouteId("guild_id");
                return request.Body!.TryParseJson(out var document, out var error) && !document.RootElement.TryGetProperty("bad", out _)
                    ? RestValidation.Valid(null)
                    : DiscordError.InvalidFormBody(new FormErrors().Add("name", "BASE_TYPE_REQUIRED", "This field is required"));
            },
            (request, _, _, _) => scopes.Add(request.TryGetScope(out ResolvedRouteScope scope) ? scope : null),
            RouteScope.Guild(GuildAccessProfile.Denied, RouteScopeOrder.AfterValidation, RoutePermissions.None)
        );
        await using var discord = FakeDiscord.Create(options: null, RouteTable.Create(RouteInventory.All, [binding]));
        var guild = discord.Seed.Guild("Test");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var invalid = await FailAsync(rest, HttpMethod.Post, $"/guilds/{elsewhere.Id}/roles", BadBody);
        var denied = await FailAsync(rest, HttpMethod.Post, $"/guilds/{elsewhere.Id}/roles", "{}");
        await SucceedAsync(rest, HttpMethod.Post, $"/guilds/{guild.Id}/roles", "{}");

        Assert.Equal(50035, invalid.Error!.Code);
        Assert.Equal(50001, denied.Error!.Code);
        Assert.Equal(3, validations);
        // The refusal hook of the two refusals saw no scope; the handler of the success saw it.
        Assert.Equal([null, null, new ResolvedRouteScope(guild.Id, null)], scopes);
    }

    [Fact]
    public async Task Intercept_RequestRefusedByTheScope_LeavesTheRuleArmedForTheNextEligibleRequest()
    {
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("hidden");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(ChannelKey, RestEffect.Error(HttpStatusCode.InternalServerError));

        var unknown = await FailAsync(rest, HttpMethod.Patch, "/channels/1", "{}");
        var denied = await FailAsync(rest, HttpMethod.Patch, $"/channels/{hidden.Id}", "{}");
        var invalid = await FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", BadBody);
        var injected = await FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", "{}");

        Assert.Equal(10003, unknown.Error!.Code);
        Assert.Equal(50001, denied.Error!.Code);
        Assert.Equal(50035, invalid.Error!.Code);
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
        Assert.Equal(0, probe.Handled);
    }

    [Fact]
    public async Task Delay_TheBotLeavesTheGuildBetweenTheScopeAndTheHandler_TheHandlerAnswersItsOwnRefusal()
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe, new FakeDiscordOptions { TimeProvider = armed });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(ChannelKey, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var pending = FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", "{}");
        await armed.Armed.WaitAsync(Guard, Ct);
        Assert.Equal(1, probe.Validations);
        Assert.Equal(0, probe.Handled);
        guild.RemoveMember(discord.ApplicationId);
        clock.Advance(TimeSpan.FromSeconds(1));

        var gone = await pending.WaitAsync(Guard, Ct);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (gone.StatusCode, gone.Error!.Code));
        Assert.Equal(1, probe.Handled);
    }

    [Fact]
    public async Task Delay_TheBotLeavesTheGuildBetweenALateScopeAndTheHandler_TheHandlerRefusesAndCreatesNothing()
    {
        // The real binding, whose scope is resolved after the body (ADR 0005, amendment 05I): the operation resolves the guild again.
        const string key = "POST /guilds/{guild_id}/channels";
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = armed });
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(key, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var pending = FailAsync(rest, HttpMethod.Post, $"/guilds/{guild.Id}/channels", """{"name":"general"}""");
        await armed.Armed.WaitAsync(Guard, Ct);
        guild.RemoveMember(discord.ApplicationId);
        clock.Advance(TimeSpan.FromSeconds(1));

        var gone = await pending.WaitAsync(Guard, Ct);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (gone.StatusCode, gone.Error!.Code));
        var channels = discord.State.ListGuildChannels(StateCaller.Fixture, guild.Id);
        Assert.True(channels.TryGetValue(out var remaining));
        Assert.Empty(remaining);
    }

    [Fact]
    public async Task Delay_TheChannelIsDeletedBetweenTheScopeAndTheHandler_TheHandlerAnswersUnknownChannel()
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        var probe = new ScopeProbe();
        await using var discord = CreateFake(probe, new FakeDiscordOptions { TimeProvider = armed });
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(ChannelKey, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var pending = FailAsync(rest, HttpMethod.Patch, $"/channels/{general.Id}", "{}");
        await armed.Armed.WaitAsync(Guard, Ct);
        discord.State.DeleteChannel(StateCaller.Fixture, general.Id);
        clock.Advance(TimeSpan.FromSeconds(1));

        var gone = await pending.WaitAsync(Guard, Ct);

        Assert.Equal((HttpStatusCode.NotFound, 10003), (gone.StatusCode, gone.Error!.Code));
    }

    [Fact]
    public async Task RouteForm_BadIds_AreAnsweredTogetherBeforeTheQueryTheScopeAndTheValidator()
    {
        var probe = new ScopeProbe();
        bool? scopeSeenByTheRefusalHook = null;
        var queryReads = 0;
        var binding = RouteBinding.Of(
            "GET /channels/{channel_id}/messages/{message_id}",
            _ =>
            {
                probe.Handled++;
                return RestResult.NoContent();
            },
            probe.Validate,
            (request, _, _, _) => scopeSeenByTheRefusalHook = request.TryGetScope(out ResolvedRouteScope _),
            RouteScope.Channel(RoutePermissions.None),
            queryReader: (_, _) =>
            {
                queryReads++;
                return null;
            }
        );
        await using var discord = FakeDiscord.Create(options: null, RouteTable.Create(RouteInventory.All, [binding]));
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(binding.Key, RestEffect.Error(HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Get, Route("/channels/abc/messages/def"), cancellationToken: Ct)
        );

        // UR-160: the errors of the path are united in one 50035, and the query is not read.
        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.Single(UsersTestSupport.FieldErrors(exception, "channel_id"));
        Assert.Single(UsersTestSupport.FieldErrors(exception, "message_id"));
        Assert.Equal((0, 0, 0), (queryReads, probe.Validations, probe.Handled));
        Assert.False(scopeSeenByTheRefusalHook);
    }

    [Fact]
    public async Task RouteForm_AValidRequest_HandsTheParsedIdsAndQueryToTheValidator()
    {
        (ulong Channel, ulong Message, string Query)? seen = null;
        await using var discord = FakeDiscord.Create(
            options: null,
            RouteTable.Create(
                RouteInventory.All,
                [
                    RouteBinding.Of(
                        "GET /channels/{channel_id}/messages/{message_id}",
                        _ => RestResult.NoContent(),
                        request =>
                        {
                            seen = (request.GetRouteId("channel_id"), request.GetRouteId("message_id"), request.GetQueryPayload<string>());
                            Assert.Throws<InvalidOperationException>(() => request.GetRouteId("user_id"));
                            Assert.Throws<InvalidOperationException>(() => request.GetQueryPayload<Uri>());
                            return RestValidation.Valid(null);
                        },
                        scope: RouteScope.Channel(RoutePermissions.None),
                        queryReader: (request, _) => request.GetQuery("after")
                    ),
                ]
            )
        );
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Get,
            Route($"/channels/{general.Id}/messages/7"),
            "?after=here",
            cancellationToken: Ct
        );

        Assert.Equal((general.Id, 7UL, "here"), seen);
    }

    [Fact]
    public void Create_ABindingWithAQueryReaderAndNoScope_IsRejected()
    {
        var binding = RouteBinding.Of("GET /users/{user_id}", _ => RestResult.NoContent(), queryReader: (_, _) => null);

        var exception = Assert.Throws<RouteTableException>(() => RouteTable.Create(RouteInventory.All, [binding]));

        Assert.Contains("query reader", Assert.Single(exception.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_ABindingWithAPreconditionAndNoScope_IsRejected()
    {
        var binding = RouteBinding.Of("GET /users/{user_id}", _ => RestResult.NoContent(), precondition: _ => null);

        var exception = Assert.Throws<RouteTableException>(() => RouteTable.Create(RouteInventory.All, [binding]));

        Assert.Contains("precondition", Assert.Single(exception.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_ABindingWhoseScopeParameterIsNotInItsTemplate_IsRejected()
    {
        var binding = RouteBinding.Of(
            "GET /users/{user_id}",
            _ => RestResult.NoContent(),
            scope: RouteScope.Channel(RoutePermissions.None)
        );

        var exception = Assert.Throws<RouteTableException>(() => RouteTable.Create(RouteInventory.All, [binding]));

        Assert.Contains("channel_id", Assert.Single(exception.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Create_ABindingWhoseScopeParameterIsNotASnowflake_IsRejected()
    {
        var binding = RouteBinding.Of(
            "GET /webhooks/{webhook_id}/{webhook_token}",
            _ => RestResult.NoContent(),
            scope: RouteScope.Channel(RoutePermissions.None, "webhook_token")
        );

        var exception = Assert.Throws<RouteTableException>(() => RouteTable.Create(RouteInventory.All, [binding]));

        Assert.Contains("not a Snowflake", Assert.Single(exception.Problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Scope_OfARequestWhoseBindingDeclaresNone_IsABindingBugReportedWithTheOperationKey()
    {
        var request = new FakeRestRequest(
            new RouteOperation("GET", "/x", null, RouteSecurity.Bot),
            new Dictionary<string, string>(),
            [],
            null,
            RestCaller.Anonymous,
            FakeDiscordState.Create()
        );

        var exception = Assert.Throws<InvalidOperationException>(() => request.Scope);

        Assert.Contains("GET /x", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithScope_OnARequest_ReturnsACopyThatKeepsItsPayload()
    {
        var request = new FakeRestRequest(
            new RouteOperation("GET", "/x", null, RouteSecurity.Bot),
            new Dictionary<string, string>(),
            [],
            null,
            RestCaller.Anonymous,
            FakeDiscordState.Create(),
            payload: "validated"
        );

        var withScope = request.WithScope(new ResolvedRouteScope(7, ChannelSchema.Dm));

        Assert.Equal(new ResolvedRouteScope(7, ChannelSchema.Dm), withScope.Scope);
        Assert.Equal("validated", withScope.GetPayload<string>());
        Assert.Equal(new ResolvedRouteScope(7, ChannelSchema.Dm), withScope.WithPayload("again").Scope);
        Assert.Throws<InvalidOperationException>(() => request.Scope);
    }

    private const string BadBody = """{"bad":true}""";

    /// <summary>The stand-in validator: records what the pipeline resolved, and refuses a body that has a <c>bad</c> member.</summary>
    private sealed class ScopeProbe
    {
        public List<ResolvedRouteScope> Scopes { get; } = [];

        public int Validations { get; private set; }

        public int Handled { get; set; }

        public RestValidation Validate(FakeRestRequest request)
        {
            Validations++;
            Scopes.Add(request.Scope);
            if (!FormValidation.TryReadJsonObject(request, out var document, out var error))
            {
                return error;
            }

            using (document)
            {
                return document.RootElement.TryGetProperty("bad", out _)
                    ? DiscordError.InvalidFormBody(new FormErrors().Add("name", "BASE_TYPE_REQUIRED", "This field is required"))
                    : RestValidation.Valid(request.Scope.Id);
            }
        }
    }
}
