using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// UR-128: the plan of the two groups, the state of the portal that stops each, the shapes that stand for the contents, and runs
/// against scripted transports.
/// </summary>
public sealed class Ur128ScenarioTests
{
    private const long Intent = 1L << 19;

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur128MessageContent());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static string[] Numbers(params string[]? selection) => [.. Scenario.Select(selection).Select(s => s.Number)];

    [Fact]
    public void Catalog_HoldsUr128() => Assert.NotNull(ScenarioCatalog.Default.Find("UR-128"));

    [Fact]
    public void Plan_HoldsTheCasesOfThePoint()
    {
        foreach (var letter in "abcdefghjklm")
        {
            Assert.Contains(Scenario.Steps, s => s.Number.StartsWith(letter + ".", StringComparison.Ordinal));
        }

        Assert.Equal(StepTrigger.NotAutomated, Step("i").Trigger);
        Assert.Contains("MP-UR022A", Step("i").Reason);
    }

    [Fact]
    public void Plan_TheGroupOfKToMIsSentOnlyOnRequest()
    {
        var byDefault = Numbers();
        var asked = Numbers("k", "l", "m");

        Assert.DoesNotContain(byDefault, n => n[0] is 'k' or 'l' or 'm');
        Assert.Contains("a.1", byDefault);
        Assert.Contains("0.connect", asked);
        Assert.Contains("k.z2", asked);
        Assert.DoesNotContain(asked, n => n is "0.flags" or "e.0" || n.StartsWith("a.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("j")]
    public void Selection_OfACaseOfAToJ_AsksForThePortalStateAndTheConnection(string token)
    {
        var numbers = Numbers(token);

        Assert.Equal("0.flags", numbers[0]);
        Assert.Contains("0.connect", numbers);
    }

    [Fact]
    public void Plan_EveryGestureWithAMentionIsTheOperatorsAndTheBotSendsNone()
    {
        var bodies = Scenario.Steps.Select(s => s.Request?.Body?.RenderForPlan()).OfType<string>().ToList();

        Assert.DoesNotContain(bodies, body => body.Contains("<@", StringComparison.Ordinal) || body.Contains('@'));
        Assert.All(Scenario.Steps, s => Assert.Null(s.Request?.Exemption));
        Assert.All(Scenario.Steps.Where(s => s.Human is not null), s => Assert.Equal(HumanActor.Operator, s.Human!.Completion.Actor));
    }

    [Fact]
    public void Plan_NoCompletionIdentifiesAMessageByItsContent()
    {
        var conditions = Scenario
            .Steps.Select(s => s.Human?.Completion)
            .OfType<EventCompletion>()
            .SelectMany(c => c.Matcher.Conditions)
            .ToList();

        Assert.DoesNotContain(conditions, c => c.Path.EndsWith("content", StringComparison.Ordinal) || c.Path == "poll");
    }

    [Fact]
    public void Plan_ContentIsOnlyEverJudgedAndRecordedByItsShape()
    {
        var judged = Scenario
            .Steps.SelectMany(s => s.Expectation is { } e ? e.Body.Concat(e.Alternatives.SelectMany(a => a.Expectation.Body)) : [])
            .Concat(
                Scenario
                    .Steps.Select(s => s.Dispatches?.Expectation)
                    .OfType<DispatchExpectation>()
                    .SelectMany(e => e.Ordered.Concat(e.Alternatives.SelectMany(a => a.Expectation.Ordered)))
                    .SelectMany(m => m.Conditions)
            )
            .Where(b => b.Path.EndsWith("content", StringComparison.Ordinal) || b.Path == "poll" || b.Path == "$")
            .ToList();

        Assert.NotEmpty(judged);
        Assert.All(judged, b => Assert.True(b.Value.IsShape, b.Path + " = " + b.Value.Describe()));
        Assert.All(Scenario.Steps.SelectMany(s => s.Observes).Where(o => o.Path is not ("code" or "message")), o =>
            Assert.True(o.ShapeOnly, o.Path)
        );
        Assert.All(
            Scenario
                .Steps.Select(s => s.Dispatches?.Expectation)
                .OfType<DispatchExpectation>()
                .SelectMany(e => e.Ordered)
                .Select(m => m.ObservedPaths),
            Assert.Empty
        );
    }

    [Fact]
    public void Plan_TheForwardOfAnUnreadableMessageExpectsTheRefusalOfTheFake()
    {
        var expectation = Step("l.1").Expectation!;

        Assert.Equal(403, expectation.Status);
        Assert.Equal(160014, expectation.ErrorCode);
        Assert.Contains(expectation.Alternatives, a => a.Expectation is { Status: 400, ErrorCode: 160014 });
        Assert.Equal(50021, Step("m.1").Expectation!.ErrorCode);
        Assert.Equal(50021, Step("m.4").Expectation!.ErrorCode);
        Assert.Contains("Channels:Join", Plan.PlanRenderer.Render(Scenario, null), StringComparison.Ordinal);
        Assert.DoesNotContain("Channels:Join", Scenario.Requires);
    }

    [Fact]
    public void Plan_TheStepsThatNeedTheIntentOffAreHeldWithoutItsProof()
    {
        foreach (var number in new[] { "k.r1", "k.r2", "k.r3", "k.r4", "k.r5", "k.r6", "k.r7", "l.1", "m.1", "m.2", "m.4" })
        {
            Assert.Contains(Step(number).Needs!, r => r.Label == "{intentOff}");
        }
    }

    [Theory]
    [InlineData("0.flags", 0L, false)]
    [InlineData("0.flags", Intent, true)]
    [InlineData("0.flags", 1L << 18, true)]
    [InlineData("k.off2", Intent, false)]
    [InlineData("k.off2", 1L << 15, true)]
    // k to m: only the intent of an unverified application (the limited flag) lets them go.
    [InlineData("k.0", Intent, true)]
    [InlineData("k.0", 1L << 18, false)]
    [InlineData("k.0", Intent | (1L << 18), false)]
    [InlineData("k.0", 0L, false)]
    public void PortalState_IsReadInTheFlagsOfTheApplication(string number, long flags, bool matches)
    {
        var result = Judge(Step(number).Expectation!, new JsonObject { ["id"] = Ids.App, ["flags"] = flags });

        Assert.Equal(matches ? Verdict.Match : Verdict.Mismatch, result.Verdict);
        Assert.Equal(!matches, result.Alternative is not null);
    }

    // What the user is told to do after a wrong state: never to launch again with the intent off.
    [Theory]
    [InlineData("0.flags", 0L, "MESSAGE_CONTENT is disabled in the portal: enable it and launch again")]
    [InlineData(
        "k.0",
        0L,
        "MESSAGE_CONTENT is disabled in the portal: enable it, leave it enabled, launch again, and turn it off when k.off1 asks"
    )]
    [InlineData("k.0", 1L << 18, "the intent is that of a verified application: k to m are for an unverified test application")]
    [InlineData("k.0", Intent | (1L << 18), "the intent is that of a verified application: k to m are for an unverified test application")]
    [InlineData(
        "k.off2",
        Intent,
        "MESSAGE_CONTENT still shows as enabled: make sure it is enabled, launch again, and turn it off (and save) when k.off1 asks"
    )]
    [InlineData("k.z2", 0L, "MESSAGE_CONTENT still shows as disabled in the portal: enable it and save (nothing to launch again)")]
    public void PortalState_WhenWrong_SaysWhatToDo(string number, long flags, string expected)
    {
        var result = Judge(Step(number).Expectation!, new JsonObject { ["id"] = Ids.App, ["flags"] = flags });

        Assert.Equal(expected, result.Alternative);
    }

    [Fact]
    public void Plan_TheReadsWithoutTheIntentWaitForTheChangeAndOneIsMadeAgain()
    {
        var numbers = Scenario.Steps.Select(s => s.Number).ToList();

        Assert.Equal(["k.off1", "k.wait1", "k.off2", "k.wait2", "k.r1"], numbers.Skip(numbers.IndexOf("k.off1")).Take(5));
        Assert.All(new[] { "k.wait1", "k.wait2" }, n => Assert.Equal(StepTrigger.Wait, Step(n).Trigger));
        Assert.True(numbers.IndexOf("k.r8") > numbers.IndexOf("m.4"));
        Assert.True(numbers.IndexOf("k.r8") < numbers.IndexOf("k.z1"));
        Assert.Equal(Step("k.r1").Request!.Route.Render(), Step("k.r8").Request!.Route.Render());
        Assert.Equal(Step("k.r1").Expectation!.Body, Step("k.r8").Expectation!.Body);
    }

    [Theory]
    [InlineData("e.1")]
    [InlineData("k.6")]
    public void Plan_TheWindowOfARoleMentionDependsOnTheBotHoldingTheRole(string number) =>
        Assert.Contains(Step(number).Dispatches!.Expectation.Scope, r => r.Label.StartsWith("{holder", StringComparison.Ordinal));

    [Theory]
    [InlineData("", true)]
    [InlineData("the text of somebody", false)]
    public void Shape_JudgesAContentWithoutQuotingIt(string content, bool matches)
    {
        var expectation = Expect
            .Status(200)
            .WithBody("content", Json.Empty)
            .Or("the content is readable", Expect.Status(200).WithBody("content", Json.NotEmpty));

        var result = Judge(expectation, new JsonObject { ["content"] = content });

        Assert.Equal(matches ? Verdict.Match : Verdict.Mismatch, result.Verdict);
        var written = result.Observed.ToJsonString() + result.ObservedText + result.Reason + result.Expected.ToJsonString();
        Assert.DoesNotContain("somebody", written, StringComparison.Ordinal);
        Assert.Contains(content.Length == 0 ? "content = empty" : "content = non-empty", result.ObservedText, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_OfAnElementOfAList_QuotesNeitherTheListNorTheElement()
    {
        var list = new JsonArray(
            new JsonObject { ["id"] = Ids.CH1, ["content"] = "secret words" },
            new JsonObject { ["id"] = Ids.CH2, ["content"] = "other words" }
        );
        var reference = new ScenarioBuilder().Channel("CH1");
        var expectation = Expect.Status(200).WithBody("$", Json.Item(reference, "content", Json.Empty));

        var result = ExpectationEvaluator.Evaluate(expectation, Response(list, 200), _ => Ids.CH1);

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.DoesNotContain("words", result.Observed.ToJsonString() + result.ObservedText + result.Reason, StringComparison.Ordinal);
        Assert.Contains("non-empty", result.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_OfAPoll_IsOmittedOrNonEmptyAndNeverItsQuestion()
    {
        var expectation = Expect.Status(200).WithBody("poll", Json.Omitted);

        Assert.Equal(Verdict.Match, Judge(expectation, new JsonObject()).Verdict);
        var present = Judge(expectation, new JsonObject { ["poll"] = new JsonObject { ["question"] = "a private question" } });
        Assert.Equal(Verdict.Mismatch, present.Verdict);
        Assert.DoesNotContain("private", present.ObservedText + present.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Shape_Fields_GivesTheNamesWithAWordEach()
    {
        var message = new JsonObject
        {
            ["content"] = "words",
            ["embeds"] = new JsonArray(),
            ["poll"] = null,
            ["type"] = 0,
        };

        var shape = ContentShape.Fields(true, message).ToJsonString();

        Assert.Equal("""{"content":"non-empty","embeds":"empty","poll":"null","type":"non-empty"}""", shape);
        Assert.Equal("\"absent\"", ContentShape.Fields(false, null).ToJsonString());
    }

    [Theory]
    [InlineData(400, 160014, null, "160014 with the status 400")]
    [InlineData(200, null, "", "accepted, the copy empty")]
    [InlineData(200, null, "words", "accepted, the copy readable")]
    [InlineData(200, null, null, "accepted, without a readable copy")]
    [InlineData(403, 50013, null, "refused as forbidden with another code")]
    [InlineData(400, 50035, null, "refused with another code")]
    public void Alternatives_OfTheForwardOfAnUnreadableMessage(int status, int? code, string? content, string expected)
    {
        var body = code is { } value
            ? new JsonObject { ["code"] = value, ["message"] = "refused" }
            : new JsonObject
            {
                ["message_snapshots"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = content } }),
            };

        var result = Judge(Step("l.1").Expectation!, body, status);

        Assert.Equal((Verdict.Mismatch, expected), (result.Verdict, result.Alternative));
    }

    [Theory]
    [InlineData("m.1", 403, 160014, "judged unreadable before its type (403 160014)")]
    [InlineData("m.4", 200, null, "accepted")]
    [InlineData("m.4", 400, 50035, "refused with another code")]
    [InlineData("d.3", 403, 160014, "refused as unreadable although the application has the intent")]
    [InlineData("a.3", 200, null, null)]
    public void Alternatives_OfTheOtherForwards(string number, int status, int? code, string? expected)
    {
        var body = code is { } value ? new JsonObject { ["code"] = value, ["message"] = "refused" } : new JsonObject();

        var result = Judge(Step(number).Expectation!, body, status);

        Assert.Equal((Verdict.Mismatch, expected), (result.Verdict, result.Alternative));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("k", "l", "m")]
    public async Task Run_OfADiscordThatAnswersAsTheFakeDoes_MatchesEveryStepAndWritesNoWordsOfOthers(params string[]? steps)
    {
        var run = await RunAsync(new Play { Steps = steps }, TestContext.Current.CancellationToken);

        Assert.Empty(run.Fixture.Refusals);
        Assert.Null(run.Outcome.AbortReason);
        Assert.Empty(run.Outcome.CleanupFailures);
        Assert.Empty(run.Outcome.Undos);
        AssertEveryStepHeld(run, steps);
        Assert.Equal(steps is null ? 12 : 7, run.Fixture.Journal.Of("human").Count(e => (string?)e["outcome"] == "done"));
        // What another account wrote never reaches the journal, a forwarded message included.
        Assert.DoesNotContain(Foreign, run.Fixture.Journal.Text, StringComparison.Ordinal);
        // What the operator wrote is judged and observed by its shape only.
        var judged = run
            .Fixture.Journal.Entries.Where(e => (string?)e["kind"] is "expectation" or "observation" or "step.end")
            .Select(e => e.ToJsonString());
        Assert.All(judged, entry => Assert.DoesNotContain(Words, entry, StringComparison.Ordinal));
    }

    // Every rerun the documentation announces: what it selects is enough for each of its steps to be judged.
    [Theory]
    [InlineData("a", "j")]
    [InlineData("b")]
    [InlineData("a", "c")]
    [InlineData("a", "d")]
    [InlineData("e")]
    [InlineData("f")]
    [InlineData("f", "h")]
    [InlineData("g")]
    [InlineData("k", "l", "m")]
    public async Task Run_OfAnAnnouncedRerun_JudgesEveryStepItSelects(params string[] steps)
    {
        var run = await RunAsync(new Play { Steps = steps }, TestContext.Current.CancellationToken);

        Assert.Empty(run.Fixture.Refusals);
        Assert.Null(run.Outcome.AbortReason);
        Assert.Empty(run.Outcome.CleanupFailures);
        AssertEveryStepHeld(run, steps);
    }

    [Theory]
    [InlineData("a.1", "c.1", "c.2", "j.1")]
    [InlineData("k.1", "k.3", "k.4")]
    public async Task Run_WithTheMessageOfAGestureSkipped_WhatNamesItIsInconclusive(string skipped, params string[] dependents)
    {
        var steps = skipped[0] == 'k' ? new[] { "k", "l", "m" } : null;

        var run = await RunAsync(new Play { Steps = steps, Skipped = [skipped] }, TestContext.Current.CancellationToken);

        Assert.Null(run.Outcome.AbortReason);
        var verdicts = run.Fixture.Verdicts();
        Assert.All(dependents, number => Assert.Equal((number, "inconclusive"), (number, verdicts.GetValueOrDefault(number))));
        Assert.Empty(run.Outcome.CleanupFailures);
    }

    [Theory]
    [InlineData(null, "match", "e.1", "e.2")]
    [InlineData("k", "match", "k.6", "k.r3")]
    public async Task Run_WhenTheBotDoesNotHoldTheRole_NothingAboutARoleMentionIsJudged(string? group, string other, params string[] held)
    {
        var steps = group is null ? null : new[] { "k", "l", "m" };

        var run = await RunAsync(new Play { Steps = steps, NoRole = true }, TestContext.Current.CancellationToken);

        var verdicts = run.Fixture.Verdicts();
        Assert.Equal("mismatch", verdicts[group is null ? "e.held" : "k.held"]);
        Assert.All(held, number => Assert.Equal((number, "inconclusive"), (number, verdicts[number])));
        // What does not depend on the role is judged all the same.
        Assert.Equal(other, verdicts[group is null ? "e.3" : "k.r1"]);
    }

    [Theory]
    [InlineData("forgotten")]
    [InlineData("skipped")]
    [InlineData("never disabled")]
    public async Task Run_OfKToM_KeepsTheIntentToEnableUntilItIsReadEnabled(string how)
    {
        var play = new Play { Steps = ["k", "l", "m"] };
        play = how switch
        {
            "forgotten" => play with { ForgetToEnable = true },
            "skipped" => play with { Skipped = ["k.z1"] },
            _ => play with { KeepTheIntent = true },
        };

        var run = await RunAsync(play, TestContext.Current.CancellationToken);

        Assert.NotEqual("match", run.Fixture.Verdicts().GetValueOrDefault("k.z2"));
        Assert.Contains("MESSAGE CONTENT intent back ON", Assert.Single(run.Outcome.Undos).Gesture, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task Run_WhenTheSessionReadsTheContentAnyway_NamesTheAlternative()
    {
        var run = await RunAsync(new Play { Steps = ["a"], Readable = true }, TestContext.Current.CancellationToken);

        var window = run.Fixture.Expectations("a.1");
        Assert.Contains(window, e => (string?)e["alternative"] == "the content is readable");
        Assert.DoesNotContain(window, e => e.ToJsonString().Contains(Words, StringComparison.Ordinal));
    }

    [Fact(Timeout = 30_000)]
    public async Task Run_WithTheIntentDisabledInThePortal_SendsNothingAfterTheStateAndAsksNoGesture()
    {
        var run = await RunAsync(new Play { Steps = ["a"], Flags = 0 }, TestContext.Current.CancellationToken);

        Assert.Empty(run.Fixture.Journal.Of("human"));
        Assert.Equal(["0.flags"], run.Sent.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step));
        Assert.Empty(run.Outcome.CleanupFailures);
        Assert.Contains(run.Sent, r => r.IsCleanup);
    }

    [Fact(Timeout = 30_000)]
    public async Task Run_OfKToM_WithTheIntentStillEnabledAfterTheGesture_StopsThereAndSendsNoForward()
    {
        var run = await RunAsync(new Play { Steps = ["k", "l", "m"], KeepTheIntent = true }, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["k.0", "k.role", "k.held", "k.2", "k.4", "k.w1", "k.w2", "k.w3", "k.w4", "k.w5", "k.off2"],
            run.Sent.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step)
        );
        var state = Assert.Single(run.Fixture.Expectations("k.off2"));
        Assert.Equal(Step("k.off2").Expectation!.Alternatives.Single().Label, (string?)state["alternative"]);
    }

    // The state is refused before anything is asked of the user: there is nothing to turn back on.
    [Theory]
    [InlineData(1L << 18)]
    [InlineData(Intent | (1L << 18))]
    public async Task Run_OfKToM_OnAVerifiedApplication_AsksNoGestureAndLeavesNothingToUndo(long flags)
    {
        var run = await RunAsync(new Play { Steps = ["k", "l", "m"], Flags = flags }, TestContext.Current.CancellationToken);

        Assert.Equal("mismatch", run.Fixture.Verdicts()["k.0"]);
        Assert.Equal(["k.0"], run.Sent.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step));
        Assert.Empty(run.Fixture.Journal.Of("human"));
        Assert.Empty(run.Outcome.Undos);
        Assert.Empty(run.Outcome.CleanupFailures);
    }

    [Fact(Timeout = 30_000)]
    public async Task Run_WithEveryGestureSkipped_SendsNoCallbackAndRemovesWhatItMade()
    {
        var run = await RunAsync(new Play { Skip = true }, TestContext.Current.CancellationToken);

        Assert.All(run.Fixture.Journal.Of("human"), e => Assert.NotEqual("done", (string?)e["outcome"]));
        Assert.DoesNotContain(run.Sent, r => r.Path.Contains("/callback", StringComparison.Ordinal));
        Assert.DoesNotContain(run.Sent, r => r.Step is "a.3" or "b.3" or "d.3");
        Assert.DoesNotContain("match", new[] { "a.1", "b.1", "c.1", "d.1" }.Select(n => run.Fixture.Verdicts().GetValueOrDefault(n)));
        Assert.Empty(run.Outcome.CleanupFailures);
    }

    // A wait and a gesture that judges nothing (a command, a pin, a change in the portal) end "observed".
    private static void AssertEveryStepHeld(Played run, string[]? steps)
    {
        var verdicts = run.Fixture.Verdicts();
        Assert.All(Scenario.Select(steps).Where(s => s.Trigger != StepTrigger.NotAutomated), s =>
            Assert.Equal(
                (s.Number, s.Trigger == StepTrigger.Wait || (s.Human is not null && s.Dispatches is null) ? "observed" : "match"),
                (s.Number, verdicts.GetValueOrDefault(s.Number))
            )
        );
    }

    private static ProbeRestResponse Response(JsonNode body, int status) =>
        new(status, new Dictionary<string, string>(), body.ToJsonString(), body, 0, 0);

    private static EvaluationResult Judge(RestExpectation expectation, JsonNode body, int status = 200) =>
        ExpectationEvaluator.Evaluate(expectation, Response(body, status), _ => Ids.App);

    /// <summary>What the operator and the bot write, and what another account writes.</summary>
    private const string Words = "UR128-WORDS-OF-THE-RUN";

    private const string Foreign = "UR128-WORDS-OF-A-THIRD-PARTY";

    private const string Stranger = "300000000000000099";

    private sealed record Play
    {
        public string[]? Steps { get; init; }

        public long Flags { get; init; } = Intent;

        public bool Skip { get; init; }

        /// <summary>The gestures the operator skips, by their step.</summary>
        public string[] Skipped { get; init; } = [];

        public bool KeepTheIntent { get; init; }

        /// <summary>The operator says the intent is enabled again and it is not.</summary>
        public bool ForgetToEnable { get; init; }

        /// <summary>The member of the bot reads without the temporary role.</summary>
        public bool NoRole { get; init; }

        /// <summary>The session reads the contents, as one with the intent would.</summary>
        public bool Readable { get; init; }
    }

    private sealed record Played(GatewayFixture Fixture, RunOutcome Outcome, IReadOnlyList<ProbeRestRequest> Sent);

    // A Discord that does what the fake does: the operator's gestures arrive as the fake would dispatch them to this session.
    private static async Task<Played> RunAsync(Play play, CancellationToken cancellationToken)
    {
        var configuration = ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Channels:Join", Ids.CH2),
        ]);
        var fixture = new GatewayFixture(configuration: configuration) { Guarded = true };
        var replica = new PlanReplica(Scenario, configuration) { NotEmptyText = Words };
        // The join message of $Join is the one of a member who is nobody of the run.
        replica.Overrides["m.3"] = Replies.Json(
            200,
            $$"""[{"id":"600000000000000777","type":7,"author":{"id":"{{Stranger}}"},"content":"{{Foreign}}"}]"""
        );
        var connections = new List<ScriptedWebSocketConnection>();
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => connections.Add(connection), Ids.G1);
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var flags = play.Flags;
        var sequence = 100;
        var next = 800000000000000000L;

        string NewId() => (next++).ToString(CultureInfo.InvariantCulture);
        // The setup, in the order of its declaration: channel, message of the bot, role, message command, slash command.
        string Made(int index) => replica.IdOf(Scenario.Setup[index].Reference.Label);
        // A gesture that was skipped made no message: what would name it is given one that nobody has.
        string Captured(string number) =>
            replica.FindId(Step(number).Captures.First(c => c.Reference is not null).Reference!.Label) ?? "600000000000000000";
        string Hidden() => play.Readable ? Words : string.Empty;

        void Push(string type, JsonObject data)
        {
            data["guild_id"] = Ids.G1;
            data["channel_id"] = Made(0);
            connections[0].Push(Wire.Dispatch(type, sequence++, data.ToJsonString()));
        }

        void Message(string id, string author, string content, int type = 0, Action<JsonObject>? more = null)
        {
            var message = new JsonObject
            {
                ["id"] = id,
                ["type"] = type,
                ["author"] = new JsonObject { ["id"] = author },
                ["content"] = content,
                ["embeds"] = new JsonArray(),
                ["attachments"] = new JsonArray(),
                ["components"] = new JsonArray(),
                ["mention_everyone"] = false,
                ["mentions"] = new JsonArray(),
                ["mention_roles"] = new JsonArray(),
            };
            more?.Invoke(message);
            Push("MESSAGE_CREATE", message);
        }

        void Interaction(string id, int type, JsonObject data, JsonObject? message = null)
        {
            var interaction = new JsonObject
            {
                ["id"] = id,
                ["application_id"] = Ids.App,
                ["type"] = type,
                ["token"] = FakeTokens.Interaction("SyntheticUr128Token" + id),
                ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
                ["data"] = data,
            };
            if (message is not null)
            {
                interaction["message"] = message;
            }

            Push("INTERACTION_CREATE", interaction);
        }

        static JsonObject Reference(string message, int? type = null)
        {
            var reference = new JsonObject { ["message_id"] = message };
            if (type is not null)
            {
                reference["type"] = type;
            }

            return reference;
        }

        static JsonArray Bot() => new(new JsonObject { ["id"] = Ids.Bot });

        static JsonArray Snapshot(string content) => new(new JsonObject { ["message"] = new JsonObject { ["content"] = content } });

        // What the operator does when a step asks for it.
        void Gesture(string step)
        {
            var id = NewId();
            var capture = Step(step).Captures.FirstOrDefault(c => c.Reference is not null);
            if (capture is not null)
            {
                replica.Know(capture.Reference!.Label, id);
            }

            switch (step)
            {
                case "a.1":
                    // Somebody else writes in the channel first: it is not the gesture, and none of it is written.
                    Message(NewId(), Stranger, Foreign);
                    Message(id, Ids.Operator, Hidden());
                    break;
                case "k.1":
                    Message(id, Ids.Operator, Hidden());
                    break;
                case "j.1":
                    Interaction(
                        id,
                        3,
                        new JsonObject { ["custom_id"] = "probe-ur128-j", ["component_type"] = 2 },
                        new JsonObject
                        {
                            ["id"] = Captured("a.3"),
                            ["author"] = new JsonObject { ["id"] = Ids.Bot },
                            ["content"] = Words,
                            ["referenced_message"] = new JsonObject
                            {
                                ["id"] = Captured("a.1"),
                                ["author"] = new JsonObject { ["id"] = Ids.Operator },
                                ["content"] = Words,
                            },
                        }
                    );
                    break;
                case "b.1":
                    Message(id, Ids.Operator, Words, more: m => m["mentions"] = Bot());
                    break;
                case "c.1" or "k.3":
                    var target = Captured(step == "c.1" ? "a.1" : "k.1");
                    Interaction(
                        id,
                        2,
                        new JsonObject
                        {
                            ["id"] = Made(3),
                            ["type"] = 3,
                            ["target_id"] = target,
                            ["resolved"] = new JsonObject
                            {
                                ["messages"] = new JsonObject
                                {
                                    [target] = new JsonObject
                                    {
                                        ["id"] = target,
                                        ["author"] = new JsonObject { ["id"] = Ids.Operator },
                                        ["content"] = Words,
                                    },
                                },
                            },
                        }
                    );
                    break;
                case "d.1" or "k.5":
                    var source = Captured(step == "d.1" ? "a.1" : "k.1");
                    Message(id, Ids.Operator, string.Empty, more: m =>
                    {
                        m["message_reference"] = Reference(source, 1);
                        m["message_snapshots"] = Snapshot(Hidden());
                    });
                    break;
                case "e.1":
                    Message(id, Ids.Operator, Hidden(), more: m => m["mention_roles"] = new JsonArray(Made(2)));
                    break;
                case "e.3":
                    Message(id, Ids.Operator, Hidden(), more: m => m["mention_everyone"] = true);
                    break;
                case "f.1":
                    Message(id, Ids.Operator, Words, 19, m =>
                    {
                        m["message_reference"] = Reference(Made(1));
                        m["mentions"] = Bot();
                    });
                    break;
                case "f.3":
                    Interaction(id, 2, new JsonObject { ["id"] = Made(4), ["type"] = 1 });
                    break;
                case "f.5" or "h.1":
                    Message(id, Ids.Operator, step == "h.1" ? Words : Hidden(), 19, m =>
                    {
                        m["message_reference"] = Reference(Captured("f.4"));
                        m["mentions"] = Bot();
                    });
                    break;
                case "g.1":
                    Message(id, Ids.Operator, string.Empty);
                    break;
                case "k.6":
                    Message(id, Ids.Operator, Hidden(), more: m =>
                    {
                        m["mention_roles"] = new JsonArray(Made(2));
                        m["mention_everyone"] = true;
                    });
                    break;
                case "k.7":
                    Message(id, Ids.Operator, string.Empty, 6, m => m["message_reference"] = Reference(Captured("k.1")));
                    break;
                case "k.off1":
                    flags = play.KeepTheIntent ? Intent : 0;
                    lines.Writer.TryWrite(string.Empty);
                    break;
                case "k.z1":
                    flags = play.ForgetToEnable ? flags : Intent;
                    lines.Writer.TryWrite(string.Empty);
                    break;
                default:
                    throw new NotSupportedException($"No gesture is scripted for step {step}.");
            }
        }

        fixture.Say = text =>
        {
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            var step = fixture.Runtime.CurrentStep!;
            if (play.Skip || play.Skipped.Contains(step))
            {
                lines.Writer.TryWrite("skip");
                return;
            }

            Gesture(step);
        };

        var transport = new ScriptedTransport(request =>
        {
            if (request.Path == "/applications/@me")
            {
                return Replies.Json(200, new JsonObject { ["id"] = Ids.App, ["flags"] = flags }.ToJsonString());
            }

            if (play.NoRole && request.Step is "e.held" or "k.held")
            {
                return Replies.Json(
                    200,
                    new JsonObject
                    {
                        ["user"] = new JsonObject { ["id"] = Ids.Bot },
                        ["roles"] = new JsonArray(),
                    }.ToJsonString()
                );
            }

            var response = replica.Answer(request);
            if (request.IsCleanup || request.Step == "setup")
            {
                return response;
            }

            // The dispatch of what the bot does.
            var created = response.Json is JsonObject json && json["id"] is JsonValue value ? value.GetValue<string>() : null;
            switch (request.Step)
            {
                case "a.3" or "b.3":
                    Message(created!, Ids.Bot, Words, 19, m =>
                    {
                        m["message_reference"] = Reference(Captured(request.Step == "a.3" ? "a.1" : "b.1"));
                        m["referenced_message"] = new JsonObject
                        {
                            ["author"] = new JsonObject { ["id"] = Ids.Operator },
                            ["content"] = request.Step == "a.3" ? Hidden() : Words,
                        };
                    });
                    break;
                case "c.2":
                    Message(NewId(), Ids.Bot, Words, 23, m =>
                    {
                        m["interaction_metadata"] = new JsonObject
                        {
                            ["id"] = Captured("c.1"),
                            ["user"] = new JsonObject { ["id"] = Ids.Operator },
                        };
                        m["referenced_message"] = new JsonObject
                        {
                            ["author"] = new JsonObject { ["id"] = Ids.Operator },
                            ["content"] = Words,
                        };
                    });
                    break;
                case "d.3":
                    Message(created ?? NewId(), Ids.Bot, string.Empty, more: m =>
                    {
                        m["message_reference"] = Reference(Captured("a.1"), 1);
                        m["message_snapshots"] = Snapshot(Words);
                    });
                    break;
            }

            return response;
        });

        var running = fixture.Runner(transport: transport).RunAsync(Scenario, GatewayFixture.Settings(play.Steps), cancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);
        return new Played(fixture, outcome, transport.Requests);
    }
}
