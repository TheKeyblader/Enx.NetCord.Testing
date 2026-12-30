using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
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
    private const string RemoveTheTimeout = "remove the timeout of the bot in $G1; if the run stopped during the timeout, then run sweep";

    [Theory]
    [InlineData("UR-204")]
    [InlineData("UR-205")]
    [InlineData("UR-206")]
    [InlineData("UR-207")]
    [InlineData("UR-208")]
    [InlineData("UR-215")]
    [InlineData("UR-223")]
    // $G5 is not configured in the run of the tests: the steps that read its emojis are not sent.
    [InlineData("UR-225", "2.f,2.c,2.d")]
    [InlineData("UR-226")]
    [InlineData("UR-228")]
    [InlineData("UR-231")]
    public async Task Run_EveryAnswerAsExpected_EveryRequestAndWindowMatches(string id, string unconfigured = "")
    {
        var run = await ThreadRun.PlayAsync(id);

        // A step sent on request is not part of a run without --steps.
        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest && !step.OnRequest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal(
            unconfigured.Split(',', StringSplitOptions.RemoveEmptyEntries),
            requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match")
        );
        Assert.Equal(
            [],
            run.Plan.Steps.Where(step => step.Dispatches is not null && !step.OnRequest)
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

    // A dispatch of a preparation that arrives a second late is taken by the window of its own step, not by the next one.
    [Theory]
    [InlineData("UR-204", "1.0b", "1")]
    [InlineData("UR-205", "6.b", "6")]
    [InlineData("UR-207", "1.0b", "1")]
    public async Task Run_ALateDispatch_IsTakenByTheWindowOfItsOwnStep(string id, string producer, string next)
    {
        var run = await ThreadRun.PlayAsync(id, late: Late);

        Assert.Equal("match", run.WindowVerdict(next));
        Assert.Equal("match", run.WindowVerdict(producer));
    }

    // Without the witness, what follows would be read as accepted, or as refused, for no reason.
    [Theory]
    [InlineData("UR-205", "1.b", """{"id":"800000000000000009","member_count":1}""", "1.r")]
    [InlineData("UR-206", "3.er", """[{"id":"800000000000000009","content":"probe ur206 locked"}]""", "3.f,3.g,3.h")]
    [InlineData("UR-206", "5.0r", """{"permission_overwrites":[]}""", "5.b,5.c,5.a,5.d,5.e")]
    [InlineData("UR-215", "1.w1r", """{"permission_overwrites":[]}""", "1.a")]
    public async Task Run_AReadThatDoesNotShowTheState_WhatRestsOnItIsNotSent(string id, string witness, string body, string dependents)
    {
        var run = await ThreadRun.PlayAsync(id, arrange: replica => replica.Overrides[witness] = Replies.Json(200, body));

        Assert.Contains(witness, run.Sent);
        Assert.All(dependents.Split(','), step => Assert.DoesNotContain(step, run.Sent));
    }

    // A witness that is a precondition is last: it holds back what it proves, and nothing that was still to be learnt.
    [Theory]
    [InlineData("UR-206", "6.w", 200, "{}", "6", "5.g")]
    [InlineData("UR-207", "5.c", 403, """{"code":50021,"message":"Cannot execute action on a system message"}""", "5.r", "3.c")]
    [InlineData("UR-215", "3", 400, """{"code":50035,"message":"Invalid Form Body"}""", "3.r", "5")]
    public async Task Run_APreconditionThatFails_HoldsBackWhatItProves(
        string id,
        string witness,
        int status,
        string body,
        string dependent,
        string before
    )
    {
        var run = await ThreadRun.PlayAsync(id, arrange: replica => replica.Overrides[witness] = Replies.Json(status, body));

        Assert.DoesNotContain(dependent, run.Sent);
        Assert.Contains(before, run.Sent);
    }

    // $Operator already a member: the pin proves nothing, so neither the gesture nor the reads are asked.
    [Fact]
    public async Task Run_Ur205_TheOperatorIsAlreadyAMember_ThePinIsNotAsked()
    {
        var run = await ThreadRun.PlayAsync("UR-205", arrange: replica =>
            replica.Overrides["221.8w"] = Replies.Json(200, """{"user_id":"1"}""")
        );

        Assert.DoesNotContain("221.8", run.Asked);
        Assert.All("221.8r,221.7a,221.7b".Split(','), step => Assert.DoesNotContain(step, run.Sent));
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
    [InlineData("6", "6.r,7,7.r")]
    [InlineData("7", "7.r")]
    [InlineData("221.1", "221.1d,221.1e,221.1r")]
    [InlineData("221.8", "221.8r,221.7a,221.7b")]
    public async Task Run_Ur205_AGestureSkipped_WhatRestsOnItIsNotSent(string skipped, string dependents)
    {
        var run = await ThreadRun.PlayAsync("UR-205", skipped);

        Assert.All(dependents.Split(','), step => Assert.DoesNotContain(step, run.Sent));
        Assert.All(dependents.Split(','), step => Assert.DoesNotContain(step, run.Asked));
        Assert.Contains("221.2a", run.Sent);
    }

    [Fact]
    public async Task Run_Ur206_TheGestureSkipped_ThePrivateThreadOfTheOperatorIsNotTouched()
    {
        var run = await ThreadRun.PlayAsync("UR-206", "5.6");

        Assert.Contains("5.6", run.Asked);
        Assert.DoesNotContain("5.g", run.Sent);
        Assert.Contains("6", run.Sent);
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

    // What the preparations before a window send. It is written here, not read from the window under test, which may be missing.
    private static (string Step, DispatchMatcher Dispatch)[] Late(ProbePlan plan)
    {
        Ref Captured(string number) => plan.Steps.Single(step => step.Number == number).Captures[0].Reference!;

        return plan.Id switch
        {
            // Step 1 refuses a MESSAGE_CREATE with the ID of the first message: that of 1.0a, ahead of the one of 1.0b.
            "UR-204" =>
            [
                ("1.0a", Dispatch.Named("MESSAGE_CREATE").Where("id", Json.Is(Captured("1.0a")))),
                (
                    "1.0b",
                    Dispatch.Named("MESSAGE_CREATE").Where("content", Json.Is("probe ur204 second")).Where("author.id", Json.Is(Ids.Bot))
                ),
            ],
            // The addition of 6.a is what ends the gesture of step 6: it must be gone before the gesture is asked.
            "UR-205" =>
            [
                (
                    "6.a",
                    Dispatch
                        .Named("THREAD_MEMBERS_UPDATE")
                        .Where("id", Json.Is(Captured("6.a")))
                        .Where("added_members[0].user_id", Json.Is(Ids.Bot))
                ),
                (
                    "6.b",
                    Dispatch
                        .Named("THREAD_MEMBERS_UPDATE")
                        .Where("id", Json.Is(Captured("6.a")))
                        .Where("removed_member_ids[0]", Json.Is(Ids.Bot))
                ),
            ],
            "UR-207" => [("1.0b", Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(Captured("1.0a"))))],
            _ => throw new NotSupportedException($"No late dispatch is written for {plan.Id}."),
        };
    }

    // No thread is deleted by its own ID at the end: the channels of the run take them with them.
    [Theory]
    [InlineData("UR-204", 2)]
    [InlineData("UR-205", 1)]
    [InlineData("UR-206", 5)]
    [InlineData("UR-207", 3)]
    [InlineData("UR-208", 2)]
    [InlineData("UR-215", 1)]
    [InlineData("UR-223", 3)]
    [InlineData("UR-225", 5)]
    [InlineData("UR-226", 1)]
    [InlineData("UR-228", 5)]
    [InlineData("UR-231", 3)]
    public async Task Run_TheCleanup_DeletesTheChannelsOfTheRun_NotTheirThreads(string id, int channels)
    {
        var run = await ThreadRun.PlayAsync(id);

        var deleted = run
            .Requests.Where(request => request.IsCleanup && request.Method == HttpMethod.Delete)
            .Select(request => request.Path)
            .Where(path => path.StartsWith("/channels/", StringComparison.Ordinal) && !path.Contains("/permissions/"));
        Assert.Equal(channels, deleted.Count());
    }

    // The hours of UR-225 1 and the 51 threads of UR-223 4 are only spent when --steps names them.
    [Theory]
    [InlineData("UR-223", "4", "4.0,4.a,4.b,4")]
    [InlineData("UR-225", "1", "1.a,1.b,1.p,1.c,1.w,1,1.e,1.f,1.g")]
    public void Plan_AHeavyStep_IsSentOnRequestOnly(string id, string named, string steps)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

        Assert.Equal(steps.Split(','), plan.Steps.Where(step => step.OnRequest).Select(step => step.Number));
        Assert.DoesNotContain(plan.Select(null), step => step.OnRequest);
        var selection = plan.Selection([named]);
        Assert.Equal(steps.Split(','), selection.Steps.Select(step => step.Number));
        Assert.Empty(selection.LeftOut);
    }

    // The waits of UR-225 1 are the two hours the point asks for.
    [Fact]
    public void Plan_Ur225_Step1_WaitsMoreThanTwiceTheArchivingDelay()
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-225")!);

        var waits = plan.Select(["1"]).Where(step => step.Trigger == StepTrigger.Wait).Select(step => step.WaitDuration).ToList();

        Assert.Equal(2, waits.Count);
        Assert.All(waits, wait => Assert.True(wait > TimeSpan.FromMinutes(60)));
    }

    // A forbidden second THREAD_LIST_SYNC: the point says one.
    [Fact]
    public async Task Run_Ur228_TwoThreadListSyncs_IsNoMatch()
    {
        var run = await ThreadRun.PlayAsync("UR-228", late: plan =>
        {
            var sync = plan.Steps.Single(step => step.Number == "1").Dispatches!.Expectation.Ordered[1];
            return [("1", sync), ("1", sync)];
        });

        Assert.Equal("mismatch", run.WindowVerdict("1"));
    }

    // A skipped gesture holds back exactly what rests on it: every other request is sent, every other gesture asked, and the
    // windows that open at it judge nothing. A gesture ended by Enter holds nothing back by itself: the read that proves it does
    // (below), and this replica answers as if it was made.
    [Theory]
    [InlineData("UR-228", "4.act", "", "4.s")]
    [InlineData("UR-228", "5.1", "", "5.1r")]
    [InlineData("UR-228", "5.5", "", "5.6,5.8r")]
    [InlineData("UR-231", "1.h", "1.b,1.f,1.l,2,2.b,2.r,1,1.r", "1")]
    [InlineData("UR-231", "5.h", "5", "5")]
    public async Task Run_AGestureSkipped_ExactlyWhatRestsOnItIsNotSent(string id, string skipped, string held, string unjudged)
    {
        var whole = await ThreadRun.PlayAsync(id);

        var run = await ThreadRun.PlayAsync(id, skipped);

        Assert.Equal(held.Split(',', StringSplitOptions.RemoveEmptyEntries), whole.Done.Except(run.Done));
        Assert.DoesNotContain(unjudged.Split(','), step => run.WindowVerdict(step) is not ("inconclusive" or "not sent"));
    }

    // Without the timeout that was asked, neither its removal nor what rests on it is asked.
    [Theory]
    // After the first round, 5.8 still proves that the bot writes: nothing is left to undo. After the second, nothing does.
    [InlineData("5.1r", "5.2,5.3,5.4", false)]
    [InlineData("5.6", "5.8,5.8r,5.9,5.10,5", true)]
    public async Task Run_Ur228_TheBotIsNotTimedOut_ExactlyWhatRestsOnItIsNotSent(string proof, string held, bool listed)
    {
        var whole = await ThreadRun.PlayAsync("UR-228");

        var run = await ThreadRun.PlayAsync("UR-228", arrange: replica => replica.Overrides[proof] = Replies.Json(200, "{}"));

        Assert.Equal(held.Split(','), whole.Done.Except(run.Done));
        Assert.Equal(listed ? [RemoveTheTimeout] : [], run.Pending);
    }

    // A timeout longer than the one asked: the write is refused, nothing is said of an expiry and the gesture stays listed.
    [Fact]
    public async Task Run_Ur228_TheBotStillCannotWrite_TheTimeoutStaysToBeRemoved()
    {
        var whole = await ThreadRun.PlayAsync("UR-228");
        Assert.Empty(whole.Pending);

        var run = await ThreadRun.PlayAsync("UR-228", arrange: replica =>
            replica.Overrides["5.8"] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
        );

        Assert.Equal("mismatch", run.RestVerdict("5.8"));
        Assert.Equal(["5.8r", "5.9", "5.10", "5"], whole.Done.Except(run.Done));
        Assert.Equal([RemoveTheTimeout], run.Pending);
    }

    // The write alone says the timeout is over: what the Gateway sent meanwhile is judged apart, and keeps nothing listed.
    [Fact]
    public async Task Run_Ur228_AThreadListSyncAtTheExpiry_IsSaidAndNothingIsLeftToUndo()
    {
        var run = await ThreadRun.PlayAsync("UR-228", late: _ =>
            [("5.8r", Dispatch.Named("THREAD_LIST_SYNC").Where("guild_id", Json.Is(Ids.G1)))]
        );

        Assert.Equal("match", run.RestVerdict("5.8"));
        Assert.Equal("mismatch", run.WindowVerdict("5.8r"));
        Assert.Empty(run.Pending);
    }

    // Without the gesture 5.5 the window judges nothing, and the message of the bot still proves that it may write.
    [Fact]
    public async Task Run_Ur228_TheSecondGestureSkipped_AnAcceptedMessageLeavesNothingToUndo()
    {
        var run = await ThreadRun.PlayAsync("UR-228", "5.5");

        Assert.Equal("inconclusive", run.WindowVerdict("5.8r"));
        Assert.Empty(run.Pending);
    }

    // The bot is not in the thread of the gesture: a membership of $Operator there is one the Gateway should not send.
    [Fact]
    public async Task Run_Ur228_MembersNamesTheOperator_IsSaid()
    {
        var run = await ThreadRun.PlayAsync("UR-228", late: plan =>
        {
            var step = plan.Steps.Single(s => s.Number == "5.4");
            var thread = plan.Steps.Single(s => s.Number == "5.3").Captures[0].Reference!;
            var window = step.Dispatches!.Expectation.Ordered;
            var named = window[1].Where("members", Json.Item(thread, "user_id", Json.Is(Ids.Operator)));
            return [("5.4", window[0]), ("5.4", named)];
        });

        Assert.Equal("mismatch", run.WindowVerdict("5.4"));
    }

    // UR-228 takes accesses from the bot by temporary roles only: no overwrite is written or removed by a step, and each role is taken back.
    [Fact]
    public async Task Run_Ur228_TheBotOnlyEverTakesItsAccessThroughRolesOfTheRun()
    {
        var run = await ThreadRun.PlayAsync("UR-228");

        Assert.DoesNotContain(run.Requests, request => request.Path.Contains("/permissions/"));
        var given = run.Requests.Where(r => r.Method == HttpMethod.Put && r.Path.Contains($"/members/{Ids.Bot}/roles/")).ToList();
        Assert.Equal(4, given.Count);
        Assert.All(given, put => Assert.Contains(run.Requests, r => r.Method == HttpMethod.Delete && r.Path == put.Path));
    }

    // The 50083 of the two points and the lock: the bot lets MANAGE_THREADS go before the followup that must not owe it anything.
    [Fact]
    public async Task Run_Ur231_TheFollowupIsSentWithoutManageThreads()
    {
        var run = await ThreadRun.PlayAsync("UR-231");

        var sent = run.Sent.ToList();
        Assert.True(sent.IndexOf("1.d") < sent.IndexOf("1"));
        Assert.True(sent.IndexOf("2") < sent.IndexOf("1.d"));
    }

    // The writes that name a user are by hand: not one request of the run names one.
    [Theory]
    [InlineData("UR-223")]
    [InlineData("UR-231")]
    public async Task Run_ThreadPoints_NoMemberOfAThreadIsNamedByAWrite(string id)
    {
        var run = await ThreadRun.PlayAsync(id);

        Assert.All(run.Requests.Where(request => request.Method != HttpMethod.Get && request.Path.Contains("/thread-members/")), request =>
            Assert.EndsWith("/thread-members/@me", request.Path)
        );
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

    /// <summary>The requests sent and the gestures asked, in the order of the plan.</summary>
    public IEnumerable<string> Done =>
        Plan.Steps.Select(step => step.Number).Where(number => Sent.Contains(number) || Asked.Contains(number));

    /// <summary>What the run leaves to be undone by hand, from its journal as <c>report</c> reads it.</summary>
    public IEnumerable<string> Pending =>
        Fixture
            .Journal.Of("by_hand")
            .GroupBy(entry => entry["gesture"]!.GetValue<string>())
            .Where(entries => entries.Last()["state"]!.GetValue<string>() == "pending")
            .Select(entries => entries.Key);

    public string RestVerdict(string step) => Verdict(step, "rest");

    public string WindowVerdict(string step) => Verdict(step, "gateway");

    public static async Task<ThreadRun> PlayAsync(
        string id,
        string? skipped = null,
        Action<PlanReplica>? arrange = null,
        Func<ProbePlan, (string Step, DispatchMatcher Dispatch)[]>? late = null,
        ProbeConfiguration? configuration = null,
        IReadOnlyList<string>? steps = null
    )
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var fixture = new GatewayFixture(configuration: configuration) { Guarded = true };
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
        var delayed = (late?.Invoke(plan) ?? []).ToLookup(entry => entry.Step, entry => entry.Dispatch);
        var timers = new List<ITimer>();
        var transport = new ScriptedTransport(request =>
        {
            requests.Add(request);
            var response = replica.Answer(request);
            var step = request.IsCleanup ? null : plan.Steps.SingleOrDefault(s => s.Number == request.Step);
            if (step is not null && delayed.Contains(step.Number))
            {
                // A second later, in virtual time: after the response, and after the next request if nothing waits for it.
                var matchers = delayed[step.Number].ToList();
                timers.Add(
                    fixture.Time.CreateTimer(
                        _ => matchers.ForEach(matcher => Push(matcher.Name, Payload(matcher, replica))),
                        null,
                        TimeSpan.FromSeconds(1),
                        Timeout.InfiniteTimeSpan
                    )
                );
                return response;
            }

            foreach (var matcher in step?.Dispatches?.Expectation.Ordered ?? [])
            {
                Push(matcher.Name, Payload(matcher, replica));
            }

            return response;
        });

        var running = fixture
            .Runner(transport: transport)
            .RunAsync(plan, GatewayFixture.Settings(steps), TestContext.Current.CancellationToken);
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
            Fill(ref data, condition.Path, condition.Value, replica);
        }

        return data!;
    }

    // Writes what a condition asks at a path of a payload; several conditions may complete one list.
    private static void Fill(ref JsonNode? data, string path, JsonExpectation expected, PlanReplica replica)
    {
        if (expected == Json.Absent || expected == Json.AbsentOrNull)
        {
            return;
        }

        var held = Held(data, path);
        switch (expected)
        {
            // The list holds what the other conditions of the path write in it, and nothing more.
            case JsonExpectation.CountAtMost:
                Write(ref data, path, held ?? new JsonArray());
                return;
            case JsonExpectation.Holds holds:
                var ids = held as JsonArray ?? [];
                ids.Add(JsonValue.Create(replica.Resolve(holds.Reference)));
                Write(ref data, path, ids);
                return;
            case JsonExpectation.Item item:
                var list = held as JsonArray ?? [];
                var id = replica.Resolve(item.Id);
                JsonNode? element = list.OfType<JsonObject>().FirstOrDefault(e => e["id"]?.ToString() == id);
                if (element is null)
                {
                    element = new JsonObject { ["id"] = id };
                    list.Add(element);
                }

                Fill(ref element, item.Path, item.Value, replica);
                Write(ref data, path, list);
                return;
            case JsonExpectation.Entry entry:
                var keyed = held as JsonObject ?? new JsonObject();
                var key = replica.Resolve(entry.Key);
                JsonNode? value = keyed[key]?.DeepClone() ?? new JsonObject();
                Fill(ref value, entry.Path, entry.Value, replica);
                keyed[key] = value;
                Write(ref data, path, keyed);
                return;
            case JsonExpectation.IsReference reference:
                Write(ref data, path, replica.Resolve(reference.Reference));
                return;
            case JsonExpectation.Text text:
                Write(ref data, path, text.Value);
                return;
            case JsonExpectation.Number number:
                Write(ref data, path, number.Value);
                return;
            case JsonExpectation.Flag flag:
                Write(ref data, path, flag.Value);
                return;
            case JsonExpectation.Bits bits:
                Write(ref data, path, bits.Set ? bits.Mask : 0);
                return;
            case JsonExpectation.PresentValue:
                Write(ref data, path, held ?? new JsonObject());
                return;
            default:
                throw new NotSupportedException($"No dispatch holds {expected}.");
        }

        // A node already in the payload stays where it is: it was completed in place.
        static void Write(ref JsonNode? root, string at, JsonNode? value)
        {
            if (value is null || value.Parent is null)
            {
                PlanReplica.Set(ref root, at, value);
            }
        }
    }

    private static JsonNode? Held(JsonNode? data, string path) => JsonPath.TryGet(data, path, out var held) ? held : null;

    private static JsonObject Interaction(InteractionCompletion wanted, PlanReplica replica) =>
        new()
        {
            ["id"] = "800000000000000001",
            ["token"] = "replica-interaction-token",
            ["type"] = (int)wanted.Kind,
            ["application_id"] = Ids.App,
            ["guild_id"] = Ids.G1,
            ["channel_id"] = replica.Resolve(wanted.Channel!),
            // A command is named by its ID, a component by its custom_id.
            ["data"] = wanted.CommandRef is { } command
                ? new JsonObject { ["id"] = replica.Resolve(command) }
                : new JsonObject { ["custom_id"] = wanted.CustomId },
            ["member"] = new JsonObject
            {
                ["user"] = new JsonObject { ["id"] = wanted.Actor == HumanActor.Second ? Ids.Second : Ids.Operator },
            },
        };

    private string Verdict(string step, string subject) =>
        Fixture.Expectations(step).SingleOrDefault(entry => entry["subject"]!.GetValue<string>() == subject)?["verdict"]?.GetValue<string>()
        ?? "not sent";
}
