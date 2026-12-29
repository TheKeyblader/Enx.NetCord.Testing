using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// Whole runs of the thread points against a Discord that answers each REST step with its main expectation and, on the connections
/// of the run, sends the dispatches the windows of a step expect.
/// </summary>
public sealed class ThreadRunTests
{
    [Theory]
    [InlineData("UR-204")]
    [InlineData("UR-215")]
    public async Task Run_EveryAnswerAsExpected_EveryRequestAndWindowMatches(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null).Select(step => step.Number).Where(n => run.WindowVerdict(n) != "match")
        );
    }

    // The witness decides: a refusal is only asked once the same request passed where it must.
    [Theory]
    [InlineData("1.w2", "1.b")]
    [InlineData("1.w3", "1.c")]
    [InlineData("1.w4", "1.d")]
    [InlineData("2.w1", "2.a")]
    [InlineData("2.w2", "2.b")]
    [InlineData("5.r", "5")]
    public async Task Run_Ur215_AWitnessRefused_WhatItProvesIsNotAsked(string witness, string dependent)
    {
        var run = await ThreadRun.PlayAsync(
            "UR-215",
            replica => replica.Overrides[witness] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.DoesNotContain(dependent, run.Sent);
        Assert.Contains("3", run.Sent);
    }

    // Without the overwrite that denies it, the empty name says nothing about the order of the checks.
    [Fact]
    public async Task Run_Ur204_TheDenialDoesNotBite_TheEmptyNameIsNotAsked()
    {
        var run = await ThreadRun.PlayAsync("UR-204", replica => replica.Overrides["7.w"] = Replies.Json(201, """{"type":11}"""));

        Assert.DoesNotContain("7.a", run.Sent);
        Assert.DoesNotContain("7.b", run.Sent);
    }

    // No thread is deleted by its own ID at the end: the channels of the run take them with them.
    [Theory]
    [InlineData("UR-204")]
    [InlineData("UR-215")]
    public async Task Run_TheCleanup_DeletesTheChannelsOfTheRun_NotTheirThreads(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        var deleted = run
            .Requests.Where(request => request.IsCleanup && request.Method == HttpMethod.Delete)
            .Select(request => request.Path)
            .Where(path => path.StartsWith("/channels/", StringComparison.Ordinal) && !path.Contains("/permissions/"))
            .ToList();
        var channels = run.Plan.Setup.Count + run.Plan.Steps.Count(step => step.Number == "7.c");
        Assert.Equal(channels, deleted.Count);
    }
}

/// <summary>One simulated run of a scenario, behind the guard of a real run.</summary>
internal sealed record ThreadRun(ProbePlan Plan, GatewayFixture Fixture, IReadOnlyList<ProbeRestRequest> Requests)
{
    public IEnumerable<string> Sent => Requests.Where(request => !request.IsCleanup).Select(request => request.Step);

    public string RestVerdict(string step) => Verdict(step, "rest");

    public string WindowVerdict(string step) => Verdict(step, "gateway");

    public static async Task<ThreadRun> PlayAsync(string id, Action<PlanReplica>? arrange = null)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var fixture = new GatewayFixture { Guarded = true };
        var replica = new PlanReplica(plan, fixture.Configuration);
        arrange?.Invoke(replica);
        ScriptedWebSocketConnection? connection = null;
        fixture.Transports.Client = fixture.ScriptedClient((opened, _) => connection = opened, Ids.G1);
        var requests = new List<ProbeRestRequest>();
        var sequence = 100;

        var outcome = await fixture.RunAsync(plan, request =>
        {
            requests.Add(request);
            var response = replica.Answer(request);
            var window = request.IsCleanup ? null : plan.Steps.SingleOrDefault(s => s.Number == request.Step)?.Dispatches;
            foreach (var wanted in window?.Expectation.Ordered ?? [])
            {
                connection!.Push(Wire.Dispatch(wanted.Name, sequence++, Payload(wanted, replica).ToJsonString()));
            }

            return response;
        });

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Empty(fixture.Refusals);
        return new ThreadRun(plan, fixture, requests);
    }

    // The dispatch a window waits for, built from its own conditions.
    private static JsonNode Payload(DispatchMatcher wanted, PlanReplica replica)
    {
        JsonNode? data = new JsonObject { ["guild_id"] = Ids.G1, ["id"] = "800000000000000003" };
        foreach (var condition in wanted.Conditions)
        {
            JsonNode? value = condition.Value switch
            {
                JsonExpectation.IsReference reference => replica.Resolve(reference.Reference),
                JsonExpectation.Text text => text.Value,
                JsonExpectation.Number number => number.Value,
                JsonExpectation.Flag flag => flag.Value,
                JsonExpectation.Bits { Set: true } bits => bits.Mask,
                _ => throw new NotSupportedException($"No dispatch holds {condition.Value}."),
            };
            PlanReplica.Set(ref data, condition.Path, value);
        }

        return data!;
    }

    private string Verdict(string step, string subject) =>
        Fixture.Expectations(step).SingleOrDefault(entry => entry["subject"]!.GetValue<string>() == subject)?["verdict"]?.GetValue<string>()
        ?? "not sent";
}
