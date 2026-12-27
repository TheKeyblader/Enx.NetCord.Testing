using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>UR-161: the bot cites itself, the bodies of the point, and a run behind the guard with its clicks.</summary>
public sealed class Ur161ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur161ReplyPingAfterEdit());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static string Body(string number) => Step(number).Request!.Body!.RenderForPlan();

    [Fact]
    public void Catalog_HoldsUr161() => Assert.NotNull(ScenarioCatalog.Default.Find("UR-161"));

    [Fact]
    public void Plan_OnlyTheRepliesThatPingDeclareTheException()
    {
        Assert.Equal(["1", "6.a", "7.a"], Scenario.Steps.Where(s => s.Request?.Exemption is not null).Select(s => s.Number));
        Assert.All(new[] { "1", "6.a", "7.a" }, step => Assert.DoesNotContain("allowed_mentions", Body(step)));
        Assert.All(new[] { "2", "6.b", "7.b" }, step => Assert.Contains("\"replied_user\": false", Body(step)));
        Assert.True(Step("1").Precondition);
    }

    [Fact]
    public void Plan_TheEditsAreAsThePointWritesThem()
    {
        var edits = Scenario.Steps.Where(s => s.Request?.Method == HttpMethod.Patch).ToList();

        Assert.Equal(
            ["5.a", "5.c", "6.c", "6.e"],
            edits.Where(s => s.Request!.Body!.RenderForPlan().Contains("allowed_mentions")).Select(s => s.Number)
        );
        Assert.Equal(12, edits.Count);
        Assert.All(edits, s => Assert.True(s.Request!.KeepAllowedMentions));
    }

    // The default {"parse": []} would be read as an explicit allowed_mentions.
    [Fact]
    public void Plan_TheCallbacksCarryContentOnly()
    {
        Assert.All(new[] { "7.f", "7.h" }, step =>
        {
            Assert.Equal("""{"type": 7, "data": {"content": "x"}}""", Body(step));
            Assert.True(Step(step).Request!.KeepAllowedMentions);
        });
    }

    [Fact]
    public void Plan_TheWitnessAndStep8StayManual() =>
        Assert.Equal(["8", "witness"], Scenario.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_BehindTheGuard_EveryStepMatchesAndNothingIsRefused()
    {
        var (fixture, sent) = await RunAsync(_ => { }, TestContext.Current.CancellationToken);

        Assert.Empty(fixture.Refusals);
        var verdicts = fixture.Verdicts();
        Assert.All(Scenario.Steps.Where(s => s.Trigger is StepTrigger.Rest), s =>
            Assert.Equal((s.Number, "match"), (s.Number, verdicts[s.Number]))
        );
        Assert.Contains(sent, r => r.Step == "7.h");
    }

    // The bot is not in its own mentions: the run would decide nothing.
    [Fact(Timeout = 30_000)]
    public async Task RunAsync_TheAuthorIsNotListed_NothingAfterStep1IsSent()
    {
        var (_, sent) = await RunAsync(
            replica => replica.Overrides["1"] = Replies.Json(200, """{"id":"600000000000000001","type":19,"mentions":[]}"""),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(["1"], sent.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step));
    }

    private static async Task<(GatewayFixture Fixture, IReadOnlyList<ProbeRestRequest> Sent)> RunAsync(
        Action<PlanReplica> arrange,
        CancellationToken cancellationToken
    )
    {
        var fixture = new GatewayFixture { Guarded = true };
        var replica = new PlanReplica(Scenario, fixture.Configuration);
        arrange(replica);
        var connections = new List<ScriptedWebSocketConnection>();
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => connections.Add(connection), Ids.G1);
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var sequence = 100;
        var channel = string.Empty;
        var replies = new Dictionary<string, string>(StringComparer.Ordinal);

        void Push(string type, JsonObject data)
        {
            data["guild_id"] = Ids.G1;
            data["channel_id"] = channel;
            connections[0].Push(Wire.Dispatch(type, sequence++, data.ToJsonString()));
        }

        // The click of the operator, on the button the step waits for.
        fixture.Say = text =>
        {
            var step = fixture.Runtime.CurrentStep;
            if (!text.StartsWith("ACTION", StringComparison.Ordinal) || step is not ("7.e" or "7.g"))
            {
                return;
            }

            var button = step == "7.e" ? "a" : "b";
            Push(
                "INTERACTION_CREATE",
                new JsonObject
                {
                    ["id"] = step == "7.e" ? "1500000000000000901" : "1500000000000000902",
                    ["application_id"] = Ids.App,
                    ["type"] = 3,
                    ["token"] = FakeTokens.Interaction($"SyntheticUr161Token{button}0123456789"),
                    ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
                    ["data"] = new JsonObject { ["custom_id"] = "probe-ur161-" + button, ["component_type"] = 2 },
                }
            );
        };

        var transport = new ScriptedTransport(request =>
        {
            var response = replica.Answer(request);
            if (request.IsCleanup || request.Step == "setup")
            {
                return response;
            }

            switch (request.Method.Method, request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                case ("POST", ["channels", var target, "messages"]) when response.Json is JsonObject created:
                    channel = target;
                    replies[request.Step] = created["id"]!.GetValue<string>();
                    Push("MESSAGE_CREATE", created.DeepClone().AsObject());
                    break;
                case ("PATCH", ["channels", _, "messages", var message]):
                    Push("MESSAGE_UPDATE", new JsonObject { ["id"] = message });
                    break;
                case ("DELETE", ["channels", _, "messages", var message]):
                    Push("MESSAGE_DELETE", new JsonObject { ["id"] = message });
                    break;
                case ("POST", ["interactions", ..]):
                    Push("MESSAGE_UPDATE", new JsonObject { ["id"] = replies[request.Step == "7.f" ? "7.a" : "7.b"] });
                    break;
            }

            return response;
        });
        var running = fixture
            .Runner(transport: transport)
            .RunAsync(Scenario, GatewayFixture.Settings(), cancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);
        Assert.True(outcome.Completed, outcome.AbortReason);

        return (fixture, transport.Requests);
    }
}
