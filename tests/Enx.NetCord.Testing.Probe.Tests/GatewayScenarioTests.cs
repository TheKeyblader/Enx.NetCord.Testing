using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The four Gateway scenarios of MP-03 and the plan checks of the Gateway steps.</summary>
public sealed partial class GatewayScenarioTests
{
    private static ProbePlan PlanOf(string id) => ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);

    [Fact]
    public void Catalog_HoldsTheGatewayScenarios_AndEveryPlanBuilds()
    {
        foreach (var id in new[] { "UR-002", "UR-008", "UR-017", "UR-039" })
        {
            Assert.NotNull(ScenarioCatalog.Default.Find(id));
        }

        foreach (var scenario in ScenarioCatalog.Default.All)
        {
            var plan = ScenarioPlans.Build(scenario);
            Assert.False(LongNumber().IsMatch(PlanRenderer.Render(plan)), $"{scenario.Id} writes a literal ID");
        }
    }

    [Fact]
    public void Ur039_IsRawOnly_NeedsNoConfigurationAndSendsTwentyEightIdentify()
    {
        var plan = PlanOf("UR-039");

        Assert.Empty(plan.Requires);
        Assert.Empty(plan.Gateways);
        Assert.Equal(41, plan.RawGateways.Count);
        Assert.All(plan.Steps, step => Assert.Equal(StepTrigger.Raw, step.Trigger));
        var cost = CostAnalyzer.Analyze(plan);
        Assert.Equal(28, cost.Identify);
        Assert.True(cost.RequiresTypedConfirmation);
        // 27 spacings and the silence of 3 s of 4.c.
        Assert.Equal((27 * 5.5) + 3, cost.Waits.TotalSeconds, 0.01);
        Assert.Contains(plan.DeclaredCosts, c => c.Describe().Contains("28", StringComparison.Ordinal));
    }

    [Fact]
    public void Ur039_EveryStepOfThePointHasAnExchange_AndTheFramesAreTheOnesOfThePoint()
    {
        var numbers = PlanOf("UR-039").Steps.Select(s => s.Number).ToList();

        Assert.Equal(
            [
                "1.a",
                "1.b",
                "1.c",
                "1.d",
                "1.e",
                "2",
                "3.a",
                "3.b",
                "4.a",
                "4.b",
                "4.c",
                "4.f",
                "4.g",
                "4.h",
                "4.m",
                "4.j",
                "4.k",
                "4.i",
                "4.l",
                "5.a",
                "5.b",
                "6.a",
                "6.b",
                "6.c",
                "7.a",
                "7.b",
                "7.c",
                "7.d",
                "7.e",
                "8.a",
                "8.b",
                "9.a",
                "9.b",
                "10",
                "11.a",
                "11.b",
                "12.a",
                "12.b",
                "12.c",
                "12.d",
                "12.e",
                "12.f",
                "12.g",
                "12.h",
                "12.i",
                "12.j",
                "13",
                "14",
                "15.a",
                "15.b",
            ],
            numbers
        );
        var text = PlanRenderer.Render(PlanOf("UR-039"));
        Assert.Contains("send IDENTIFY(token invalid, intents 1073741824, shard [5, 2])", text, StringComparison.Ordinal);
        Assert.Contains("send IDENTIFY(token bot, no intents, no shard)", text, StringComparison.Ordinal);
        Assert.Contains("send RESUME(token bot, session {session7}, seq last s of M + 1000)", text, StringComparison.Ordinal);
        Assert.Contains("send text {\"d\":null}", text, StringComparison.Ordinal);
        Assert.Contains("open ?v=9&encoding=json", text, StringComparison.Ordinal);
        Assert.Contains(
            "expect close 4010 or \"token checked first (the fake before PAR-GW-06)\": close 4004",
            text,
            StringComparison.Ordinal
        );
        Assert.Contains("send IDENTIFY(no token, intents 1, no shard)", text, StringComparison.Ordinal);
        Assert.Contains("send RESUME(token bot, session {session7}, seq last s of M, seq := 1.5)", text, StringComparison.Ordinal);
        Assert.Contains("send RESUME(token bot, session {session7}, no seq)", text, StringComparison.Ordinal);
        Assert.Contains("send binary HEARTBEAT(null)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Ur017_ReadsThePinDispatchesOnOneHandle_AndLeavesTheSlashCommandMessageToAHuman()
    {
        var plan = PlanOf("UR-017");

        Assert.Equal(["Guilds:G1", "Users:Operator"], plan.Requires);
        Assert.Equal(
            [
                GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessageTyping,
                GatewayIntents.Guilds | GatewayIntents.GuildMessages,
            ],
            plan.Gateways.Select(g => g.Intents)
        );
        Assert.Equal(2, CostAnalyzer.Analyze(plan).Identify);
        Assert.Equal(StepTrigger.NotAutomated, plan.Steps.Single(s => s.Number == "3.d").Trigger);
        Assert.Equal(251, plan.Steps.Single(s => s.Number == "3.a").Series!.Count);
        Assert.Equal(251, plan.Steps.Single(s => s.Number == "3.b").Series!.Count);
        Assert.NotNull(plan.Steps.Single(s => s.Number == "3.b").Series!.LastExpectation);
        Assert.Equal(
            ["0.connect", "7.connect", "7.disconnect", "9.disconnect"],
            plan.Steps.Where(s => s.Trigger is StepTrigger.Connect or StepTrigger.Disconnect).Select(s => s.Number)
        );
        Assert.Contains(plan.DeclaredCosts, c => c.Describe().Contains("messages-create", StringComparison.Ordinal));
        var pin = plan.Steps.Single(s => s.Number == "1.a").Dispatches!;
        Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], pin.Expectation.Ordered.Select(m => m.Name));
        Assert.Equal(
            ["the system message comes before MESSAGE_UPDATE", "no system message"],
            pin.Expectation.Alternatives.Select(a => a.Label)
        );
        var otherFact = plan.Steps.Single(s => s.Number == "2.c").Dispatches!;
        Assert.Equal(["CHANNEL_PINS_UPDATE", "MESSAGE_CREATE"], otherFact.Expectation.Ordered.Select(m => m.Name));
    }

    [Fact]
    public void Ur008_CreatesTheFiftyChildrenAsOneSeries_AndReadsTheDispatchesOfTheDeletions()
    {
        var plan = PlanOf("UR-008");

        var crowd = plan.Steps.Single(s => s.Number == "3.b").Series!;
        Assert.Equal(51, crowd.Count);
        Assert.Equal(51, crowd.CleanupEach.Count);
        Assert.NotNull(crowd.LastExpectation);
        Assert.Equal(3, plan.Steps.Single(s => s.Number == "4.b").Series!.Count);
        var detach = plan.Steps.Single(s => s.Number == "4.c").Dispatches!.Expectation;
        Assert.Equal(["CHANNEL_UPDATE", "CHANNEL_UPDATE", "CHANNEL_UPDATE", "CHANNEL_DELETE"], detach.Ordered.Select(m => m.Name));
        var deletion = plan.Steps.Single(s => s.Number == "5.c").Dispatches!.Expectation;
        Assert.Equal(["MESSAGE_DELETE", "MESSAGE_DELETE_BULK"], deletion.Forbidden.Select(m => m.Name));
        Assert.True(CostAnalyzer.Analyze(plan).RequiresTypedConfirmation);
        Assert.Contains(plan.DeclaredCosts, c => c is DestructiveCost);
        Assert.Equal(["Guilds:G1"], plan.Requires);
    }

    [Fact]
    public void Ur008_ACategoryWithAParent_ExpectsTheObservedCode_AndNamesTheCurrentFake()
    {
        var expectation = PlanOf("UR-008").Steps.Single(s => s.Number == "2.c").Expectation!;

        Assert.Equal("CHANNEL_PARENT_INVALID_PARENT", Assert.Single(expectation.Fields).Code);
        var former = Assert.Single(expectation.Alternatives, a => a.Label == "CHANNEL_PARENT_INVALID (current fake, before PAR-REST-02A)");
        Assert.Equal("CHANNEL_PARENT_INVALID", Assert.Single(former.Expectation.Fields).Code);
    }

    [Fact]
    public void Ur002_TheJoinAndTheKickAreHumanSteps_ThatKeepTheIntendedDispatches()
    {
        var plan = PlanOf("UR-002");

        Assert.Equal(["Guilds:G1", "Guilds:G2"], plan.Requires);
        Assert.Equal(GatewayIntents.Guilds | GatewayIntents.GuildUsers, Assert.Single(plan.Gateways).Intents);
        foreach (var number in new[] { "1", "2" })
        {
            var step = plan.Steps.Single(s => s.Number == number);
            Assert.Equal(StepTrigger.NotAutomated, step.Trigger);
            Assert.NotNull(step.Dispatches);
        }

        Assert.Contains("GUILD_DELETE", PlanRenderer.Render(plan), StringComparison.Ordinal);
        Assert.Contains("(intended: not evaluated until the step is automated)", PlanRenderer.Render(plan), StringComparison.Ordinal);
        Assert.Equal(1, CostAnalyzer.Analyze(plan).Identify);
    }

    [Fact]
    public void Plans_TheSameScenarioHasTheSameHash_AndTheGatewayStepsChangeIt()
    {
        Assert.Equal(PlanRenderer.Hash(PlanOf("UR-039")), PlanRenderer.Hash(PlanOf("UR-039")));
        Assert.NotEqual(PlanRenderer.Hash(PlanOf("UR-017")), PlanRenderer.Hash(PlanOf("UR-008")));
    }

    [Fact]
    public void Scope_ADispatchWindowOnAHandleThatIsNotConnected_IsAPlanError()
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var bot = s.Gateway("bot", GatewayIntents.Guilds);
                s.Step("1", "too early").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").ExpectDispatches(bot, w => w.Never("X"));
                s.Step("2", "connect").Connect(bot);
            })
        );

        Assert.Contains("not connected at this point of the plan", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Scope_AHandleConnectsOnceAndDisconnectsWhenConnected()
    {
        Assert.Contains(
            "connects once",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var bot = s.Gateway("bot", GatewayIntents.Guilds);
                        s.Step("1", "a").Connect(bot);
                        s.Step("2", "b").Disconnect(bot);
                        s.Step("3", "again").Connect(bot);
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "not connected",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var bot = s.Gateway("bot", GatewayIntents.Guilds);
                        s.Step("1", "never connected").Disconnect(bot);
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "not connected",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var bot = s.Gateway("bot", GatewayIntents.Guilds);
                        s.Step("1", "a").Connect(bot);
                        s.Step("2", "b").Disconnect(bot);
                        s.Step("3", "after the close")
                            .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                            .ExpectDispatches(bot, w => w.Never("X"));
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void Scope_TwoPassesAreTwoHandles_AndAHandleStillConnectedAtTheEndIsFine()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.Gateway("A", GatewayIntents.Guilds, shards: 2);
            var b = s.Gateway("B", GatewayIntents.Guilds, shards: 2);
            s.Step("A.connect", "first pass").Connect(a);
            s.Step("A.disconnect", "first pass").Disconnect(a);
            s.Step("B.connect", "second pass").Connect(b);
        });

        Assert.Equal(4, CostAnalyzer.Analyze(plan).Identify);
    }

    [Fact]
    public void Scope_ARawConnectionIsOpenedBeforeItIsUsed_AndOpenedOnceAtATime()
    {
        Assert.Contains(
            "not open",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var a = s.RawGateway("A");
                        s.Step("1", "send first").Raw(a, e => e.Send(Frames.Heartbeat(null)));
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "already open",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var a = s.RawGateway("A");
                        s.Step("1", "open").Raw(a, e => e.Open().ExpectOp(10));
                        s.Step("2", "open again").Raw(a, e => e.Open());
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "not open",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var a = s.RawGateway("A");
                        s.Step("1", "closed by the server").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectClose(4004));
                        s.Step("2", "use it").Raw(a, e => e.Send(Frames.Heartbeat(null)));
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "closed by the server").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectClose(4004));
            s.Step("2", "reopen it").Raw(a, e => e.Open().ExpectOp(10));
        });
    }

    [Fact]
    public void Scope_ASeqOfAConnectionThatWasNeverOpened_AndARefOfALaterStep_AreAPlanError()
    {
        Assert.Contains(
            "before that connection was opened",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var a = s.RawGateway("A");
                        var b = s.RawGateway("B");
                        s.Step("1", "resume").Raw(b, e => e.Open().Send(Frames.Resume(TokenKind.Bot, s.Unknown, SeqSpec.LastOf(a))));
                    })
                )
                .Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "before the step that captures it",
            Assert
                .Throws<ScenarioException>(() =>
                    GatewayFixture.Plan(s =>
                    {
                        var a = s.RawGateway("A");
                        var b = s.RawGateway("B");
                        Ref session = null!;
                        s.Step("1", "resume first")
                            .Raw(b, e => e.Open().Send(Frames.Resume(TokenKind.Bot, session ??= LaterSession(s, a), SeqSpec.Literal(1))));
                    })
                )
                .Message,
            StringComparison.Ordinal
        );

        static Ref LaterSession(ScenarioBuilder scenario, RawGatewayHandle handle)
        {
            Ref captured = null!;
            scenario.Step("2", "identify later").Raw(handle, e => e.Open().ExpectDispatch("READY").Capture("d.session_id", out captured));
            return captured;
        }
    }

    [Fact]
    public void Steps_ADispatchWindowOnARawStep_AnUndeclaredHandle_AndAnEmptyWindow_AreErrors()
    {
        var other = new ScenarioBuilder();
        var foreign = other.Gateway("foreign", GatewayIntents.Guilds);
        var foreignRaw = other.RawGateway("foreignraw");

        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.Step("1", "x").Connect(foreign)));
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.Step("1", "x").Raw(foreignRaw, e => e.Open())));
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var bot = s.Gateway("bot", GatewayIntents.Guilds);
                s.Step("1", "x").Connect(bot).ExpectDispatches(bot, _ => { });
            })
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var bot = s.Gateway("bot", GatewayIntents.Guilds);
                var raw = s.RawGateway("raw");
                s.Step("0", "connect").Connect(bot);
                s.Step("1", "x").Raw(raw, e => e.Open()).ExpectDispatches(bot, w => w.Never("X"));
            })
        );
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                s.Gateway("same", GatewayIntents.Guilds);
                s.RawGateway("same");
            })
        );
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.Gateway("bot", GatewayIntents.Guilds, shards: 0)));
    }

    [Fact]
    public async Task Journal_ARunOfAGatewayScenario_ProducesASummaryWithTheDispatchRowsAndNoRawId()
    {
        var fixture = new GatewayFixture();
        ScriptedGatewayClient? client = null;
        var inner = fixture.ScriptedClient(null, Ids.G1);
        fixture.Transports.Client = (spec, capture) => client = (ScriptedGatewayClient)inner(spec, capture);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "act")
                .Rest(HttpMethod.Put, $"/channels/{s.Channel("CH1")}/typing")
                .ExpectDispatches(bot, w => w.Scope(s.Channel("CH1")).InOrder(Dispatch.Named("TYPING_START")).Never("MESSAGE_CREATE"));
        });

        await fixture.RunAsync(plan, _ =>
        {
            client!.Servers[0].Push(Wire.Dispatch("TYPING_START", 5, $$"""{"channel_id":"{{Ids.CH1}}","user_id":"{{Ids.Operator}}"}"""));
            return Replies.Empty(204);
        });

        var summary = SummaryWriter.Build(fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(
            "| 1 | act | in order TYPING_START; never MESSAGE_CREATE | TYPING_START | match |",
            summary,
            StringComparison.Ordinal
        );
        Assert.Contains("IDENTIFY consumed: 1", summary, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d{17,}", summary);
    }

    [GeneratedRegex(@"\d{15,}")]
    private static partial Regex LongNumber();
}
