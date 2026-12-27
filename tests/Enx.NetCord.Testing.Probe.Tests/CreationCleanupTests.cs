using System.Net;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A resource is registered for the cleanup before the response that created it is journaled (MP-01D): the redaction fuse (or a
/// full disk) that stops the write of the <c>rest</c> entry must not leave the resource behind. These runs go through the real
/// handler chain over a stub message handler.
/// </summary>
public sealed class CreationCleanupTests
{
    private const string Created = "500000000000000010";
    private const string Created2 = "500000000000000011";

    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-904";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    /// <summary>A 201 whose body holds a token the registry does not know, so that the fuse refuses the entry.</summary>
    private static HttpResponseMessage Leaky(string id) =>
        StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{id}}","note":"{{FakeTokens.Interaction()}}"}""");

    private static async Task<(RunOutcome Outcome, StubHandler Stub, MemoryJournal Journal)> RunAsync(
        Action<ScenarioBuilder> describe,
        Func<HttpRequestMessage, HttpResponseMessage> respond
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
        runtime.Policy.KnowBot(Ids.Bot);
        var stub = new StubHandler(respond);
        var transport = new HandlerRestTransport(new HttpMessageInvoker(new ProbeHttpHandler(stub, runtime, time)));
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            configuration,
            runtime.Policy,
            journal.Redactor,
            runtime.Budget,
            time,
            _ => { }
        );

        var outcome = await time.CompleteAsync(
            runner.RunAsync(ScenarioPlans.Build(new Inline(describe)), ScenarioHarness.Settings(), TestContext.Current.CancellationToken)
        );
        return (outcome, stub, journal);
    }

    private static List<string> Deletions(StubHandler stub) =>
        [.. stub.Seen.Where(r => r.Method == HttpMethod.Delete).Select(r => r.RequestUri!.AbsolutePath["/api/v10".Length..])];

    private static void AssertStoppedByTheFuseAndCleanedUp(RunOutcome outcome, MemoryJournal journal)
    {
        Assert.False(outcome.Completed);
        Assert.Contains("token shape", outcome.AbortReason);
        Assert.Single(journal.Of("redaction.failure"));
        Assert.All(journal.Of("cleanup"), c => Assert.Equal("deleted", c["outcome"]!.GetValue<string>()));
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task RunAsync_FuseOnTheCreationOfATemporaryChannel_StillDeletesIt()
    {
        var (outcome, stub, journal) = await RunAsync(
            s =>
            {
                var channel = s.TempTextChannel(s.Guild("G1"), "mp01d");
                s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{channel}");
            },
            request => request.Method == HttpMethod.Post ? Leaky(Created) : StubHandler.Reply(HttpStatusCode.OK, "{}")
        );

        Assert.Equal([$"/channels/{Created}"], Deletions(stub));
        AssertStoppedByTheFuseAndCleanedUp(outcome, journal);
    }

    [Fact]
    public async Task RunAsync_FuseOnTheResponseOfAStepWithCaptureAndCleanup_StillRunsTheCleanup()
    {
        var (outcome, stub, journal) = await RunAsync(
            s =>
                s.Step("1", "open a DM")
                    .Rest(HttpMethod.Post, $"/users/@me/channels")
                    .Json($$"""{"recipient_id": {{s.User("Operator")}} }""")
                    .Capture("id", out var dm)
                    .Cleanup(HttpMethod.Delete, $"/channels/{dm}"),
            request => request.Method == HttpMethod.Post ? Leaky(Created) : StubHandler.Reply(HttpStatusCode.OK, "{}")
        );

        Assert.Equal([$"/channels/{Created}"], Deletions(stub));
        AssertStoppedByTheFuseAndCleanedUp(outcome, journal);
    }

    [Fact]
    public async Task RunAsync_FuseOnAnUnwantedCreation_CaptureIfCreated_StillDeletesWhatDiscordCreated()
    {
        var (outcome, stub, journal) = await RunAsync(
            s =>
                s.Step("1", "invalid creation")
                    .Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels")
                    .Json($$"""{"name": ""}""")
                    .CaptureIfCreated("id", out var created)
                    .Cleanup(HttpMethod.Delete, $"/channels/{created}")
                    .Expect(Expect.Status(400)),
            request => request.Method == HttpMethod.Post ? Leaky(Created) : StubHandler.Reply(HttpStatusCode.OK, "{}")
        );

        Assert.Equal([$"/channels/{Created}"], Deletions(stub));
        AssertStoppedByTheFuseAndCleanedUp(outcome, journal);
    }

    [Fact]
    public async Task RunAsync_FuseOnTheSecondItemOfASeries_DeletesBothItems()
    {
        var posts = 0;
        var (outcome, stub, journal) = await RunAsync(
            s =>
                s.Step("1", "two channels")
                    .Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels")
                    .Json($$"""{"name": "probe-x"}""")
                    .Times(2)
                    .CaptureEach("id", out var channels)
                    .CleanupEach(HttpMethod.Delete, channel => ProbeRoute.From("/channels/", channel)),
            request =>
                request.Method != HttpMethod.Post ? StubHandler.Reply(HttpStatusCode.OK, "{}")
                : ++posts == 1 ? StubHandler.Reply(HttpStatusCode.Created, $$"""{"id":"{{Created}}"}""")
                : Leaky(Created2)
        );

        Assert.Equal([$"/channels/{Created2}", $"/channels/{Created}"], Deletions(stub));
        AssertStoppedByTheFuseAndCleanedUp(outcome, journal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_RequestCutShortBeforeItsResponse_SaysWhatMayBeLeftBehind(bool series)
    {
        var runner = ScenarioHarness.Create(request =>
            request.Method == HttpMethod.Post ? throw new OperationCanceledException() : Replies.Json(200, "{}")
        );
        var plan = ScenarioPlans.Build(
            new Inline(s =>
            {
                var step = s.Step("1", "create")
                    .Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels")
                    .Json($$"""{"name": "probe-x"}""");
                if (series)
                {
                    step.Times(2)
                        .CaptureEach("id", out var channels)
                        .CleanupEach(HttpMethod.Delete, channel => ProbeRoute.From("/channels/", channel));
                }
                else
                {
                    step.Capture("id", out var channel).Cleanup(HttpMethod.Delete, $"/channels/{channel}");
                }
            })
        );

        var outcome = await runner.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        var gesture = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("step 1", gesture);
        Assert.Contains("sweep", gesture);
        Assert.Equal(gesture, runner.Journal.Of("run.end").Single()["leftovers"]![0]!.GetValue<string>());
    }
}
