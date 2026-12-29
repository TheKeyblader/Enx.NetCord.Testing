using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The attachment hook of a <see cref="RouteBinding"/> (M2-03B-REST, ADR 0007, § 4), proved with test bindings and a spy, independently of the
/// interaction routes: called once, at the recording step, for every attempt that got a response (the handler called or not), with the detached
/// request as the pipeline last saw it, before the journal entry exists; never for a canceled, faulted or unauthenticated attempt.
/// </summary>
public sealed class RestPipelineAttachmentTests
{
    private const string MessagesKey = "POST /channels/{channel_id}/messages";
    private const string WebhookKey = "GET /webhooks/{webhook_id}/{webhook_token}";
    private const string SecretToken = "secret-token-value";
    private const ulong Attached = 7;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    // The path is already built from IDs: NetCord takes it as a route without arguments.
    private static FormattableString Route(string path) => FormattableStringFactory.Create(path);

    private static RestValidation Validate(FakeRestRequest request) =>
        request.Body is { } body && Encoding.UTF8.GetString(body.Content.Span).Contains("bad", StringComparison.Ordinal)
            ? DiscordError.InvalidJson()
            : RestValidation.Valid("ok");

    private static ulong? ScopeOf(FakeRestRequest request) => request.TryGetScope(out var scope) ? scope.Id : null;

    /// <summary>What the hook saw of the request it was handed.</summary>
    private sealed record Seen(IReadOnlyDictionary<string, string> Parameters, object? Payload, ulong? ScopeId);

    /// <summary>A hook that records what it saw and answers a configurable interaction.</summary>
    private sealed class Spy
    {
        public List<Seen> Calls { get; } = [];

        public ulong? Answer { get; set; } = Attached;

        public RestInteractionAttacher Attacher =>
            request =>
            {
                Calls.Add(new Seen(request.RouteParameters, request.Payload, ScopeOf(request)));
                return Answer;
            };
    }

    /// <summary>A harness with a validated message route and a token route, both attached.</summary>
    private sealed class Fixture : IDisposable
    {
        public Fixture(Spy spy, Func<FakeRestRequest, RestResult>? handler = null)
        {
            Spy = spy;
            Harness = new RestTestHarness(
                extraBindings:
                [
                    RouteBinding.Of(MessagesKey, handler ?? (_ => RestResult.NoContent()), Validate, interactionAttacher: spy.Attacher),
                    RouteBinding.Of(
                        WebhookKey,
                        _ => RestResult.NoContent(),
                        interactionAttacher: request => request.RouteParameters["webhook_token"] == SecretToken ? Attached : null
                    ),
                ],
                defaultBindings: false
            );
        }

        public Spy Spy { get; }

        public RestTestHarness Harness { get; }

        public async Task<HttpStatusCode> SendMessageAsync(
            string body,
            string? authorization = "Bot " + RestTestHarness.BotRawToken,
            CancellationToken cancellationToken = default
        )
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Harness.SendRawAsync(
                HttpMethod.Post,
                "/channels/1/messages",
                authorization,
                content,
                cancellationToken: cancellationToken
            );
            return response.StatusCode;
        }

