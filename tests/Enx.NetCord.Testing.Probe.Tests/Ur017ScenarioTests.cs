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
    private const string AfterA = "2026-12-27T10:00:00.111000+00:00";
    private const string PinnedB = "2026-12-27T10:00:02.222000+00:00";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur017Pins());

    // The REST steps of every group but 3, whose series the replica does not answer. The wait of 6.e is left out: the harness does not
    // advance its virtual clock.
    private static readonly string[] RestSteps =
    [
        .. Scenario.Select(["1", "2", "4", "5", "6", "7"]).Where(s => s.Trigger == StepTrigger.Rest).Select(s => s.Number),
    ];

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static (ScenarioHarness Harness, PlanReplica Replica) Replica()
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        replica.Overrides["6.d"] = Replies.Json(200, $$"""{"last_pin_timestamp":"{{AfterA}}"}""");
        replica.Overrides["6.l"] = Replies.Json(200, $$"""{"last_pin_timestamp":"{{AfterA}}"}""");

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
    public async Task RunAsync_Ur017AgainstTheFormerFake_NamesTheAlternative(string step, string body, string alternative)
    {
        var (harness, replica) = Replica();
        replica.Overrides[step] = Replies.Json(step == "2.b" ? 200 : 400, body);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(RestSteps), TestContext.Current.CancellationToken);

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    [Fact]
    public void Evaluate_UnpinningTheOnlyPin_TellsTheTwoOrdersApart()
    {
        var pins = """{"channel_id":"10","last_pin_timestamp":null}""";
        var message = """{"id":"21","channel_id":"10","pinned":false,"edited_timestamp":null}""";

        var observed = Evaluate("2.a", ("CHANNEL_PINS_UPDATE", pins), ("MESSAGE_UPDATE", message));
        var former = Evaluate("2.a", ("MESSAGE_UPDATE", message), ("CHANNEL_PINS_UPDATE", pins));

        Assert.Equal(Verdict.Match, observed.Verdict);
        Assert.Equal("MESSAGE_UPDATE comes first " + Former, former.Alternative);
    }

    [Fact]
    public void Evaluate_UnpinningAMessageNotPinned_ExpectsBothDispatchesAndNamesSilence()
    {
        var message = """{"id":"22","channel_id":"10","pinned":false}""";
        var pins = $$"""{"channel_id":"10","last_pin_timestamp":"{{AfterA}}"}""";

        var observed = Evaluate("1.c", ("MESSAGE_UPDATE", message), ("CHANNEL_PINS_UPDATE", pins));
        var reversed = Evaluate("1.c", ("CHANNEL_PINS_UPDATE", pins), ("MESSAGE_UPDATE", message));
        var silent = Evaluate("1.c");

        Assert.Equal(Verdict.Match, observed.Verdict);
        Assert.Equal("CHANNEL_PINS_UPDATE comes first", reversed.Alternative);
        Assert.Equal("no dispatch " + Former, silent.Alternative);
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
        Assert.Equal("CHANNEL_PINS_UPDATE comes first, with a date", dated.Alternative);
    }

    [Theory]
    [InlineData("2.c")]
    [InlineData("6.c")]
    [InlineData("6.g")]
    [InlineData("6.o")]
    public void Plan_AStepThatDispatchesBeforeAWindowThatCouldSeeIt_HasItsOwnWindow(string step)
    {
        Assert.NotNull(Step(step).Dispatches);
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_TheDateOfTheDeletedPinIsKept_NamesTheAlternative()
    {
        var (harness, replica) = Replica();
        replica.Overrides["6.h"] = Replies.Json(200, $$"""{"last_pin_timestamp":"{{PinnedB}}"}""");
        replica.Overrides["6.l"] = Replies.Json(200, $$"""{"last_pin_timestamp":"{{PinnedB}}"}""");

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(RestSteps), TestContext.Current.CancellationToken);

        Assert.Equal("the date of the deleted pin is kept", harness.AlternativeOf("6.l"));
    }

    private static GatewayEvaluation Evaluate(string step, params (string Type, string Data)[] dispatches)
    {
        var ids = new Dictionary<Ref, string>
        {
            [Scenario.Setup[0].Reference] = "10",
            [Scenario.Setup[1].Reference] = "21",
            [Scenario.Setup[2].Reference] = "22",
            [Step("6.a").Captures[0].Reference!] = "30",
            [Step("6.o").Captures[0].Reference!] = "33",
        };
        var expectation = Step(step).Dispatches!.Expectation;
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
