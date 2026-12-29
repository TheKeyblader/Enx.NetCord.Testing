using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Whole runs of the poll points (UR-104, UR-233) against a replica of a Discord, behind the guard of a real run.</summary>
public sealed class PollRunTests
{
    [Theory]
    [InlineData("UR-104")]
    [InlineData("UR-233")]
    public async Task Run_EveryAnswerAsExpected_EveryRequestAndWindowMatches(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest && !step.OnRequest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null && !step.OnRequest)
                .Select(step => step.Number)
                .Where(number => run.WindowVerdict(number) != "match")
        );
        Assert.Equal([], run.Plan.Steps.Where(step => step.Human is not null && !step.OnRequest).Select(s => s.Number).Except(run.Asked));
    }

    // Ending a poll and reading the voters of an answer other than 1 are refused by the guard: no step may try.
    [Theory]
    [InlineData("UR-104")]
    [InlineData("UR-233")]
    public async Task Run_APollScenario_NeverEndsAPoll(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        Assert.DoesNotContain(run.Requests, request => request.Path.EndsWith("/expire", StringComparison.Ordinal));
    }

    // The hour of a natural end is only spent when --steps names it.
    [Fact]
    public void Plan_Ur233_TheNaturalEnd_IsSentOnRequestOnly()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-233")!);

        Assert.DoesNotContain(plan.Select(null), step => step.OnRequest);
        var selection = plan.Selection(["0.connect", "3", "4"]);
        Assert.Equal(
            ["3.0", "3.a", "4.0", "4.w", "4.c", "3.v", "3.w", "3", "3.t", "4"],
            selection.Steps.Where(step => step.OnRequest).Select(step => step.Number)
        );
    }

    // The conversion to components V2 would take the poll away: it is the last edit of its message.
    [Theory]
    [InlineData("1.a", "1")]
    [InlineData("1.d", "1")]
    [InlineData("1.m", "1.n")]
    public void Plan_Ur233_TheConversion_IsTheLastEditOfItsMessage(string edit, string conversion)
    {
        var numbers = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-233")!).Steps.Select(step => step.Number).ToList();

        Assert.True(numbers.IndexOf(edit) < numbers.IndexOf(conversion));
    }

    // Without the poll of $Operator, neither its edit, its end nor the reads of its result are asked or sent.
    [Fact]
    public async Task Run_Ur233_ThePollOfTheOperatorIsNotCreated_WhatRestsOnItIsNotSent()
    {
        var run = await ThreadRun.PlayAsync("UR-233", "2.h");

        Assert.All("2.b,2.r,2.t".Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.DoesNotContain("2.e", run.Asked);
        Assert.Contains("8.0", run.Sent);
    }
}