        public void Dispose() => Harness.Dispose();
    }

    [Fact]
    public async Task SendAsync_HandlerAnswers_NamesTheInteractionOnceAndClearsThePendingNote()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);

        var status = await fixture.SendMessageAsync("{}", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.NoContent, status);
        var attempt = Assert.Single(fixture.Harness.Journal.Attempts);
        Assert.Equal(Attached, attempt.InteractionId);
        Assert.Null(attempt.PendingAttachment);
        var seen = Assert.Single(spy.Calls);
        Assert.Equal("1", seen.Parameters["channel_id"]);
        Assert.Equal("ok", seen.Payload);
    }

    [Fact]
    public async Task SendAsync_ValidationRefusal_StillNamesTheInteractionWithoutAPayload()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);

        var status = await fixture.SendMessageAsync("bad", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(Attached, Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
        Assert.Null(Assert.Single(spy.Calls).Payload);
    }

    [Fact]
    public async Task SendAsync_InterceptedWithAnError_StillNamesTheInteractionAndKeepsTheValidatedPayload()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);
        using var interception = fixture.Harness.Rest.Intercept(MessagesKey, RestEffect.Error(HttpStatusCode.Forbidden, 50001));

        var status = await fixture.SendMessageAsync("{}", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(Attached, Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
        Assert.Equal("ok", Assert.Single(spy.Calls).Payload);
    }

    [Fact]
    public async Task SendAsync_InterceptedWithARateLimit_StillNamesTheInteraction()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);
        using var interception = fixture.Harness.Rest.Intercept(MessagesKey, RestEffect.RateLimited(2));

        var status = await fixture.SendMessageAsync("{}", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, status);
        Assert.Equal(Attached, Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
    }

    [Fact]
    public async Task SendAsync_HandlerRefusesWithAnError_StillNamesTheInteraction()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy, _ => DiscordError.MissingPermissions());

        var status = await fixture.SendMessageAsync("{}", cancellationToken: Ct);

        Assert.Equal(DiscordError.MissingPermissions().Status, status);
        Assert.Equal(Attached, Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
    }

    [Fact]
    public async Task SendAsync_HookAnswersNull_LeavesTheAttemptUnattached()
    {
        var spy = new Spy { Answer = null };
        using var fixture = new Fixture(spy);

        await fixture.SendMessageAsync("{}", cancellationToken: Ct);

        Assert.Single(spy.Calls);
        Assert.Null(Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
    }

    [Fact]
    public async Task SendAsync_TokenRoute_HookReadsTheRealTokenWhileTheJournalMasksIt()
    {
        using var fixture = new Fixture(new Spy());

        using var response = await fixture.Harness.SendRawAsync(HttpMethod.Get, $"/webhooks/5/{SecretToken}", cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var attempt = Assert.Single(fixture.Harness.Journal.Attempts);
        Assert.Equal(Attached, attempt.InteractionId);
        Assert.DoesNotContain(SecretToken, attempt.Path, StringComparison.Ordinal);
        Assert.Equal("[redacted]", attempt.RouteParameters["webhook_token"]);
    }

    [Fact]
    public async Task SendAsync_TokenRouteWithAnotherToken_LeavesTheAttemptUnattached()
    {
        using var fixture = new Fixture(new Spy());

        using var response = await fixture.Harness.SendRawAsync(HttpMethod.Get, "/webhooks/5/another-token", cancellationToken: Ct);

        Assert.Null(Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
    }

    [Fact]
    public async Task SendAsync_OperationWithoutAHook_LeavesTheAttemptUnattached()
    {
        using var harness = new RestTestHarness();
        using var content = Json("{\"content\":\"hi\"}");

        using var response = await harness.SendRawAsync(HttpMethod.Post, "/channels/1/messages", content: content, cancellationToken: Ct);

        var attempt = Assert.Single(harness.Journal.Attempts);
        Assert.Null(attempt.InteractionId);
        Assert.Null(attempt.PendingAttachment);
    }

    [Fact]
    public async Task SendAsync_UnauthenticatedAttempt_NeverCallsTheHook()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);

        var status = await fixture.SendMessageAsync("{}", authorization: null, cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Empty(spy.Calls);
        Assert.Null(Assert.Single(fixture.Harness.Journal.Attempts).InteractionId);
    }

    [Fact]
    public async Task SendAsync_CanceledAttempt_NeverCallsTheHook()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy);
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.SendMessageAsync("{}", cancellationToken: canceled.Token));

        Assert.Empty(spy.Calls);
        var attempt = Assert.Single(fixture.Harness.Journal.Attempts);
        Assert.Equal(RestAttemptOutcome.Canceled, attempt.Outcome);
        Assert.Null(attempt.InteractionId);
        Assert.Null(attempt.PendingAttachment);
    }

    [Fact]
    public async Task SendAsync_FaultedHandler_NeverCallsTheHook()
    {
        var spy = new Spy();
        using var fixture = new Fixture(spy, _ => throw new InvalidOperationException("handler bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SendMessageAsync("{}", cancellationToken: Ct));

        Assert.Empty(spy.Calls);
        var attempt = Assert.Single(fixture.Harness.Journal.Attempts);
        Assert.Equal(RestAttemptOutcome.Faulted, attempt.Outcome);
        Assert.Null(attempt.InteractionId);
        Assert.Null(attempt.PendingAttachment);
    }

    // A route that declares a scope: the hook is handed the request as the pipeline last saw it (step 2 bis, then step 3).
    private static FakeDiscord CreateScopedFake(Spy spy) =>
        FakeDiscord.Create(
            null,
            RouteTable.Create(
                RouteInventory.All,
                [
                    RouteBinding.Of(
                        MessagesKey,
                        _ => RestResult.NoContent(),
                        Validate,
                        scope: RouteScope.Channel(RoutePermissions.None),
                        interactionAttacher: spy.Attacher
                    ),
                ]
            )
        );

    [Fact]
    public async Task SendAsync_ScopedRouteHandlerAnswers_HookSeesTheResolvedScopeAndThePayload()
    {
        var spy = new Spy();
        await using var discord = CreateScopedFake(spy);
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Post,
            Json("{}"),
            Route($"/channels/{channel.Id}/messages"),
            cancellationToken: Ct
        );

        var seen = Assert.Single(spy.Calls);
        Assert.Equal(channel.Id, seen.ScopeId);
        Assert.Equal("ok", seen.Payload);
        Assert.Equal(Attached, Assert.Single(discord.Journal.Snapshot()).InteractionId);
    }

    [Fact]
    public async Task SendAsync_ScopedRouteValidationRefusal_HookSeesTheScopeButNoPayload()
    {
        var spy = new Spy();
        await using var discord = CreateScopedFake(spy);
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Post, Json("bad"), Route($"/channels/{channel.Id}/messages"), cancellationToken: Ct)
        );

        var seen = Assert.Single(spy.Calls);
        Assert.Equal(channel.Id, seen.ScopeId);
        Assert.Null(seen.Payload);
        Assert.Equal(Attached, Assert.Single(discord.Journal.Snapshot()).InteractionId);
    }

    [Fact]
    public async Task SendAsync_ScopedRouteScopeRefusal_HookSeesNeitherScopeNorPayload()
    {
        var spy = new Spy();
        await using var discord = CreateScopedFake(spy);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(HttpMethod.Post, Json("bad"), Route("/channels/1/messages"), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10003), (exception.StatusCode, exception.Error!.Code));
        var seen = Assert.Single(spy.Calls);
        Assert.Null(seen.ScopeId);
        Assert.Null(seen.Payload);
        Assert.Equal("1", seen.Parameters["channel_id"]);
        Assert.Equal(Attached, Assert.Single(discord.Journal.Snapshot()).InteractionId);
    }

    [Fact]
    public async Task SendAsync_AttachedAttempt_RaisesTheSignalOfTheJournalBeforeTheCallReturns()
    {
        var spy = new Spy();
        await using var discord = CreateScopedFake(spy);
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var armed = discord.Journal.ArmAttachedSignal();

        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Post,
            Json("{}"),
            Route($"/channels/{channel.Id}/messages"),
            cancellationToken: Ct
        );

        Assert.True(armed.IsCompleted);
        Assert.Single(discord.Journal.SnapshotAttachedTo(Attached));
    }

    [Fact]
    public async Task SendAsync_UnattachedAttempt_LeavesTheSignalOfTheJournalPending()
    {
        var spy = new Spy { Answer = null };
        await using var discord = CreateScopedFake(spy);
        var channel = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var armed = discord.Journal.ArmAttachedSignal();

        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Post,
            Json("{}"),
            Route($"/channels/{channel.Id}/messages"),
            cancellationToken: Ct
        );

        Assert.False(armed.IsCompleted);
        Assert.Empty(discord.Journal.SnapshotAttachedTo(Attached));
    }
}
