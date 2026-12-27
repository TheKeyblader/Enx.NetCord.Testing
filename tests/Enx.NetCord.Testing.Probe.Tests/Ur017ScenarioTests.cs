using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur017ScenarioTests
{
    private const string Former = "(the fake before PAR-REST-06A)";
    private const string Former06B = "(the fake before PAR-REST-06B)";
    private const string AfterA = "2026-12-27T10:00:00.111000+00:00";
    private const string PinnedB = "2026-12-27T10:00:02.222000+00:00";
    private const string AfterD = "2026-12-27T10:00:04.333000+00:00";
    private const string AfterE = "2026-12-27T10:00:06.444000+00:00";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur017Pins());

    // The REST steps of every group but 3, whose series the replica does not answer. The waits of 6.e and 6.u are left out: the harness
    // does not advance its virtual clock.
    private static readonly string[] RestSteps =
    [
        .. Scenario.Select(["1", "2", "4", "5", "6", "7"]).Where(s => s.Trigger == StepTrigger.Rest).Select(s => s.Number),
    ];

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static (ScenarioHarness Harness, PlanReplica Replica) Replica()
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        replica.Overrides["6.d"] = Channel(AfterA);
        replica.Overrides["6.h"] = Channel(PinnedB);
        replica.Overrides["6.l"] = Channel(PinnedB);
        replica.Overrides["6.n"] = Channel(PinnedB);
        replica.Overrides["6.t"] = Channel(AfterD);
        replica.Overrides["6.w1"] = Channel(AfterE);
        replica.Overrides["6.z"] = Channel(AfterD);

        // The list of 6.i names the two messages the replica created: they are read from the requests that pinned them.
        var pinned = new Dictionary<string, string>(StringComparer.Ordinal);
        var harness = ScenarioHarness.Create(request =>
        {
            if (request.Step is "6.c" or "6.g")
            {
                pinned[request.Step] = request.Path[(request.Path.LastIndexOf('/') + 1)..];
            }

            return request.Step == "6.i" ? Pins(pinned["6.g"], pinned["6.c"]) : replica.Answer(request);
        });
        return (harness, replica);
    }

    private static ProbeRestResponse Channel(string lastPin) => Replies.Json(200, $$"""{"last_pin_timestamp":"{{lastPin}}"}""");

    private static ProbeRestResponse Pins(string newest, string oldest)
    {
        static JsonObject Pin(string id, string at) =>
            new()
            {
                ["pinned_at"] = at,
                ["message"] = new JsonObject { ["id"] = id, ["pinned"] = true },
            };

        var body = new JsonObject { ["items"] = new JsonArray(Pin(newest, PinnedB), Pin(oldest, AfterA)), ["has_more"] = false };
        return Replies.Json(200, body.ToJsonString());
    }

    [Fact]
    public void Select_TheRerunOfSteps0To2_SendsTheSameRequestsAsBefore()
    {
        var selected = Scenario.Select(["0", "1", "2"]);

        Assert.Equal(["0.connect", "1.a", "1.b", "1.c", "1.d", "2.a", "2.b", "2.c", "2.d"], selected.Select(s => s.Number));
        Assert.Equal(3, Scenario.Setup.Count);
        Assert.All(selected, step => Assert.Null(step.Series));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur017AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var (harness, _) = Replica();

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(RestSteps), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.All(RestSteps, step => Assert.True(verdicts[step] is "match" or "observed", $"step {step}: {verdicts[step]}"));
        Assert.Contains(harness.Request("6.j").Query, pair => pair.Key == "before" && pair.Value == PinnedB);
    }

    [Theory(Timeout = 30_000)]
    [InlineData("2.b", """{"last_pin_timestamp":null}""", "last_pin_timestamp null " + Former)]
    [InlineData("4.b", """{"code":50024,"message":"replica"}""", "50024 " + Former)]
    [InlineData("4.c", """{"code":50024,"message":"replica"}""", "50024 " + Former)]
    [InlineData(
        "5",
        """{"code":50035,"errors":{"before":{"_errors":[{"code":"DATE_TYPE_PARSE","message":"replica"}]}}}""",
        "DATE_TYPE_PARSE " + Former
    )]
    [InlineData("6.l", $$"""{"last_pin_timestamp":"{{AfterA}}"}""", "the date of the pin of A again " + Former06B)]
    [InlineData("6.n", "{}", "no last_pin_timestamp " + Former06B)]
    public async Task RunAsync_Ur017AgainstTheFormerFake_NamesTheAlternative(string step, string body, string alternative)
    {
        var (harness, replica) = Replica();
        replica.Overrides[step] = Replies.Json(step is "2.b" or "6.l" or "6.n" ? 200 : 400, body);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(RestSteps), TestContext.Current.CancellationToken);

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    // Discord has no stable order between MESSAGE_UPDATE and CHANNEL_PINS_UPDATE: neither order of a real gesture is a mismatch.
    [Theory]
    [InlineData("1.a", "21", true)]
    [InlineData("2.c", "22", true)]
    [InlineData("1.c", "22", false)]
    [InlineData("2.a", "21", false)]
    public void Evaluate_APinOrAnUnpin_MatchesBothOrders(string step, string id, bool pinned)
    {
        var date = step == "2.a" ? "null" : $"\"{AfterA}\"";
        var message = ("MESSAGE_UPDATE", $$"""{"id":"{{id}}","channel_id":"10","pinned":{{(pinned ? "true" : "false")}}}""");
        var pins = ("CHANNEL_PINS_UPDATE", $$"""{"channel_id":"10","last_pin_timestamp":{{date}}}""");
        (string, string)[] system = pinned ? [("MESSAGE_CREATE", SystemMessageOf(id))] : [];

        var updateFirst = Evaluate(step, [message, pins, .. system]);
        var pinsFirst = Evaluate(step, [pins, message, .. system]);

        Assert.Equal((Verdict.Match, Verdict.Match), (updateFirst.Verdict, pinsFirst.Verdict));
    }

    [Theory]
    [InlineData("SUP", "the system message comes before both facts")]
    [InlineData("USP", "the system message comes between MESSAGE_UPDATE and CHANNEL_PINS_UPDATE")]
    [InlineData("PSU", "the system message comes between CHANNEL_PINS_UPDATE and MESSAGE_UPDATE")]
    public void Evaluate_APinWhoseSystemMessageDoesNotFollowBothFacts_NamesIt(string order, string alternative)
    {
        var frames = new Dictionary<char, (string, string)>
        {
            ['S'] = ("MESSAGE_CREATE", SystemMessageOf("21")),
            ['U'] = ("MESSAGE_UPDATE", """{"id":"21","channel_id":"10","pinned":true}"""),
            ['P'] = ("CHANNEL_PINS_UPDATE", $$"""{"channel_id":"10","last_pin_timestamp":"{{AfterA}}"}"""),
        };

        var result = Evaluate("1.a", [.. order.Select(letter => frames[letter])]);

        Assert.Equal((Verdict.Mismatch, alternative), (result.Verdict, result.Alternative));
    }

    [Theory]
    [InlineData("1.a", "21", true)]
    [InlineData("2.c", "22", true)]
    [InlineData("1.c", "22", false)]
    [InlineData("2.a", "21", false)]
    public void Evaluate_APinOrAnUnpinWithOneOfTheTwoFacts_IsAMismatch(string step, string id, bool pinned)
    {
        var date = step == "2.a" ? "null" : $"\"{AfterA}\"";
        var message = ("MESSAGE_UPDATE", $$"""{"id":"{{id}}","channel_id":"10","pinned":{{(pinned ? "true" : "false")}}}""");
        var pins = ("CHANNEL_PINS_UPDATE", $$"""{"channel_id":"10","last_pin_timestamp":{{date}}}""");
        (string, string)[] system = pinned ? [("MESSAGE_CREATE", SystemMessageOf(id))] : [];

        Assert.Equal(Verdict.Mismatch, Evaluate(step, [message, .. system]).Verdict);
        Assert.Equal(Verdict.Mismatch, Evaluate(step, [pins, .. system]).Verdict);
    }

    [Fact]
    public void Plan_EveryPinAndUnpinWindowRequiresBothFactsInAnyOrder()
    {
        var windows = Scenario.Steps.Where(s => s.Dispatches is not null && s.Request?.Route.Template.Contains("/pins/") == true).ToList();

        Assert.Equal(
            ["1.a", "1.c", "2.a", "2.c", "6.c", "6.g", "6.p", "6.s", "6.w", "6.y", "7.j", "7.k"],
            windows.Select(s => s.Number).Where(n => n != "1.b")
        );
        Assert.All(windows.Where(s => s.Number != "1.b"), s =>
            Assert.Equal(
                ["CHANNEL_PINS_UPDATE", "MESSAGE_UPDATE"],
                s.Dispatches!.Expectation.Groups().First().Select(m => m.Name).Order(StringComparer.Ordinal)
            )
        );
    }

    [Theory]
    [InlineData("1.c")]
    [InlineData("2.a")]
    [InlineData("6.p")]
    [InlineData("6.y")]
    public void Evaluate_AnUnpinWithoutADispatch_NamesTheFormerFake(string step)
    {
        Assert.Equal("no dispatch " + Former, Evaluate(step).Alternative);
    }

    [Fact]
    public void Evaluate_TheUnpinOfTheOnlyPin_RefusesADate()
    {
        var result = Evaluate(
            "2.a",
            ("CHANNEL_PINS_UPDATE", $$"""{"channel_id":"10","last_pin_timestamp":"{{AfterA}}"}"""),
            ("MESSAGE_UPDATE", """{"id":"21","channel_id":"10","pinned":false}""")
        );

        Assert.Equal("a date is sent although no pin is left", result.Alternative);
    }

    [Fact]
    public void Evaluate_TypingInACategory_IsExpectedToBeSilent()
    {
        var silent = Evaluate("4.c");
        var typed = Evaluate("4.c", ("TYPING_START", """{"channel_id":"40","user_id":"900000000000000001"}"""));

        Assert.Equal(Verdict.Match, silent.Verdict);
        Assert.Equal(Verdict.Mismatch, typed.Verdict);
    }

    [Fact]
    public void Evaluate_UnpinningC_IgnoresTheLateCreationOfCButNotASystemMessage()
    {
        var created = """{"id":"33","channel_id":"30","type":0}""";
        var update = """{"id":"33","channel_id":"30","pinned":false}""";
        var pins = """{"channel_id":"30","last_pin_timestamp":null}""";

        var observed = Evaluate("6.p", ("MESSAGE_CREATE", created), ("MESSAGE_UPDATE", update), ("CHANNEL_PINS_UPDATE", pins));
        var system = Evaluate(
            "6.p",
            ("MESSAGE_UPDATE", update),
            ("CHANNEL_PINS_UPDATE", pins),
            ("MESSAGE_CREATE", """{"id":"34","channel_id":"30","type":6}""")
        );
        var dated = Evaluate(
            "6.p",
            ("CHANNEL_PINS_UPDATE", $$"""{"channel_id":"30","last_pin_timestamp":"{{AfterA}}"}"""),
            ("MESSAGE_UPDATE", update)
        );

        Assert.Equal(Verdict.Match, observed.Verdict);
        Assert.Equal((Verdict.Mismatch, null), (system.Verdict, system.Alternative));
        Assert.Equal("the date of a deleted pin is sent", dated.Alternative);
    }

    [Theory]
    [InlineData("2.c")]
    [InlineData("6.c")]
    [InlineData("6.g")]
    [InlineData("6.o")]
    [InlineData("6.s")]
    [InlineData("6.w")]
    public void Plan_AStepThatDispatchesBeforeAWindowThatCouldSeeIt_HasItsOwnWindow(string step)
    {
        Assert.NotNull(Step(step).Dispatches);
    }

    [Theory(Timeout = 30_000)]
    [InlineData(AfterE, "the date of the deleted pin of E is kept")]
    [InlineData(PinnedB, "another date")]
    public async Task RunAsync_TheUnpinOfTheNewSteps_TellsTheDateOfTheDeletedPinFromAnother(string date, string alternative)
    {
        var (harness, replica) = Replica();
        replica.Overrides["6.z"] = Channel(date);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(RestSteps), TestContext.Current.CancellationToken);

        Assert.Equal(alternative, harness.AlternativeOf("6.z"));
    }

    private static string SystemMessageOf(string id) =>
        $$$"""{"id":"99","channel_id":"10","type":6,"author":{"id":"{{{Ids.Bot}}}"},"message_reference":{"message_id":"{{{id}}}"}}""";

    private static GatewayEvaluation Evaluate(string step, params (string Type, string Data)[] dispatches)
    {
        var ids = new Dictionary<Ref, string>
        {
            [Scenario.Setup[0].Reference] = "10",
            [Scenario.Setup[1].Reference] = "21",
            [Scenario.Setup[2].Reference] = "22",
            [Step("6.a").Captures[0].Reference!] = "30",
            [Step("6.o").Captures[0].Reference!] = "33",
            [Step("4.a").Captures[0].Reference!] = "40",
        };
        var expectation = Step(step).Dispatches!.Expectation;

        // The author of a system message is the bot: the reference the scenario resolves it with is the one its conditions name.
        var bot = Step("1.a")
            .Dispatches!.Expectation.Ordered.SelectMany(m => m.Conditions)
            .Single(c => c.Path == "author.id")
            .Value.References.Single();
        ids[bot] = $"{Ids.Bot}";
        var frames = dispatches
            .Select((d, i) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(d.Type, i + 1, d.Data)), i + 1, Dropped: false))
            .ToList();
        return DispatchEvaluator.Evaluate(
            expectation,
            frames,
            DispatchEvaluator.ScopeIds(expectation, reference => ids[reference]),
            reference => ids.GetValueOrDefault(reference)
        );
    }
}
