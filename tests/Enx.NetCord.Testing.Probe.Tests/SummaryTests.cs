using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class SummaryTests
{
    private static async Task<MemoryJournal> RunAsync(Func<ProbeRestRequest, ProbeRestResponse> script, params string[] steps)
    {
        var journal = new MemoryJournal();
        var runner = new ScenarioRunner(
            new ScriptedTransport(script),
            journal.Writer,
            Ids.Configuration(),
            TargetPolicy.From(Ids.Configuration()),
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { });
        var settings = new RunSettings("101500", steps.Length == 0 ? null : steps, "1.0.0+abc1234", "none (13 requests, about 7 s, 0 IDENTIFY)");
        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), settings, TestContext.Current.CancellationToken);
        return journal;
    }

    [Fact]
    public async Task Build_ConformingRun_HasTheHeaderTheTableAndNoRawId()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming);

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("# UR-004 — PATCH /channels/{channel_id}", summary);
        Assert.Contains("- **Tool**: 1.0.0+abc1234", summary);
        Assert.Contains("- **plan_hash**: ", summary);
        Assert.Contains("- **Substitution**: $CH1 -> {channel}", summary);
        Assert.Contains("- **Outcome**: completed", summary);
        Assert.Contains("| Step | Title | Expected | Observed | Verdict |", summary);
        Assert.Contains("| 1.a | rate_limit_per_user below the minimum |", summary);
        Assert.Contains("| match |", summary);
        Assert.Contains("- {channel}: deleted", summary);
        Assert.DoesNotMatch(@"\d{17,}", summary);
        Assert.DoesNotContain("## Differences", summary);
    }

    [Fact]
    public async Task Build_MismatchAndInconclusive_AreListedWithTheirReasonAndEvidence()
    {
        var journal = await RunAsync(
            request => request.Path == $"/channels/{Ids.CH2}" ? Replies.Json(403, """{"message":"Missing Access","code":50001}""", seq: 42) : ScenarioRunnerTests.Conforming(request),
            "3", "4.b");

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("## Differences and inconclusive steps", summary);
        Assert.Contains("- **3.b** — mismatch: observed the anticipated alternative \"access checked first\"", summary);
        Assert.Contains("(evidence: seq 42)", summary);
        Assert.Contains("- **4.b** — inconclusive:", summary);
        Assert.Contains("(alternative \"access checked first\")", summary);
        Assert.Contains("403, code 50001", summary);
    }

    [Fact]
    public async Task Build_KnownIdsBecomeAliases_AndTheOthersBecomePlaceholders()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "4");

        var summary = SummaryWriter.Build([.. journal.Text.Split('\n'), """{"seq":99,"kind":"observation","step":"4.b","name":"stray","value":"seen 777777777777777777"}"""]);

        Assert.Contains("{dm}", summary);
        Assert.DoesNotContain(Ids.Dm, summary);
        Assert.Contains("<id>", summary);
    }

    [Fact]
    public async Task Build_FailedCleanup_IsShownWithTheGestureToDoByHand()
    {
        var journal = await RunAsync(request => request.Method == HttpMethod.Delete ? Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""") : ScenarioRunnerTests.Conforming(request), "5");

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("- {channel}: failed — to do by hand: delete the channel {channel}", summary);
        Assert.Contains("- NOT cleaned: delete the channel {channel}", summary);
    }

    [Fact]
    public async Task Build_DamagedLine_IsSkipped()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "5");

        var summary = SummaryWriter.Build(["{not json", .. journal.Text.Split('\n')]);

        Assert.Contains("# UR-004", summary);
    }

    [Fact]
    public async Task Report_RegeneratesTheSummaryNextToTheJournal_OfflineAndWithoutAnyConfiguration()
    {
        using var directory = new TempDirectory();
        Directory.CreateDirectory(directory.Path);
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "5");
        var path = Path.Combine(directory.Path, "UR-004-20261203T101500Z.jsonl");
        await File.WriteAllTextAsync(path, journal.Text, TestContext.Current.CancellationToken);
        var console = new ScriptedConsole();

        var code = await ProbeApp.RunAsync(["report", path], TestServices.Create(console), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains("# UR-004", await File.ReadAllTextAsync(Path.ChangeExtension(path, ".md"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("missing.jsonl")]
    [InlineData("notes.txt")]
    public async Task Report_FileThatIsNotAnExistingJournal_IsRefused(string name)
    {
        var console = new ScriptedConsole();

        var code = await ProbeApp.RunAsync(["report", Path.Combine(Path.GetTempPath(), "probe-no-such-" + name)], TestServices.Create(console), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
    }
}
