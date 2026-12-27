using System.Net;
using System.Text;
using Enx.NetCord.Testing.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The refusal hook of a <see cref="RouteBinding"/> (M2-16, ADR 0007, amendment 07B, § 5), proved with a test binding and a spy, independently
/// of the interaction callback route: called once, at the recording step, for an attempt the pipeline refused itself (validation,
/// interception), with the instant of the journal entry and before the entry exists; never for an attempt the handler saw, nor for a
/// canceled or faulted one.
/// </summary>
public sealed class RestPipelineRefusalHookTests
{
    private const string Key = "POST /channels/{channel_id}/messages";
    private const string Path = "/channels/1/messages";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Call(HttpStatusCode Status, int Code, DateTimeOffset At, int JournalCountAtCall);

    /// <summary>A harness with one bound operation, whose validator refuses a body containing <c>bad</c> and whose hook is a spy.</summary>
    private sealed class Fixture : IDisposable
    {
        private readonly RestTestHarness _harness;

        public Fixture(Func<FakeRestRequest, RestResult>? handler = null)
        {
            var calls = Calls;
            RestTestHarness? holder = null;
            _harness = new RestTestHarness(
                extraBindings:
                [
                    RouteBinding.Of(
                        Key,
                        handler ?? (_ => RestResult.NoContent()),
                        request =>
                            request.Body is { } body && Encoding.UTF8.GetString(body.Content.Span).Contains("bad", StringComparison.Ordinal)
                                ? DiscordError.InvalidJson()
                                : RestValidation.Valid("ok"),
                        (_, status, code, at) => calls.Add(new Call(status, code, at, holder!.Journal.Attempts.Count))
                    ),
                ],
                defaultBindings: false
            );
            holder = _harness;
        }

        public List<Call> Calls { get; } = [];

        public RestTestHarness Harness => _harness;

        public async Task<HttpStatusCode> SendAsync(string body, CancellationToken cancellationToken = default)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await _harness.SendRawAsync(HttpMethod.Post, Path, content: content, cancellationToken: cancellationToken);
            return response.StatusCode;
        }

        public void Dispose() => _harness.Dispose();
    }

    [Fact]
    public async Task SendAsync_ValidationRefusal_CallsTheHookOnceBeforeTheJournalEntryWithItsInstant()
    {
        using var fixture = new Fixture();
        fixture.Harness.Clock.Advance(TimeSpan.FromSeconds(4));

        var status = await fixture.SendAsync("bad", Ct);

        var call = Assert.Single(fixture.Calls);
        Assert.Equal(DiscordError.InvalidJson().Status, status);
        Assert.Equal((DiscordError.InvalidJson().Status, DiscordError.InvalidJson().Code), (call.Status, call.Code));
        Assert.Equal(0, call.JournalCountAtCall);
        var attempt = Assert.Single(fixture.Harness.Journal.Attempts);
        Assert.Equal(attempt.RecordedAt, call.At);
        Assert.Equal(RestTestHarness.Start + TimeSpan.FromSeconds(4), call.At);

        // Written once: the journaled attempt does not keep the detached request.
        Assert.Null(attempt.PendingRefusal);
    }

    [Fact]
    public async Task SendAsync_InterceptedWithAnError_CallsTheHookWithTheInterceptedStatusAndCode()
    {
        using var fixture = new Fixture();
        using var interception = fixture.Harness.Rest.Intercept(Key, RestEffect.Error(HttpStatusCode.Forbidden, 50001));

        await fixture.SendAsync("{}", Ct);

        var call = Assert.Single(fixture.Calls);
        Assert.Equal((HttpStatusCode.Forbidden, 50001, 0), (call.Status, call.Code, call.JournalCountAtCall));
    }

    [Fact]
    public async Task SendAsync_InterceptedWithARateLimit_CallsTheHookWithA429AndNoCode()
    {
        using var fixture = new Fixture();
        using var interception = fixture.Harness.Rest.Intercept(Key, RestEffect.RateLimited(2));

        await fixture.SendAsync("{}", Ct);

        var call = Assert.Single(fixture.Calls);
        Assert.Equal((HttpStatusCode.TooManyRequests, 0, 0), (call.Status, call.Code, call.JournalCountAtCall));
    }

    [Fact]
    public async Task SendAsync_HandlerAnswers_NeverCallsTheHook()
    {
        using var fixture = new Fixture();

        var status = await fixture.SendAsync("{}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.Empty(fixture.Calls);
        Assert.Null(Assert.Single(fixture.Harness.Journal.Attempts).PendingRefusal);
    }

    [Fact]
    public async Task SendAsync_HandlerRefusesWithAnError_NeverCallsTheHook()
    {
        using var fixture = new Fixture(_ => DiscordError.MissingPermissions());

        var status = await fixture.SendAsync("{}", Ct);

        // A refusal the handler decided is the handler's to record: the pipeline notes nothing for it.
        Assert.Equal(DiscordError.MissingPermissions().Status, status);
        Assert.Empty(fixture.Calls);
    }

    [Fact]
    public async Task SendAsync_CanceledAttempt_NeverCallsTheHook()
    {
        using var fixture = new Fixture();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.SendAsync("{}", canceled.Token));

        Assert.Empty(fixture.Calls);
        Assert.Equal(RestAttemptOutcome.Canceled, Assert.Single(fixture.Harness.Journal.Attempts).Outcome);
    }

    [Fact]
    public async Task SendAsync_FaultedHandler_NeverCallsTheHook()
    {
        using var fixture = new Fixture(_ => throw new InvalidOperationException("handler bug"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SendAsync("{}", Ct));

        Assert.Empty(fixture.Calls);
        Assert.Equal(RestAttemptOutcome.Faulted, Assert.Single(fixture.Harness.Journal.Attempts).Outcome);
    }

    [Fact]
    public async Task SendAsync_OperationWithoutAHook_RefusesAsBefore()
    {
        using var harness = new RestTestHarness();
        using var content = new StringContent("{not json", Encoding.UTF8, "application/json");

        using var response = await harness.SendRawAsync(HttpMethod.Post, Path, content: content, cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(Assert.Single(harness.Journal.Attempts).PendingRefusal);
    }
}
