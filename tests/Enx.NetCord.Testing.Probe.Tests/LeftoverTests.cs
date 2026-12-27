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
                var channel = s.TempTextChannel(guild, "ur900-leftover");
                s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{channel}");
                return;
            }

            var step = s.Step("1", "create").Rest(HttpMethod.Post, $"/guilds/{guild}/channels").Json($$"""{"name": "probe-ur900"}""");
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
        var time = new DelayClock();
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

    /// <summary>A server error on the first POST only: a series goes on after it, unlike after a network error.</summary>
    private static Func<HttpRequestMessage, HttpResponseMessage> ServerErrorOnFirstPost()
    {
        var posts = 0;
        return request =>
            request.Method != HttpMethod.Post ? Ok()
            : ++posts == 1 ? StubHandler.Reply(HttpStatusCode.BadGateway, "{}")
            : StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{Created}}"}""");
    }

    [Theory]
    [InlineData(Shape.Setup, "the creation of the channel {channel}")]
    [InlineData(Shape.Step, "step 1 was cut short")]
    [InlineData(Shape.Series, "step 1 was cut short")]
    public async Task RunAsync_CreationThatGetsAServerError_IsReportedAsALeftover(Shape shape, string expected)
    {
        var (outcome, _, _) = await RunAsync(Creating(shape), ServerErrorOnFirstPost());

        var leftover = Assert.Single(outcome.CleanupFailures);
        Assert.Contains(expected, leftover);
        Assert.Contains("(server error 502)", leftover);
        Assert.Contains("run `sweep` to remove", leftover);
    }

    [Theory]
    [InlineData("emojis")]
    [InlineData("stickers")]
    public async Task RunAsync_AnExpressionCreationThatGetsAServerError_IsOneSweepRemoves(string kind)
    {
        var (outcome, _, _) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                var step = s.Step("1", "create");
                if (kind == "emojis")
                {
                    step.Rest(HttpMethod.Post, $"/guilds/{guild}/emojis")
                        .Json(ProbeJson.FromLiteral("""{"name":"probe_ur900_<run>"}"""))
                        .CaptureIfCreated("id", out var emoji)
                        .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/emojis/{emoji}");
                }
                else
                {
                    step.Rest(HttpMethod.Post, $"/guilds/{guild}/stickers")
                        .Form("file", ProbeFile.Text("a.txt", "a"), ("name", "probe_ur900_<run>"))
                        .CaptureIfCreated("id", out var sticker)
                        .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/stickers/{sticker}");
                }
            },
            ServerErrorOnFirstPost()
        );

        Assert.Contains("run `sweep` to remove", Assert.Single(outcome.CleanupFailures));
    }

    /// <summary>A step that times a member out and removes the timeout afterwards: nothing <c>sweep</c> can see.</summary>
    private static void Timeouts(ScenarioBuilder scenario, params string[] numbers)
    {
        var guild = scenario.Guild("G1");
        foreach (var number in numbers)
        {
            scenario
                .Step(number, "timeout of a member")
                .Rest(HttpMethod.Patch, $"/guilds/{guild}")
                .Json($$"""{"name": "probe-ur900"}""")
                .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"communication_disabled_until": null}""");
        }
    }

    private static Func<HttpRequestMessage, HttpResponseMessage> ServerErrorOnPatches(params int[] failing)
    {
        var patches = 0;
        return request =>
            request.Method == HttpMethod.Patch && failing.Contains(++patches)
                ? StubHandler.Reply(HttpStatusCode.InternalServerError, "{}")
                : Ok();
    }

    [Fact]
    public async Task RunAsync_ChangeThatSweepCannotFind_SaysWhatToCheck()
    {
        var (outcome, _, _) = await RunAsync(s => Timeouts(s, "1"), ServerErrorOnPatches(1));

        var leftover = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("`sweep` cannot find it", leftover);
        Assert.Contains("what \"timeout of a member\" did", leftover);
        Assert.Contains("PATCH /guilds/$G1 with {\"communication_disabled_until\":null}", leftover);
        Assert.DoesNotContain("run `sweep`", leftover);
    }

    [Fact]
    public async Task RunAsync_TwoDoubtfulChangesWithTheSameUndo_AreReportedOnce()
    {
        var (outcome, _, _) = await RunAsync(s => Timeouts(s, "1", "2"), ServerErrorOnPatches(1, 2));

        Assert.Contains("step 1 was cut short", Assert.Single(outcome.CleanupFailures));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RunAsync_DoubtfulChangeThatARegisteredCleanupUndoes_LeavesNoLeftover(int failing)
    {
        var (outcome, _, journal) = await RunAsync(s => Timeouts(s, "1", "2"), ServerErrorOnPatches(failing));

        Assert.Equal("restored", Assert.Single(journal.Of("cleanup"))["outcome"]!.GetValue<string>());
        Assert.Empty(outcome.CleanupFailures);
    }

    // UR-092: step 1 reads the text and registers giving it back, step 2 changes it and would empty it; only step 2 gets no answer.
    [Theory]
    [InlineData("description", false)]
    [InlineData("name", true)]
    public async Task RunAsync_DoubtfulChange_IsCoveredByARestorationOfTheSameFieldsOnly(string restored, bool leftover)
    {
        var (outcome, _, journal) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                var read = s.Step("1", "read, to put it back")
                    .Rest(HttpMethod.Get, $"/guilds/{guild}")
                    .Capture("description", out var original);
                if (restored == "name")
                {
                    read.Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"name": {{original}} }""");
                }
                else
                {
                    read.Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"description": {{original}} }""");
                }

                s.Step("2", "change the description")
                    .Rest(HttpMethod.Patch, $"/guilds/{guild}")
                    .Json($$"""{"description": "probe-ur900"}""")
                    .Cleanup(HttpMethod.Patch, $"/guilds/{guild}", $$"""{"description": null}""");
            },
            request =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    return StubHandler.Reply(HttpStatusCode.OK, """{"description":"before"}""");
                }

                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return body.Contains("probe-ur900", StringComparison.Ordinal) ? StubHandler.Reply(HttpStatusCode.BadGateway, "{}") : Ok();
            }
        );

        Assert.Equal("restored", Assert.Single(journal.Of("cleanup"))["outcome"]!.GetValue<string>());
        Assert.Equal(leftover ? 1 : 0, outcome.CleanupFailures.Count);
    }

    [Fact]
    public async Task RunAsync_ServerErrorThatTheStepExpects_LeavesNoLeftover()
    {
        var (outcome, _, _) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                s.Step("1", "create")
                    .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
                    .Json($$"""{"name": "probe-ur900"}""")
                    .CaptureIfCreated("id", out var channel)
                    .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
                    .Expect(Expect.Status(201).Or("observed", Expect.Status(500)));
            },
            OnPost(() => StubHandler.Reply(HttpStatusCode.InternalServerError, "{}"))
        );

        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task RunAsync_TemporaryMessageThatGetsAServerError_DoesNotOfferSweep()
    {
        var (outcome, _, _) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                var channel = s.TempTextChannel(guild, "ur900-leftover");
                var message = s.TempMessage(channel, "hello");
                s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{channel}/messages/{message}");
            },
            request =>
                request.Method != HttpMethod.Post ? Ok()
                : request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
                    ? StubHandler.Reply(HttpStatusCode.BadGateway, "{}")
                : StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{Created}}"}""")
        );

        var leftover = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("the creation of the message {message}", leftover);
        Assert.Contains("`sweep` cannot find it", leftover);
        Assert.DoesNotContain("run `sweep`", leftover);
    }

    [Fact]
    public async Task RunAsync_FuseOnTheFirstCleanupDelete_StillDeletesTheOtherResource()
    {
        var posts = 0;
        var deletes = 0;
        var (outcome, stub, journal) = await RunAsync(
            s =>
            {
                var guild = s.Guild("G1");
                var first = s.TempTextChannel(guild, "first");
                s.TempTextChannel(guild, "second");
                s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{first}");
            },
            request =>
                request.Method == HttpMethod.Post
                    ? StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{(++posts == 1 ? Created : "500000000000000011")}}"}""")
                : request.Method == HttpMethod.Delete && ++deletes == 1
                    ? StubHandler.Reply(HttpStatusCode.OK, $$"""{"topic":"{{FakeTokens.Interaction()}}"}""")
                : Ok()
        );

        Assert.Equal(2, stub.Seen.Count(r => r.Method == HttpMethod.Delete));
        Assert.Equal(["deleted", "deleted"], journal.Of("cleanup").Select(e => e["outcome"]!.GetValue<string>()));
        Assert.Empty(outcome.CleanupFailures);
        Assert.Contains("token shape", outcome.AbortReason);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_ReadThatGetsNoUsableResponse_LeavesNoLeftover_EvenWithACleanup(bool serverError)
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
            _ => serverError ? StubHandler.Reply(HttpStatusCode.BadGateway, "{}") : throw new HttpRequestException("reset")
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
