using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur145ScenarioTests
{
    private const string Guild = "10";
    private const string Second = "55";
    private const string FirstVoice = "21";
    private const string SecondVoice = "22";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur145VoiceByMemberPatch());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static int IndexOf(string number) => Scenario.Steps.ToList().FindIndex(s => s.Number == number);

    [Fact]
    public void Catalog_HoldsUr145()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-145"));
    }

    [Fact]
    public void Plan_TheGuardsComeBeforeTheOnlyConnection()
    {
        var connect = Assert.Single(Scenario.Steps, s => s.Trigger == StepTrigger.Connect);
        Assert.Equal("0.connect", connect.Number);
        Assert.All(new[] { "0.g", "0.a" }, number =>
        {
            Assert.True(Step(number).Precondition, number);
            Assert.True(IndexOf(number) < IndexOf("0.connect"), number);
        });
        Assert.False(Assert.Single(Scenario.Gateways).Intents.HasFlag(GatewayIntents.GuildPresences));
    }

    [Fact]
    public void Plan_TheVoiceChangesOnlyTargetTheSecondAccount()
    {
        var changes = Scenario.Steps.Where(s => s.Request?.Method == HttpMethod.Patch).ToList();

        Assert.NotEmpty(changes);
        Assert.All(changes, s => Assert.Equal("/guilds/$G1/members/$Second", s.Request!.Route.Render()));
        Assert.All(Scenario.Steps.Where(s => s.Cleanup?.Method == HttpMethod.Patch), s =>
            Assert.Equal("/guilds/$G1/members/$Second", s.Cleanup!.Route.Render())
        );
    }

    [Fact]
    public void Plan_TheSecondAccountIsBackInVoiceAfterTheDisconnection()
    {
        Assert.True(IndexOf("5.c") > IndexOf("5.b"));
        Assert.Equal(StepTrigger.Human, Step("5.c").Trigger);
    }

    // UR-152, case 1: the op 4 is a raw frame of the bot, the two gestures of the moderator are facts about the bot.
    [Fact]
    public void Plan_Ur152CaseOne_JoinsOnARawConnection_ThenWaitsForFactsAboutTheBot()
    {
        Assert.Equal(StepTrigger.Raw, Step("152.1a").Trigger);
        Assert.All(new[] { "152.1b", "152.1c" }, number =>
            Assert.True(Assert.IsType<EventCompletion>(Step(number).Human!.Completion).OnTheBot)
        );
        Assert.True(IndexOf("152.1a") > IndexOf("5.c"));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur145AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        // The steps that need a gesture are played, with the gestures, by GestureDependencyTests.
        Assert.All(Scenario.Steps.Where(s => s.Trigger == StepTrigger.Rest && s.Needs is not { Count: > 0 }), s =>
            Assert.Equal("match", verdicts[s.Number])
        );
    }

    [Theory(Timeout = 30_000)]
    [InlineData("0.g", 200, """{"user":{"id":"300000000000000002"},"mute":true,"deaf":false}""")]
    [InlineData("0.a", 200, """{"channel_id":"200000000000000001"}""")]
    public async Task RunAsync_AGuardDoesNotHold_NothingIsSentAfterIt(string step, int status, string body)
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        replica.Overrides[step] = Replies.Json(status, body);
        var harness = ScenarioHarness.Create(replica.Answer);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal(step, harness.Transport.Requests.Last(r => r.Step != "setup" && !r.IsCleanup).Step);
        Assert.Equal("inconclusive", harness.Verdicts()["0.connect"]);
        Assert.Equal("inconclusive", harness.Verdicts()["2.b"]);
    }

    [Theory]
    [InlineData("member,voice", "Match", null)]
    [InlineData("voice,member", "Mismatch", "VOICE_STATE_UPDATE comes first")]
    [InlineData("voice", "Mismatch", "no GUILD_MEMBER_UPDATE")]
    [InlineData("member", "Mismatch", "no VOICE_STATE_UPDATE")]
    public void Evaluate_Mute_TellsTheOrderOfTheEvents(string order, string verdict, string? alternative)
    {
        var evaluation = Evaluate("2.b", order.Split(',').Select(kind => kind == "member" ? Member(true) : Voice(FirstVoice, true)));

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Fact]
    public void Evaluate_Move_ExpectsNoMemberUpdate()
    {
        Assert.Equal(Verdict.Match, Evaluate("3", [Voice(SecondVoice, true)]).Verdict);
        Assert.Equal("a GUILD_MEMBER_UPDATE comes first", Evaluate("3", [Member(true), Voice(SecondVoice, true)]).Alternative);
        Assert.Equal("a GUILD_MEMBER_UPDATE comes after", Evaluate("5.b", [Voice(null, false), Member(false)]).Alternative);
        Assert.Equal(Verdict.Match, Evaluate("5.b", [Voice(null, false)]).Verdict);
    }

    [Fact]
    public void Evaluate_Return_TellsWhetherTheMuteSurvived()
    {
        Assert.Equal(Verdict.Match, Evaluate("152.2b", [Voice(FirstVoice, true)]).Verdict);
        Assert.Equal("comes back without the server mute", Evaluate("152.2b", [Voice(FirstVoice, false)]).Alternative);
    }

    private static (string Type, string Data) Member(bool mute) =>
        ("GUILD_MEMBER_UPDATE", $$$"""{"guild_id":"{{{Guild}}}","user":{"id":"{{{Second}}}"},"mute":{{{(mute ? "true" : "false")}}}}""");

    private static (string Type, string Data) Voice(string? channel, bool mute) =>
        (
            "VOICE_STATE_UPDATE",
            $$"""{"guild_id":"{{Guild}}","user_id":"{{Second}}","channel_id":{{(channel is null ? "null" : "\"" + channel + "\"")}},"mute":{{(mute ? "true" : "false")}}}"""
        );

    private static GatewayEvaluation Evaluate(string step, IEnumerable<(string Type, string Data)> events)
    {
        var first = Step("0.b").Captures[0].Reference!;
        var other = Step("0.c").Captures[0].Reference!;
        string Resolve(Ref reference) =>
            reference == first ? FirstVoice
            : reference == other ? SecondVoice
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
