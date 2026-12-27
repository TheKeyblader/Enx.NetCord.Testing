using System.Net;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A request that may have created or changed something without the tool knowing is reported as a leftover, and one that surely
/// did not is not (MP-01D). The runs go through the real handler chain over a stub message handler, which is what tells the
/// runner how far a request went.
/// </summary>
public sealed class LeftoverTests
{
    private const string Created = "500000000000000010";

    /// <summary>Where the request that creates or changes something sits in the plan.</summary>
    public enum Shape
    {
        Setup,
        Step,
        Series,
    }

    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-906";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static Action<ScenarioBuilder> Creating(Shape shape) =>
        s =>
        {
            var guild = s.Guild("G1");
            if (shape == Shape.Setup)
            {
                var channel = s.TempTextChannel(guild, "leftover");
                s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{channel}");
                return;
            }

            var step = s.Step("1", "create").Rest(HttpMethod.Post, $"/guilds/{guild}/channels").Json($$"""{"name": "probe-x"}""");
            if (shape == Shape.Series)
            {
                step.Times(2).CaptureEach("id", out var channels).CleanupEach(HttpMethod.Delete, c => ProbeRoute.From("/channels/", c));
            }
            else
            {
                step.Capture("id", out var channel).Cleanup(HttpMethod.Delete, $"/channels/{channel}");
            }
        };

    private static async Task<(RunOutcome Outcome, StubHandler Stub, MemoryJournal Journal)> RunAsync(
        Action<ScenarioBuilder> describe,
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        Action<string, CancellationTokenSource>? onProgress = null
    )
    {
        var time = new FakeTimeProvider();
        var journal = new MemoryJournal(time: time);
        var configuration = Ids.Configuration();
        var runtime = new RestRuntime(
            journal.Redactor,
            new ProbeCredentials(journal.Redactor, FakeTokens.Bot()),
            TargetPolicy.From(configuration),
            "DiscordBot (https://example.com, 1.0.0)"
        )
        {
            Journal = journal.Writer,
        };
        var stub = new StubHandler(respond);
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            configuration,
            runtime.Policy,
            journal.Redactor,
            runtime.Budget,
            time,
            line => onProgress?.Invoke(line, cancellation)
        );

