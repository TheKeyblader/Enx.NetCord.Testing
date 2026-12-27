using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A human step ended by an interaction: its token is registered before anything of the frame is written.</summary>
public sealed class InteractionStepTests
{
    private const string InteractionId = "1500000000000000777";

    private static readonly string Token = FakeTokens.Interaction("SyntheticInteractionTokenForTests0123456789");

    private static string Click(int sequence = 10, string customId = "go", string? user = null) =>
        Wire.Dispatch(
            "INTERACTION_CREATE",
            sequence,
            new JsonObject
            {
                ["id"] = InteractionId,
                ["type"] = 3,
                ["token"] = Token,
                ["guild_id"] = Ids.G1,
                ["channel_id"] = Ids.CH1,
                ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = user ?? Ids.Operator } },
                ["data"] = new JsonObject { ["custom_id"] = customId },
            }.ToJsonString()
        );

    private static ProbePlan Plan(Action<ScenarioBuilder, SecretRef, Ref>? more = null) =>
        GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "a click")
                .Human($"Click the button", HumanCompletion.Component("go"))
                .Capture("id", out var interaction)
                .CaptureSecret("token", "interaction-token", out var token);
            more?.Invoke(s, token, interaction);
        });

    private static void Answer(ScenarioBuilder s, SecretRef token, Ref interaction) =>
        s.Step("2", "answer")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback")
            .Json($$$"""{"type": 4, "data": {"content": "ok"}}""")
            .Expect(Expect.Status(204));

    private static GatewayFixture Fixture(List<string> said, params string[] gesture)
    {
        var fixture = new GatewayFixture();
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        fixture.Say = text =>
        {
            said.Add(text);
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                foreach (var frame in gesture)
                {
                    server!.Push(frame);
                }
            }
        };
        return fixture;
    }

    private static void AssertNoToken(GatewayFixture fixture, IEnumerable<string> said)
    {
        Assert.DoesNotContain(Token, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(
            Token,
            SummaryWriter.Build(fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)),
            StringComparison.Ordinal
        );
        Assert.All(said, line => Assert.DoesNotContain(Token, line, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Interaction_Click_TheTokenIsUsedInTheRouteAndNowhereElse()
    {
        var said = new List<string>();
        var fixture = Fixture(said, Click());
        var transport = new ScriptedTransport(_ => Replies.Empty(204));

        var outcome = await fixture.RunAsync(Plan(Answer), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Equal($"/interactions/{InteractionId}/{Token}/callback", transport.Requests.Single().Path);
        Assert.Equal("match", fixture.Verdicts()["2"]);
        Assert.Contains("INTERACTION_CREATE", fixture.Journal.Text, StringComparison.Ordinal);
        AssertNoToken(fixture, said);
    }

    [Fact]
    public async Task Interaction_OfAnotherAccount_TheTokenIsStillMasked()
    {
        var said = new List<string>();
        var fixture = Fixture(said, Click(user: Ids.Second));

        await fixture.RunAsync(Plan(Answer));

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        AssertNoToken(fixture, said);
    }

    [Fact]
    public async Task Interaction_WithoutAnAuthor_IsRefusedAndTheNextOneEndsTheStep()
    {
        var nameless = JsonNode.Parse(Click())!;
        nameless["d"]!.AsObject().Remove("member");
        var said = new List<string>();
        var fixture = Fixture(said, nameless.ToJsonString(), Click(sequence: 11));
        var transport = new ScriptedTransport(_ => Replies.Empty(204));

        await fixture.RunAsync(Plan(Answer), transport: transport);

        Assert.Equal(["ignored", "done"], fixture.Journal.Of("human").Select(e => e["outcome"]!.GetValue<string>()));
        AssertNoToken(fixture, said);
    }

    [Fact]
    public async Task Interaction_AnotherComponent_DoesNotEndTheStep()
    {
        var said = new List<string>();
        var fixture = Fixture(said, Click(customId: "other"));

        await fixture.RunAsync(Plan());

        Assert.Equal("timeout", fixture.Journal.Of("human").Single()["outcome"]!.GetValue<string>());
        AssertNoToken(fixture, said);
    }

    [Fact]
    public async Task Interaction_WaitSinceItsToken_CountsTheTimeAlreadySpent()
    {
        var said = new List<string>();
        var fixture = Fixture(said, Click());

        await fixture.RunAsync(
            Plan(
                (s, token, _) =>
                {
                    s.Step("2", "first wait").Wait(TimeSpan.FromSeconds(2), "spent");
                    s.Step("3", "after the deadline").Wait(TimeSpan.FromSeconds(30), "expiry", since: token);
                }
            )
        );

        var waits = fixture.Journal.Of("rest.wait").Select(e => e["wait_ms"]!.GetValue<long>()).ToList();
        Assert.Equal(2, waits.Count);
        Assert.InRange(waits[1], 1, 28_000);
    }

    [Fact]
    public async Task Interaction_NeverCame_NothingIsWaitedForItsToken()
    {
        var said = new List<string>();
        var fixture = Fixture(said);

        await fixture.RunAsync(Plan((s, token, _) => s.Step("2", "expiry").Wait(TimeSpan.FromMinutes(16), "expiry", since: token)));

        Assert.Empty(fixture.Journal.Of("rest.wait"));
        Assert.Equal("inconclusive", fixture.Verdicts()["2"]);
    }

    [Fact]
    public async Task Raw_InteractionCreate_TheTokenIsMaskedAndUsable()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.Push(Click());
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var raw = s.RawGateway("A");
            SecretRef? token = null;
            s.Step("1", "a raw interaction")
                .Raw(raw, e =>
                {
                    e.Open().ExpectOp(10).ExpectDispatch("INTERACTION_CREATE").CaptureSecret("d.token", "interaction-token", out var t);
                    token = t;
                });
            s.Step("2", "answer").Rest(HttpMethod.Get, $"/webhooks/{s.Application}/{token!}/messages/@original").Expect(Expect.Status(200));
        });
        var transport = new ScriptedTransport(_ => Replies.Json(200, "{}"));

        await fixture.RunAsync(plan, transport: transport);

        Assert.EndsWith($"/{Token}/messages/@original", transport.Requests.Single().Path, StringComparison.Ordinal);
        AssertNoToken(fixture, []);
    }

    private const string CommandId = "1500000000000000888";

    private static string Use(int sequence, int type, string commandId) =>
        Wire.Dispatch(
            "INTERACTION_CREATE",
            sequence,
            new JsonObject
            {
                ["id"] = InteractionId,
                ["type"] = type,
                ["token"] = Token,
                ["guild_id"] = Ids.G1,
                ["channel_id"] = Ids.CH1,
                ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
                ["data"] = new JsonObject { ["id"] = commandId },
            }.ToJsonString()
        );

    private static ProbePlan CommandPlan() =>
        GatewayFixture.Plan(s =>
        {
            var command = s.TempGuildCommand(s.Guild("G1"), "ur900", """[{"type":3,"name":"text","description":"Text"}]""");
            var bot = s.Gateway("bot", GatewayIntents.Guilds);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("1", "the command").Human($"Run {command}", HumanCompletion.Command(command));
        });

    [Fact]
    public async Task TempGuildCommand_Run_IsCreatedNamedInTheInstructionUsedAndDeleted()
    {
        var said = new List<string>();
        // An autocomplete of the same command and another command do not end a step that waits for its use.
        var fixture = Fixture(said, Use(10, 4, CommandId), Use(11, 2, InteractionId), Use(12, 2, CommandId));
        var transport = new ScriptedTransport(request =>
            request.Method == HttpMethod.Post ? Replies.Json(201, $$"""{"id":"{{CommandId}}"}""") : Replies.Empty(204)
        );

        var outcome = await fixture.RunAsync(CommandPlan(), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal("observed", fixture.Verdicts()["1"]);
        Assert.Equal($"/applications/{Ids.App}/guilds/{Ids.G1}/commands", transport.Requests[0].Path);
        Assert.Contains("\"name\":\"probe-", transport.Requests[0].Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<run>", transport.Requests[0].Body, StringComparison.Ordinal);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        Assert.Equal($"/applications/{Ids.App}/guilds/{Ids.G1}/commands/{CommandId}", transport.Requests[^1].Path);
        Assert.Contains(said, line =>
            line.StartsWith("ACTION", StringComparison.Ordinal) && line.Contains("Run /probe-", StringComparison.Ordinal)
        );
        AssertNoToken(fixture, said);
    }

    [Fact]
    public void TempGuildCommand_Plan_ShowsItsLabelAndItsQuota()
    {
        var plan = CommandPlan();
        var text = PlanRenderer.Render(plan);

        Assert.Contains("HUMAN \"Run {command}\"", text, StringComparison.Ordinal);
        Assert.Contains("ends on slash command {command} by Operator on bot", text, StringComparison.Ordinal);
        Assert.Contains("application-command creates: 1 (200 per day per guild)", text, StringComparison.Ordinal);
        Assert.Contains("ApplicationId", plan.Requires);
        Assert.Contains("Guilds:G1", plan.Requires);
    }

    [Fact]
    public void TempGuildCommand_SameNameTwiceOrBadOptions_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                s.TempGuildCommand(s.Guild("G1"), "ur900");
                s.TempGuildCommand(s.Guild("G1"), "ur900");
            })
        );
        Assert.Throws<ScenarioException>(() => GatewayFixture.Plan(s => s.TempGuildCommand(s.Guild("G1"), "ur900", "{}")));
    }

    [Fact]
    public void Interaction_AllowedMentions_AreAddedToMessageCallbacksOnly()
    {
        var plan = Plan(
            (s, token, interaction) =>
            {
                StepBuilder Callback(string number) =>
                    s.Step(number, "callback")
                        .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback")
                        .Expect(Expect.Status(204));

                Callback("2").Json($$$"""{"type":4,"data":{}}""");
                Callback("3").Json($$$"""{"type":5,"data":{}}""");
                Callback("4").Json($$$"""{"type":9,"data":{}}""");
            }
        );

        var text = PlanRenderer.Render(plan);

        Assert.Single(text.Split('\n'), line => line.Contains("allowed_mentions", StringComparison.Ordinal));
        Assert.Contains("\"type\":4,\"data\":{\"allowed_mentions\"", text, StringComparison.Ordinal);
    }
}
