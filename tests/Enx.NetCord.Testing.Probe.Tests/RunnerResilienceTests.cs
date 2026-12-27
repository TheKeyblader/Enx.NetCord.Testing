using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The cleanup runs whatever goes wrong; a creation whose ID is lost is reported with the gesture to make.</summary>
public sealed class RunnerResilienceTests
{
    /// <summary>A journal that fails for some entries, like a full disk would.</summary>
    private sealed class FlakyJournal(IJournal inner, Func<string, string?, bool> fails) : IJournal
    {
        public long Write(string kind, string? step, JsonObject? fields = null) =>
            fails(kind, step) ? throw new IOException("disk full") : inner.Write(kind, step, fields);
    }

    private static RunSettings Settings(IReadOnlyList<string>? steps = null) =>
        new("101500", steps, "1.0.0+test", "none", new JsonObject { ["id"] = Ids.Bot }, Ids.Bot);

    private static (ScenarioRunner Runner, MemoryJournal Memory, ScriptedTransport Transport) Create(
        Func<ProbeRestRequest, ProbeRestResponse> script,
        Func<string, string?, bool>? journalFails = null
    )
    {
        var memory = new MemoryJournal();
        var transport = new ScriptedTransport(script);
        IJournal journal = journalFails is null ? memory.Writer : new FlakyJournal(memory.Writer, journalFails);
        var runner = new ScenarioRunner(
            transport,
            journal,
            Ids.Configuration(),
            TargetPolicy.From(Ids.Configuration()),
            memory.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );
        return (runner, memory, transport);
    }

    private static Exception Failure(string name) =>
        name switch
        {
            "InvalidOperationException" => new InvalidOperationException("boom"),
            "IOException" => new IOException("boom"),
            "ArgumentException" => new ArgumentException("boom"),
            _ => new System.Text.Json.JsonException("boom"),
        };

    [Theory]
    [InlineData("InvalidOperationException")]
    [InlineData("IOException")]
    [InlineData("ArgumentException")]
    [InlineData("JsonException")]
    public async Task RunAsync_AnyExceptionFromTheTransport_AbortsTheRunAndStillUnwindsTheCleanup(string exceptionName)
    {
        var (runner, memory, transport) = Create(request =>
            request.Path == $"/channels/{Ids.TempChannel}" && request.Method == HttpMethod.Patch
                ? throw Failure(exceptionName)
                : ScenarioRunnerTests.Conforming(request)
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        Assert.Contains($"unexpected {exceptionName}", outcome.AbortReason);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        Assert.Equal($"/channels/{Ids.TempChannel}", transport.Requests[^1].Path);
        Assert.Equal("deleted", memory.Of("cleanup").Single()["outcome"]!.GetValue<string>());
        Assert.Equal("aborted", memory.Of("run.end").Single()["outcome"]!.GetValue<string>());
        Assert.Empty(outcome.CleanupFailures);
    }

    [Fact]
    public async Task RunAsync_JournalThatFailsMidRun_StillDeletesTheChannelAndTheDm()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming, journalFails: (kind, step) =>
            kind == "step.start" && step == "5"
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["4", "5"]),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        Assert.Contains("unexpected IOException", outcome.AbortReason);
        Assert.Equal(
            [$"/channels/{Ids.Dm}", $"/channels/{Ids.TempChannel}"],
            transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
    }

    [Fact]
    public async Task RunAsync_JournalThatFailsRightAfterTheCreation_StillDeletesTheCreatedChannel()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming, journalFails: (kind, _) => kind == "resource");

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        var delete = Assert.Single(transport.Requests, r => r.Method == HttpMethod.Delete);
        Assert.Equal($"/channels/{Ids.TempChannel}", delete.Path);
    }

    [Fact]
    public async Task RunAsync_CreationCutShortAfterTheRequestLeft_ReportsTheLostResourceAndTheSweepGesture()
    {
        // The handler wrote the response to the journal, the fuse stopped the run: the caller never got the ID.
        var (runner, memory, transport) = Create(request =>
            request.Method == HttpMethod.Post && request.Path == $"/guilds/{Ids.G1}/channels"
                ? throw new RedactionFailureException("a token shape was still present")
                : ScenarioRunnerTests.Conforming(request)
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        var gesture = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("{channel}", gesture);
        Assert.Contains("probe-…-101500", gesture);
        Assert.Contains("sweep", gesture);
        Assert.Equal(gesture, memory.Of("run.end").Single()["leftovers"]![0]!.GetValue<string>());
        Assert.DoesNotContain(transport.Requests, r => r.Method == HttpMethod.Delete);
        Assert.Contains("NOT cleaned", SummaryWriter.Build(memory.Text.Split('\n')));
    }

    [Fact]
    public async Task RunAsync_CancellationDuringTheCreation_AlsoReportsTheLostResource()
    {
        var (runner, _, _) = Create(request =>
            request.Method == HttpMethod.Post && request.Path == $"/guilds/{Ids.G1}/channels"
                ? throw new OperationCanceledException()
                : ScenarioRunnerTests.Conforming(request)
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("interrupted by the user", outcome.AbortReason);
        Assert.Contains("sweep", Assert.Single(outcome.CleanupFailures));
    }

    [Fact]
    public async Task RunAsync_DmOpenedByStep4a_IsClosedAtTheEnd_AndNotWhenTheStepFailed()
    {
        var (okRunner, _, okTransport) = Create(ScenarioRunnerTests.Conforming);
        var (failRunner, failMemory, failTransport) = Create(request =>
            request.Path == "/users/@me/channels"
                ? Replies.Json(403, """{"code":50007,"message":"Cannot send messages to this user"}""")
                : ScenarioRunnerTests.Conforming(request)
        );
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        await okRunner.RunAsync(plan, Settings(["4"]), TestContext.Current.CancellationToken);
        await failRunner.RunAsync(plan, Settings(["4"]), TestContext.Current.CancellationToken);

        Assert.Contains(okTransport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/channels/{Ids.Dm}");
        Assert.Equal(
            [$"/channels/{Ids.TempChannel}"],
            failTransport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
        Assert.Single(failMemory.Of("cleanup"));
    }

    [Theory]
    [InlineData("expectation")]
    [InlineData("resource")]
    [InlineData("observation")]
    public async Task RunAsync_JournalThatFailsRightAfterTheDmIsOpened_StillClosesTheDm(string failingKind)
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming, journalFails: (kind, step) =>
            kind == failingKind && step == "4.a"
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["4"]),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        Assert.Contains(transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/channels/{Ids.Dm}");
    }

    [Fact]
    public async Task RunAsync_DmThatCannotBeClosed_IsReportedWithAManualGesture()
    {
        var (runner, _, _) = Create(request =>
            request.Method == HttpMethod.Delete && request.Path == $"/channels/{Ids.Dm}"
                ? Replies.Json(403, """{"code":50001,"message":"Missing Access"}""")
                : ScenarioRunnerTests.Conforming(request)
        );

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["4"]),
            TestContext.Current.CancellationToken
        );

        var gesture = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("step 4.a", gesture);
        Assert.Contains("{dm}", gesture);
    }

    [Fact]
    public async Task RunAsync_RunEndThatCannotBeWritten_DoesNotHideTheOutcome()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming, journalFails: (kind, _) => kind == "run.end");

        var outcome = await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        Assert.Contains("journal could not be completed", outcome.AbortReason);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
    }
}