        var outcome = await time.CompleteAsync(
            runner.RunAsync(ScenarioPlans.Build(new Inline(describe)), ScenarioHarness.Settings(), cancellation.Token)
        );
        return (outcome, stub, journal);
    }

    private static HttpResponseMessage Ok() => StubHandler.Reply(HttpStatusCode.OK, "{}");

    private static Func<HttpRequestMessage, HttpResponseMessage> OnPost(Func<HttpResponseMessage> post) =>
        request => request.Method == HttpMethod.Post ? post() : Ok();

    [Theory]
    [InlineData(Shape.Setup, "the creation of the channel {channel}")]
    [InlineData(Shape.Step, "step 1 was cut short")]
    [InlineData(Shape.Series, "step 1 was cut short")]
    public async Task RunAsync_CreationThatGetsNoResponse_IsReportedAsALeftover(Shape shape, string expected)
    {
        var (outcome, _, journal) = await RunAsync(Creating(shape), OnPost(() => throw new HttpRequestException("reset")));

        var leftover = Assert.Single(outcome.CleanupFailures);
        Assert.Contains(expected, leftover);
        Assert.Contains("no response: timeout or network error", leftover);
        Assert.Contains("sweep", leftover);
        Assert.Equal(leftover, journal.Of("run.end").Single()["leftovers"]![0]!.GetValue<string>());
    }

    [Theory]
    [InlineData(Shape.Setup)]
    [InlineData(Shape.Step)]
    [InlineData(Shape.Series)]
    public async Task RunAsync_UnexpectedUnauthorized_LeavesNoLeftover(Shape shape)
    {
        var (outcome, _, _) = await RunAsync(
            Creating(shape),
            OnPost(() => StubHandler.Reply(HttpStatusCode.Unauthorized, """{"code":0,"message":"401"}"""))
        );

        Assert.False(outcome.Completed);
        Assert.Contains("401", outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Theory]
    [InlineData(Shape.Setup, HttpStatusCode.BadRequest, false)]
    [InlineData(Shape.Step, HttpStatusCode.BadRequest, false)]
    [InlineData(Shape.Series, HttpStatusCode.BadRequest, false)]
    [InlineData(Shape.Setup, HttpStatusCode.InternalServerError, true)]
    [InlineData(Shape.Step, HttpStatusCode.InternalServerError, true)]
    [InlineData(Shape.Series, HttpStatusCode.InternalServerError, true)]
    public async Task RunAsync_FuseOnAResponseThatIsNotASuccess_ReportsALeftoverOnlyWhenInDoubt(
        Shape shape,
        HttpStatusCode status,
        bool reported
    )
    {
        var (outcome, _, _) = await RunAsync(
            Creating(shape),
            OnPost(() => StubHandler.Reply(status, $$"""{"message":"{{FakeTokens.Interaction()}}"}"""))
        );

        Assert.Contains("token shape", outcome.AbortReason);
        Assert.Equal(reported ? 1 : 0, outcome.CleanupFailures.Count);
    }

    [Fact]
    public async Task RunAsync_FuseOnASuccessWithoutTheCapturedId_ReportsALeftover()
    {
        var (outcome, _, _) = await RunAsync(
            Creating(Shape.Step),
            OnPost(() => StubHandler.Reply(HttpStatusCode.Created, $$"""{"message":"{{FakeTokens.Interaction()}}"}"""))
        );

        Assert.Contains("step 1 was cut short", Assert.Single(outcome.CleanupFailures));
    }

    [Theory]
    [InlineData(Shape.Step)]
    [InlineData(Shape.Series)]
    public async Task RunAsync_CancelledBeforeTheRequestLeaves_LeavesNoLeftover(Shape shape)
    {
        var (outcome, stub, _) = await RunAsync(
            Creating(shape),
            _ => Ok(),
            (line, cancellation) =>
            {
                if (line.Contains("step 1 of 1", StringComparison.Ordinal))
                {
                    cancellation.Cancel();
                }
            }
        );

        Assert.Equal("interrupted by the user", outcome.AbortReason);
        Assert.Empty(stub.Seen);
        Assert.Empty(outcome.CleanupFailures);
    }

    [Theory]
    [InlineData(Shape.Setup)]
    [InlineData(Shape.Step)]
    [InlineData(Shape.Series)]
    public async Task RunAsync_CancelledAfterTheRequestLeft_ReportsALeftover(Shape shape)
    {
        var (outcome, _, _) = await RunAsync(Creating(shape), OnPost(() => throw new OperationCanceledException()));

        Assert.Single(outcome.CleanupFailures);
    }

    [Fact]
    public async Task RunAsync_ReadThatGetsNoResponse_LeavesNoLeftover_EvenWithACleanup()
    {
        var (outcome, _, _) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                s.Step("0.a", "read, to put it back")
                    .Rest(HttpMethod.Get, $"/guilds/{guild}")
                    .Capture("afk_channel_id", out var original)
                    .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"afk_channel_id": {{original}} }""");
            },
            _ => throw new HttpRequestException("reset")
        );

        Assert.Empty(outcome.CleanupFailures);
    }

    [Theory]
    [InlineData((int)RestFailure.Refused)]
    [InlineData((int)RestFailure.RateLimited)]
    public async Task RunAsync_CreationThatWasRefusedOrRateLimited_LeavesNoLeftover(int failure)
    {
        foreach (var shape in Enum.GetValues<Shape>())
        {
            var harness = ScenarioHarness.Create(request =>
                request.Method == HttpMethod.Post ? ProbeRestResponse.Failed((RestFailure)failure, "not done") : Replies.Json(200, "{}")
            );

            var outcome = await harness.Runner.RunAsync(
                ScenarioPlans.Build(new Inline(Creating(shape))),
                ScenarioHarness.Settings(),
                TestContext.Current.CancellationToken
            );

            Assert.Empty(outcome.CleanupFailures);
        }
    }

    [Fact]
    public async Task RunAsync_AbortThrownByATransportThatTellsNothing_LeavesNoLeftover()
    {
        foreach (var shape in Enum.GetValues<Shape>())
        {
            var harness = ScenarioHarness.Create(request =>
                request.Method == HttpMethod.Post ? throw new ProbeAbortException("the budget is spent") : Replies.Json(200, "{}")
            );

            var outcome = await harness.Runner.RunAsync(
                ScenarioPlans.Build(new Inline(Creating(shape))),
                ScenarioHarness.Settings(),
                TestContext.Current.CancellationToken
            );

            Assert.False(outcome.Completed);
            Assert.Empty(outcome.CleanupFailures);
        }
    }

    [Fact]
    public async Task RunAsync_FuseOnTheResponseOfACleanupDelete_StillCountsTheResourceDeleted()
    {
        var (outcome, _, journal) = await RunAsync(Creating(Shape.Setup), request =>
            request.Method == HttpMethod.Post ? StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{Created}}"}""")
            : request.Method == HttpMethod.Delete ? StubHandler.Reply(HttpStatusCode.OK, $$"""{"topic":"{{FakeTokens.Interaction()}}"}""")
            : Ok()
        );

        Assert.Equal("deleted", Assert.Single(journal.Of("cleanup"))["outcome"]!.GetValue<string>());
        Assert.Empty(outcome.CleanupFailures);
        // The fuse still ends the run, and says why.
        Assert.False(outcome.Completed);
        Assert.Contains("token shape", outcome.AbortReason);
    }
}
