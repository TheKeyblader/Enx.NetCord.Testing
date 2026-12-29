using System.Text;
using Enx.NetCord.Testing.Tests.Hosting;
using Microsoft.AspNetCore.TestHost;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.Http.HttpBotTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions.Http;

/// <summary>
/// The token routes held while the HTTP response of the bot is on its way (M5-02; ADR 0010, § 3): what the bot sends right after its response is
/// never refused for a response the test has not read yet, a held request always ends, and a bot that waits before it has responded is told why.
/// </summary>
/// <remarks>No test depends on a delay: a held request is awaited through the signal its registration raises.</remarks>
public sealed class HttpInteractionHoldTests
{
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string OriginalRoute = "/webhooks/{webhook_id}/{webhook_token}/messages/@original";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("rule:followup-after-defer")]
    public async Task PostAsync_ModuleThatDefersThenFollowsUp_SucceedsInTheOrderItWrites()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartModulesAsync(discord);
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("report", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.True(result.Callback!.IsDeferred);
        result = await discord.Interactions.WaitForAsync(result.InteractionId, r => r.Requests.Count == 2, Ct).WaitAsync(Guard, Ct);

        // The first followup completes the deferred response.
        Assert.Equal(("Done", "And more"), (result.Response!.Content, result.Followups[0].Content));
        Assert.All(result.Requests, request => Assert.Equal(System.Net.HttpStatusCode.OK, request.StatusCode));
        Assert.Empty(result.RejectedCallbacks);
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_ModuleThatRespondsThenEdits_SucceedsInTheOrderItWrites()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartModulesAsync(discord);
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("count", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        result = await discord
            .Interactions.WaitForAsync(result.InteractionId, r => r.Response!.Content == "2" && r.Requests.Count == 1, Ct)
            .WaitAsync(Guard, Ct);

        result.Requests.ShouldHaveRequestedOnce("PATCH " + OriginalRoute);
    }

    // The proof that does not depend on the scheduling: the test only gets the response once the followup is held.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_ResponseReadOnlyOnceTheFollowupIsHeld_LetsTheFollowupSucceed()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartModulesAsync(discord);
        IReadOnlyList<string> held = [];
        using var probe = new ClientProbe(app.GetTestServer().CreateHandler(), async interactionId =>
        {
            held = await WaitForHeldAsync(discord, interactionId);

            // Not in the journal before its end, and nothing is applied yet.
            var pending = discord.Interactions.GetResult(interactionId);
            Assert.Empty(pending.Requests);
            Assert.Null(pending.Callback);
        });
        using var http = probe.CreateClient();

        var result = await discord
            .Interactions.SlashCommand("report", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        result = await discord.Interactions.WaitForAsync(result.InteractionId, r => r.Requests.Count == 2, Ct).WaitAsync(Guard, Ct);

        Assert.Equal([FollowupRoute], held);
        Assert.Equal("Done", result.Response!.Content);
        Assert.Equal(2, result.Requests.Count);
    }

    // Every token route of an interaction is held the same way, and judged as usual once released.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_EveryTokenRouteBeforeTheResponse_IsHeldThenJudged()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var outcomes = new TaskCompletionSource<int?[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartAsync(discord, async i =>
        {
            Task[] calls =
            [
                i.SendFollowupMessageAsync("followup", cancellationToken: Ct),
                i.GetResponseAsync(cancellationToken: Ct),
                i.ModifyResponseAsync(m => m.Content = "edited", cancellationToken: Ct),
                i.GetFollowupMessageAsync(1, cancellationToken: Ct),
                i.ModifyFollowupMessageAsync(1, m => m.Content = "edited", cancellationToken: Ct),
                i.DeleteFollowupMessageAsync(1, cancellationToken: Ct),
            ];
            await WaitForHeldAsync(discord, i.Id, calls.Length);
            await i.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct);
            var codes = new int?[calls.Length];
            for (var n = 0; n < calls.Length; n++)
            {
                codes[n] = await CodeOfAsync(calls[n]);
            }

            await i.DeleteResponseAsync(cancellationToken: Ct);
            outcomes.TrySetResult(codes);
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal([null, null, null, 10008, 10008, 10008], await outcomes.Task.WaitAsync(Guard, Ct));
        Assert.Equal(
            [
                "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}",
                "GET " + OriginalRoute,
                "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}",
                "PATCH " + OriginalRoute,
                "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}",
                FollowupRoute,
            ],
            discord.State.GetHeldInteractionRequests(result.InteractionId, out _).Order(StringComparer.Ordinal)
        );
    }

    // Released by the callback route, not by the end of the exchange: otherwise this handler would never return.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_HeldFollowupThenCallbackRoute_IsReleasedWhileTheExchangeIsStillOpen()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, async i =>
        {
            using var rest = discord.CreateRestClient();
            var followup = i.SendFollowupMessageAsync("followup", cancellationToken: Ct);
            await WaitForHeldAsync(discord, i.Id);
            await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("through REST"), cancellationToken: Ct);
            await followup;
        });
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct)
            .WaitAsync(Guard, Ct);

        Assert.Equal(("through REST", InteractionCallbackEntry.Rest), (result.Response!.Content, result.Callback!.Entry));
        Assert.Equal("followup", Assert.Single(result.Followups).Content);
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_CallbackRouteThenFollowup_IsNeverHeld()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, async i =>
        {
            using var rest = discord.CreateRestClient();
            await rest.SendInteractionResponseAsync(i.Id, i.Token, InteractionCallback.Message("through REST"), cancellationToken: Ct);
            await i.SendFollowupMessageAsync("followup", cancellationToken: Ct);
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal("followup", Assert.Single(result.Followups).Content);
        Assert.Empty(discord.State.GetHeldInteractionRequests(result.InteractionId, out _));
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("10015")]
    public async Task PostAsync_FollowupAfterARefusedInlineResponse_Gets10015()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var code = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartAsync(discord, async i =>
        {
            await i.SendResponseAsync(InteractionCallback.Pong, cancellationToken: Ct);
            code.TrySetResult(await CodeOfAsync(i.SendFollowupMessageAsync("followup", cancellationToken: Ct)));
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Equal(10015, await code.Task.WaitAsync(Guard, Ct));
    }

    [Theory]
    [Parity("hosting:http-interactions")]
    [Parity("10015")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostAsync_HandlerThatAwaitsAFollowupFirst_EndsWithTheTestsTokenAndNamesTheRequest(bool canceledByTheBot)
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var received = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outcome = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var ofTheBot = new CancellationTokenSource();
        await using var app = await StartAsync(discord, async i =>
        {
            received.TrySetResult(i.Id);
            outcome.TrySetResult(
                await Assert.ThrowsAnyAsync<Exception>(() => i.SendFollowupMessageAsync("too early", cancellationToken: ofTheBot.Token))
            );
            await Task.Delay(Timeout.InfiniteTimeSpan, canceledByTheBot ? Ct : ofTheBot.Token);
        });
        using var http = app.GetTestClient();
        using var ofTheTest = new CancellationTokenSource();

        var posting = discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: ofTheTest.Token);
        var id = await received.Task.WaitAsync(Guard, Ct);
        await WaitForHeldAsync(discord, id);
        if (canceledByTheBot)
        {
            // The trace outlives the request.
            await ofTheBot.CancelAsync();
            Assert.IsAssignableFrom<OperationCanceledException>(await outcome.Task.WaitAsync(Guard, Ct));
        }

        await ofTheTest.CancelAsync();

        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => posting.WaitAsync(Guard, Ct));
        Assert.Equal(Unanswered(id), canceled.Message);
        Assert.Equal(ofTheTest.Token, canceled.CancellationToken);
        Assert.IsAssignableFrom<OperationCanceledException>(canceled.InnerException);
        if (!canceledByTheBot)
        {
            Assert.Equal(10015, Assert.IsType<RestException>(await outcome.Task.WaitAsync(Guard, Ct)).Error!.Code);
            await ofTheBot.CancelAsync();
        }

        discord.Interactions.GetResult(id).ShouldNotHaveResponded();
    }

    // The response of the bot ends where it is whole, not where the request ends: the test gets it while the handler still runs, and reading it
    // does not abort the request of that handler.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_HandlerThatGoesOn_ReturnsBeforeItsEndWithoutAbortingIt()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartHandwrittenAsync(discord, async (context, _) =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("""{"type":5}"""), Ct);
            await context.Response.CompleteAsync();
            await goOn.Task;
            aborted.TrySetResult(context.RequestAborted.IsCancellationRequested);
        });
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct)
            .WaitAsync(Guard, Ct);
        goOn.TrySetResult();

        Assert.True(result.Callback!.IsDeferred);
        Assert.False(await aborted.Task.WaitAsync(Guard, Ct));
    }

    // An endpoint written by hand that awaits a followup before the end of its response: the fake cannot apply it, so the followup stays held.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_EndpointThatNeverCompletesItsResponse_EndsWithTheSameDiagnostic()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var received = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outcome = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartHandwrittenAsync(discord, async (context, rest) =>
        {
            var i = (Interaction)
                HttpInteractionFactory.Create(await ReadBodyAsync(context), (_, _, _, _, _) => throw new NotSupportedException(), rest);
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes("""{"type":5"""), Ct);
            await context.Response.Body.FlushAsync(Ct);
            received.TrySetResult(i.Id);
            outcome.TrySetResult(await CodeOfAsync(i.SendFollowupMessageAsync("Done", cancellationToken: Ct)));
        });
        using var http = app.GetTestClient();
        using var ofTheTest = new CancellationTokenSource();

        var posting = discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: ofTheTest.Token);
        var id = await received.Task.WaitAsync(Guard, Ct);
        await WaitForHeldAsync(discord, id);
        await ofTheTest.CancelAsync();

        var canceled = await Assert.ThrowsAsync<OperationCanceledException>(() => posting.WaitAsync(Guard, Ct));
        Assert.Equal(Unanswered(id), canceled.Message);
        Assert.Equal(10015, await outcome.Task.WaitAsync(Guard, Ct));
    }

    // Any other failure of the request, here one of the client of the test, as its own timeout would be.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_RequestThatFailsWhileAFollowupIsHeld_ThrowsInvalidOperationWithTheFailureInside()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartModulesAsync(discord);
        var failure = new HttpRequestException("the connection broke");
        ulong id = 0;
        using var probe = new ClientProbe(app.GetTestServer().CreateHandler(), async interactionId =>
        {
            id = interactionId;
            await WaitForHeldAsync(discord, interactionId);
            throw failure;
        });
        using var http = probe.CreateClient();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("report", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct)
        );

        Assert.Equal(Unanswered(id), thrown.Message);
        Assert.Same(failure, thrown.InnerException);
        var result = await discord.Interactions.WaitForAsync(id, r => r.Requests.Count > 0, Ct).WaitAsync(Guard, Ct);
        Assert.Equal(10015, result.Requests[0].ResponseBody!.Value.GetProperty("code").GetInt32());
    }

    // The timer is the one of the client of the test; the handler never answers, so the outcome does not depend on when it fires.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_HandlerThatNeverAnswers_EndsWithTheTimeoutOfTheClient()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartAsync(discord, _ => end.Task);
        using var http = app.GetTestClient();
        http.Timeout = TimeSpan.FromMilliseconds(1);

        var canceled = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            discord
                .Interactions.SlashCommand("ping", alice, general.Id)
                .PostAsync(http, EndpointUri, cancellationToken: Ct)
                .WaitAsync(Guard, Ct)
        );

        Assert.IsType<TimeoutException>(canceled.InnerException);
        end.TrySetResult();
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task DisposeAsync_FakeClosedWhileAFollowupIsHeld_LeavesNothingPending()
    {
        var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var received = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartAsync(discord, async i =>
        {
            received.TrySetResult(i.Id);
            await Record.ExceptionAsync(() => i.SendFollowupMessageAsync("too early", cancellationToken: Ct));
            ended.TrySetResult();
        });
        using var http = app.GetTestClient();

        var posting = discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);
        await WaitForHeldAsync(discord, await received.Task.WaitAsync(Guard, Ct));
        await discord.DisposeAsync();

        await ended.Task.WaitAsync(Guard, Ct);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => posting.WaitAsync(Guard, Ct));
    }

    // Nothing is held: only the disposal can end the exchange. It does not run the application, whose RequestAborted callback blocks here.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task DisposeAsync_HandlerThatNeverAnswers_EndsPostAsyncWithoutRunningTheApplication()
    {
        var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        using var disposed = new ManualResetEventSlim();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var end = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartHandwrittenAsync(discord, async (context, _) =>
        {
            context.RequestAborted.Register(() => aborted.TrySetResult(disposed.Wait(Guard)));
            received.TrySetResult();
            await end.Task;
        });
        using var http = app.GetTestClient();

        var posting = discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);
        await received.Task.WaitAsync(Guard, Ct);
        await discord.DisposeAsync();
        disposed.Set();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => posting.WaitAsync(Guard, Ct));
        Assert.True(await aborted.Task.WaitAsync(Guard, Ct));
        end.TrySetResult();
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task DisposeAsync_EndpointThatLetsTheReleasedRequestFail_EndsPostAsyncAsDisposed()
    {
        var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var received = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartHandwrittenAsync(discord, async (context, rest) =>
        {
            var i = (Interaction)
                HttpInteractionFactory.Create(await ReadBodyAsync(context), (_, _, _, _, _) => throw new NotSupportedException(), rest);
            received.TrySetResult(i.Id);
            await i.SendFollowupMessageAsync("too early", cancellationToken: Ct);
        });
        using var http = app.GetTestClient();

        var posting = discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);
        await WaitForHeldAsync(discord, await received.Task.WaitAsync(Guard, Ct));
        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => posting.WaitAsync(Guard, Ct));
    }

    // CompleteAsync does not publish an empty response under TestServer (docs/technical/hosting.md, H3b): a flush does, and its length ends it.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_EmptyResponseFlushedWithItsLength_ReturnsBeforeTheEndOfTheHandler()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StartHandwrittenAsync(discord, async (context, _) =>
        {
            context.Response.StatusCode = 202;
            context.Response.ContentLength = 0;
            await context.Response.Body.FlushAsync(Ct);
            await context.Response.CompleteAsync();
            await goOn.Task;
        });
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct)
            .WaitAsync(Guard, Ct);
        goOn.TrySetResult();

        Assert.Equal(System.Net.HttpStatusCode.Accepted, result.EndpointStatusCode);
        result.ShouldNotHaveResponded();
    }

    // The other paths are never held: their inline response is applied before the handler goes on, and a request before it is refused at once.
    [Theory]
    [Parity("harness:direct-http-transport")]
    [Parity("10015")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_FollowupBeforeTheResponse_IsRefusedAtOnce(InteractionTransport transport)
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        int? code = null;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i => code = await CodeOfAsync(i.SendFollowupMessageAsync("too early", cancellationToken: Ct)),
                new() { Transport = transport },
                Ct
            );

        Assert.Equal(10015, code);
    }

    private static string Unanswered(ulong id) =>
        $"The interactions endpoint did not answer the interaction {id}, and 1 request(s) of the bot waited for its inline response during the "
        + $"delivery: {FollowupRoute}. The handler called a token route before responding, or before completing its response; Discord answers "
        + $"404 10015 Unknown Webhook there. discord.Interactions.GetResult({id}) reads the outcome.";

    /// <summary>Awaits a call of the bot: <see langword="null"/> when it succeeded, otherwise the code of the refusal.</summary>
    private static async Task<int?> CodeOfAsync(Task call)
    {
        try
        {
            await call;
            return null;
        }
        catch (RestException refused)
        {
            return refused.Error!.Code;
        }
    }
}
