using Enx.NetCord.Testing.Probe.Cli;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class CommandLineTests
{
    [Fact]
    public void Parse_PlanWithOneScenario_IsAccepted()
    {
        var (args, error) = CommandLine.Parse(["plan", "UR-004"]);

        Assert.Null(error);
        var plan = Assert.IsType<PlanArgs>(args);
        Assert.Equal("UR-004", plan.ScenarioId);
        Assert.Null(plan.Steps);
    }

    [Fact]
    public void Parse_PlanWithSteps_KeepsTheTokens()
    {
        var (args, error) = CommandLine.Parse(["plan", "UR-004", "--steps", "1,3.a"]);

        Assert.Null(error);
        Assert.Equal(["1", "3.a"], Assert.IsType<PlanArgs>(args).Steps);
    }

    [Theory]
    [InlineData("Run")]
    [InlineData("RUN")]
    [InlineData("DOCTOR")]
    [InlineData("Plan")]
    [InlineData("List")]
    [InlineData("sweep ")]
    public void Parse_CommandNameWithAnotherCase_IsRefused(string command)
    {
        var (args, error) = CommandLine.Parse([command, "UR-004"]);

        Assert.Null(args);
        Assert.Contains("unknown command", error);
    }

    [Fact]
    public void Parse_PlanFollowedByAnotherCommand_IsRefused()
    {
        // `-- plan *` in a permission lets any suffix through: the tool itself must refuse it.
        var (args, error) = CommandLine.Parse(["plan", "UR-004", "run", "UR-005"]);

        Assert.Null(args);
        Assert.Contains("exactly one scenario", error);
    }

    [Theory]
    [InlineData("plan", "UR-004", "UR-005")]
    [InlineData("plan", "UR-004", "--out", "somewhere")]
    [InlineData("plan", "UR-004", "--dry-run")]
    [InlineData("plan", "UR-004", "--steps")]
    [InlineData("plan", "UR-004", "--steps", "1", "--steps", "2")]
    [InlineData("plan", "UR-004", "--steps", "1;rm")]
    [InlineData("plan", "ur-004")]
    [InlineData("plan", "UR-4")]
    [InlineData("plan")]
    [InlineData("list", "UR-004")]
    [InlineData("list", "--steps", "1")]
    [InlineData("configure", "x")]
    [InlineData("doctor", "x")]
    [InlineData("sweep", "now")]
    [InlineData("report")]
    [InlineData("report", "a.jsonl", "b.jsonl")]
    [InlineData("report", "a.jsonl", "--out", "x")]
    [InlineData("run")]
    [InlineData("run", "UR-004", "UR-004")]
    [InlineData("run", "UR-004", "--unknown")]
    [InlineData("run", "UR-004", "UR-005", "--steps", "1")]
    public void Parse_UnknownOrExtraArguments_AreRefused(params string[] args)
    {
        var (parsed, error) = CommandLine.Parse(args);

        Assert.Null(parsed);
        Assert.NotNull(error);
    }

    [Fact]
    public void Parse_NoArguments_IsRefused()
    {
        var (parsed, error) = CommandLine.Parse([]);

        Assert.Null(parsed);
        Assert.NotNull(error);
    }

    [Fact]
    public void Parse_RunWithSeveralScenariosAndOptions_IsAccepted()
    {
        var (args, error) = CommandLine.Parse(["run", "UR-004", "UR-005", "--out", "logs", "--dry-run"]);

        Assert.Null(error);
        var run = Assert.IsType<RunArgs>(args);
        Assert.Equal(["UR-004", "UR-005"], run.ScenarioIds);
        Assert.Equal("logs", run.OutputDirectory);
        Assert.True(run.DryRun);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("configure")]
    [InlineData("doctor")]
    [InlineData("sweep")]
    public void Parse_ArgumentlessCommands_AreAccepted(string command)
    {
        var (args, error) = CommandLine.Parse([command]);

        Assert.Null(error);
        Assert.NotNull(args);
    }

    [Fact]
    public async Task RunAsync_PlanFollowedByRun_ExitsWithRefusalAndSendsNothing()
    {
        var console = new ScriptedConsole();
        var services = TestServices.Create(console);

        var code = await ProbeApp.RunAsync(["plan", "UR-004", "run", "UR-005"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("error:", console.Text);
    }

    [Fact]
    public async Task RunAsync_LiveCommandWithoutASession_IsRefusedWithExitCode2()
    {
        var console = new ScriptedConsole("y");
        var services = TestServices.Create(console);

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("refused:", console.Text);
    }
}
