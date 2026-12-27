using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur150ScenarioTests
{
    private const string Guild = "10";
    private const string Second = "55";
    private const string Bot = "99";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur150Presences());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static int IndexOf(string number) => Scenario.Steps.ToList().FindIndex(s => s.Number == number);

    [Fact]
    public void Catalog_HoldsUr150()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-150"));
    }

    // The third parties are left out by the capture (MP-01P): the only preconditions left are those an expectation needs.
    [Fact]
    public void Plan_ThePreconditionsAreThoseTheExpectationsNeed()
    {
        Assert.Equal(["0.g1", "0.g2", "0.a"], Scenario.Steps.Where(s => s.Precondition).Select(s => s.Number));
        Assert.True(IndexOf("0.a") < IndexOf("0.connect"));
        Assert.DoesNotContain(Scenario.Steps, s => s.Request?.Route.Render() == "/users/@me/guilds");
    }

    [Fact]
    public void Plan_NoStepRecordsTheActivities()
    {
        var recorded = Scenario
            .Steps.SelectMany(s => s.Observes.Select(o => o.Path))
            .Concat(
                Scenario
                    .Steps.Where(s => s.Dispatches is not null)
                    .Select(s => s.Dispatches!.Expectation)
                    .SelectMany(e => e.Ordered.Concat(e.Alternatives.SelectMany(a => a.Expectation.Ordered)))
                    .SelectMany(m => m.ObservedPaths)
            )
            .ToList();

        Assert.NotEmpty(recorded);
        Assert.DoesNotContain(recorded, path => path.Contains("activities") || path.StartsWith("presences"));
    }

    [Fact]
    public void Plan_EveryGestureIsOfTheSecondAccount()
    {
        var gestures = Scenario.Steps.Where(s => s.Trigger == StepTrigger.Human).ToList();

        Assert.Equal(9, gestures.Count);
        Assert.All(gestures, s => Assert.Equal(HumanActor.Second, s.Human!.Completion.Actor));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur150AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        // The wait of 151.2a is left out: nothing advances the virtual clock of the harness.
        var selected = Scenario.Steps.Where(s => s.Trigger != StepTrigger.Wait).Select(s => s.Number).ToList();
        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(selected), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        // The counts need the gestures: GestureDependencyTests plays them.
        Assert.All(Scenario.Steps.Where(s => s.Trigger == StepTrigger.Rest && s.Needs is not { Count: > 0 }), s =>
            Assert.Equal("match", verdicts[s.Number])
        );
    }

    [Theory]
    [InlineData("""{"id":"55"},"client_status":{},"activities":[]""", "Match", null)]
    [InlineData("""{"id":"55"},"activities":[]""", "Mismatch", "client_status is absent when offline")]
    [InlineData("""{"id":"55"},"client_status":{}""", "Mismatch", "activities is absent when offline")]
    [InlineData("""{"id":"55"},"client_status":{},"activities":[{"type":4}]""", "Mismatch", "an activity is kept when offline")]
    public void Evaluate_Offline_TellsTheShape(string rest, string verdict, string? alternative)
    {
        var evaluation = Evaluate("1.c", ("PRESENCE_UPDATE", $$"""{"guild_id":"10","status":"offline","user":{{rest}}}"""));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData("""[{"user":{"id":"55"},"status":"online","client_status":{},"activities":[]}]""", "Match", null)]
    [InlineData(
        """[{"guild_id":"10","user":{"id":"55"},"status":"online","client_status":{},"activities":[]}]""",
        "Mismatch",
        "presences carry guild_id"
    )]
    [InlineData("""[{"user":{"id":"99"}},{"user":{"id":"55"}}]""", "Mismatch", "the bot is listed first")]
    [InlineData("[]", "Mismatch", "$Second is not listed")]
    public void Evaluate_GuildCreateOnline_TellsWhatIsListed(string presences, string verdict, string? alternative)
    {
        var evaluation = Evaluate("2.c", ("GUILD_CREATE", $$"""{"id":"10","presences":{{presences}}}"""));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData("[]", "Match", null)]
    [InlineData("""[{"user":{"id":"55"}}]""", "Mismatch", "an offline member is listed")]
    [InlineData("""[{"user":{"id":"99"}}]""", "Mismatch", "the bot is listed")]
    public void Evaluate_GuildCreateOffline_TellsWhatIsListed(string presences, string verdict, string? alternative)
    {
        var evaluation = Evaluate("2.a", ("GUILD_CREATE", $$"""{"id":"10","presences":{{presences}}}"""));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData(2, "Match", null)]
    [InlineData(3, "Mismatch", "every member is listed")]
    [InlineData(1, "Mismatch", "a single member is listed")]
    public void Evaluate_MembersWithoutPresences_CountsThem(int count, string verdict, string? alternative)
    {
        var members = string.Join(',', Enumerable.Repeat("""{"user":{"id":"55"}}""", count));
        var evaluation = Evaluate("4.b", ("GUILD_CREATE", $$"""{"id":"10","members":[{{members}}]}"""));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Theory]
    [InlineData("151.1", "GUILD_MEMBER_ADD")]
    [InlineData("151.3", "GUILD_MEMBER_REMOVE")]
    public void Evaluate_MemberEvent_TellsWhetherAPresenceComesWithIt(string step, string type)
    {
        var member = (type, """{"guild_id":"10","user":{"id":"55"}}""");
        var presence = ("PRESENCE_UPDATE", """{"guild_id":"10","status":"dnd","user":{"id":"55"}}""");

        Assert.Equal(Verdict.Match, Evaluate(step, member).Verdict);
        Assert.Equal("a PRESENCE_UPDATE comes after", Evaluate(step, member, presence).Alternative);
        Assert.Equal("a PRESENCE_UPDATE comes before", Evaluate(step, presence, member).Alternative);
    }

    private static GatewayEvaluation Evaluate(string step, params (string Type, string Data)[] events)
    {
        static string Resolve(Ref reference) =>
            reference.Kind == RefKind.Bot ? Bot
            : reference.ConfigurationKey == "Users:Second" ? Second
            : Guild;

        var expectation = Step(step).Dispatches!.Expectation;
        List<CapturedFrame> frames =
        [
            .. events.Select(
                (e, index) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch(e.Type, index + 1, e.Data)), index + 1, false)
            ),
        ];
        return DispatchEvaluator.Evaluate(expectation, frames, DispatchEvaluator.ScopeIds(expectation, Resolve), Resolve);
    }
}
