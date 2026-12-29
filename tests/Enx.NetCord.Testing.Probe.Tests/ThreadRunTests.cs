using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// Whole runs of the thread points against a Discord that answers each REST step with its main expectation, sends the dispatches
/// the windows of a step expect, and a user who makes every gesture, or skips one.
/// </summary>
public sealed class ThreadRunTests
{
    [Theory]
    [InlineData("UR-204")]
    [InlineData("UR-205")]
    [InlineData("UR-206")]
    [InlineData("UR-207")]
    [InlineData("UR-208")]
    [InlineData("UR-215")]
    public async Task Run_EveryAnswerAsExpected_EveryRequestAndWindowMatches(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null)
                .Select(step => step.Number)
                .Where(n => run.WindowVerdict(n) != "match")
        );
        Assert.Equal([], run.Plan.Steps.Where(step => step.Human is not null).Select(step => step.Number).Except(run.Asked));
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
        var run = await ThreadRun.PlayAsync("UR-215", arrange: replica =>
            replica.Overrides[witness] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.DoesNotContain(dependent, run.Sent);
        Assert.Contains("3", run.Sent);
    }

    // Without the overwrite that denies it, the empty name says nothing about the order of the checks.
    [Fact]
    public async Task Run_Ur204_TheDenialDoesNotBite_TheEmptyNameIsNotAsked()
    {
        var run = await ThreadRun.PlayAsync("UR-204", arrange: replica => replica.Overrides["7.w"] = Replies.Json(201, """{"type":11}"""));

        Assert.DoesNotContain("7.a", run.Sent);
        Assert.DoesNotContain("7.b", run.Sent);
    }

    // A skipped gesture: what reads its effect is not sent, and nothing else is held back.
    [Theory]
    [InlineData("6", "6.r,7.r")]
    [InlineData("7", "7.r")]
    [InlineData("221.1", "221.1d,221.1e,221.1r")]
    public async Task Run_Ur205_AGestureSkipped_WhatRestsOnItIsNotSent(string skipped, string dependents)
    {
        var run = await ThreadRun.PlayAsync("UR-205", skipped);

        Assert.All(dependents.Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.Contains("221.2a", run.Sent);
    }

    // A denial that was not written back holds back what rests on it: nothing is deleted on the strength of a permission kept.
    [Theory]
    [InlineData("3.0g", "3.a,3.b,3.c,3.d")]
    [InlineData("3.1h", "3.e,3.f,3.g,3.h")]
    public async Task Run_Ur206_TheDenialFails_WhatRestsOnItIsNotSent(string denial, string dependents)
    {
        var run = await ThreadRun.PlayAsync("UR-206", arrange: replica =>
        {
            replica.Overrides[denial] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""");
            replica.Overrides[denial + "r"] = Replies.Json(200, """{"permission_overwrites":[]}""");
        });

        Assert.All(dependents.Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.Contains("6", run.Sent);
    }

    // No thread is deleted by its own ID at the end: the channels of the run take them with them.
    [Theory]
    [InlineData("UR-204", 2)]
    [InlineData("UR-205", 1)]
    [InlineData("UR-206", 5)]
    [InlineData("UR-207", 3)]
    [InlineData("UR-208", 2)]
    [InlineData("UR-215", 1)]
    public async Task Run_TheCleanup_DeletesTheChannelsOfTheRun_NotTheirThreads(string id, int channels)
    {
        var run = await ThreadRun.PlayAsync(id);

        var deleted = run
            .Requests.Where(request => request.IsCleanup && request.Method == HttpMethod.Delete)
            .Select(request => request.Path)
            .Where(path => path.StartsWith("/channels/", StringComparison.Ordinal) && !path.Contains("/permissions/"));
        Assert.Equal(channels, deleted.Count());
    }

    // The writes that name a user are by hand: not one request of the run names one.
    [Fact]
    public async Task Run_Ur205_NoMemberOfAThreadIsNamedByAWrite()
    {
        var run = await ThreadRun.PlayAsync("UR-205");

        Assert.All(run.Requests.Where(request => request.Method != HttpMethod.Get && request.Path.Contains("/thread-members/")), request =>
            Assert.EndsWith("/thread-members/@me", request.Path)
        );
    }
}

/// <summary>One simulated run of a scenario, behind the guard of a real run.</summary>
internal sealed record ThreadRun(
    ProbePlan Plan,
    GatewayFixture Fixture,
    IReadOnlyList<ProbeRestRequest> Requests,
    IReadOnlyList<string> Asked
)
{
    public IEnumerable<string> Sent => Requests.Where(request => !request.IsCleanup).Select(request => request.Step);

    public string RestVerdict(string step) => Verdict(step, "rest");

    public string WindowVerdict(string step) => Verdict(step, "gateway");

    public static async Task<ThreadRun> PlayAsync(string id, string? skipped = null, Action<PlanReplica>? arrange = null)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var fixture = new GatewayFixture { Guarded = true };
        var replica = new PlanReplica(plan, fixture.Configuration);
        arrange?.Invoke(replica);
        ScriptedWebSocketConnection? connection = null;
        fixture.Transports.Client = fixture.ScriptedClient((opened, _) => connection = opened, Ids.G1);
        var sequence = 100;
        void Push(string type, JsonNode data) => connection!.Push(Wire.Dispatch(type, sequence++, data.ToJsonString()));

        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var asked = new List<string>();
        fixture.Say = text =>
        {
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            var number = fixture.Runtime.CurrentStep!;
            asked.Add(number);
            var step = plan.Steps.Single(s => s.Number == number);
            if (number == skipped)
            {
                lines.Writer.TryWrite("skip");
            }
            else if (step.Human!.Completion is InteractionCompletion interaction)
            {
                var data = Interaction(interaction, replica);
                Remember(step, data, replica);
                Push("INTERACTION_CREATE", data);
            }
            else if (step.Human.Completion is EventCompletion wanted)
            {
                Remember(step, Payload(wanted.Matcher, replica), replica);

                // What a gesture sends beyond the fact that ends it: the dispatches of its window.
                foreach (var matcher in step.Dispatches?.Expectation.Ordered ?? [wanted.Matcher])
                {
                    Push(matcher.Name, Payload(matcher, replica));
                }
            }
            else
            {
                lines.Writer.TryWrite(string.Empty);
            }
        };

        var requests = new List<ProbeRestRequest>();
        var transport = new ScriptedTransport(request =>
        {
            requests.Add(request);
            var response = replica.Answer(request);
            var step = request.IsCleanup ? null : plan.Steps.SingleOrDefault(s => s.Number == request.Step);
            foreach (var matcher in step?.Dispatches?.Expectation.Ordered ?? [])
            {
                Push(matcher.Name, Payload(matcher, replica));
            }

            return response;
        });

        var running = fixture.Runner(transport: transport).RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Empty(fixture.Refusals);
        return new ThreadRun(plan, fixture, requests, asked);
    }

    // What a gesture captures is read by later steps: the replica keeps it, as it keeps the IDs of its own answers.
    private static void Remember(ProbeStep step, JsonNode data, PlanReplica replica)
    {
        foreach (var capture in step.Captures)
        {
            if (capture.Reference is { } reference && data[capture.Path] is { } value)
            {
                replica.Know(reference.Label, value.GetValue<string>());
            }
        }
    }

    // The dispatch a window waits for, built from its own conditions.
    private static JsonNode Payload(DispatchMatcher wanted, PlanReplica replica)
    {
        JsonNode? data = new JsonObject { ["guild_id"] = Ids.G1, ["id"] = "800000000000000003" };
        foreach (var condition in wanted.Conditions)
        {
            if (condition.Value == Json.Absent)
            {
                continue;
            }

            JsonNode? value = condition.Value switch
            {
                JsonExpectation.IsReference reference => replica.Resolve(reference.Reference),
                JsonExpectation.Text text => text.Value,
                JsonExpectation.Number number => number.Value,
                JsonExpectation.Flag flag => flag.Value,
                JsonExpectation.Bits { Set: true } bits => bits.Mask,
                JsonExpectation.PresentValue => new JsonObject(),
                _ => throw new NotSupportedException($"No dispatch holds {condition.Value}."),
            };
            PlanReplica.Set(ref data, condition.Path, value);
        }

        return data!;
    }

    private static JsonObject Interaction(InteractionCompletion wanted, PlanReplica replica) =>
        new()
        {
            ["id"] = "800000000000000001",
            ["token"] = "replica-interaction-token",
            ["type"] = (int)wanted.Kind,
            ["application_id"] = Ids.App,
            ["guild_id"] = Ids.G1,
            ["channel_id"] = replica.Resolve(wanted.Channel!),
            ["data"] = new JsonObject { ["id"] = replica.Resolve(wanted.CommandRef!) },
            ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
        };

    private string Verdict(string step, string subject) =>
        Fixture.Expectations(step).SingleOrDefault(entry => entry["subject"]!.GetValue<string>() == subject)?["verdict"]?.GetValue<string>()
        ?? "not sent";
}
