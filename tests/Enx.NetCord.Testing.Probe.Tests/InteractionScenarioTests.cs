using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>UR-005 and UR-041 run in full against scripted transports: every gesture is played by the script.</summary>
public sealed class InteractionScenarioTests
{
    private const string CommandId = "1500000000000000888";

    private static string Token(int gesture) => FakeTokens.Interaction($"SyntheticScenarioToken{gesture}0123456789");

    private static string Interaction(int gesture, bool autocomplete) =>
        Wire.Dispatch(
            "INTERACTION_CREATE",
            10 + gesture,
            new JsonObject
            {
                ["id"] = $"150000000000000090{gesture}",
                ["type"] = autocomplete ? 4 : 2,
                ["token"] = Token(gesture),
                ["guild_id"] = Ids.G1,
                ["channel_id"] = Ids.TempChannel,
                ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
                ["data"] = new JsonObject { ["id"] = CommandId },
            }.ToJsonString()
        );

    private static ProbeRestResponse Answer(ProbeRestRequest request) =>
        request switch
        {
            { Method.Method: "POST", RouteTemplate: var route } when route.EndsWith("/channels", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{Ids.TempChannel}}"}"""
            ),
            { Method.Method: "POST", RouteTemplate: var route } when route.EndsWith("/commands", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{CommandId}}"}"""
            ),
            { Method.Method: "GET" } when request.Path.EndsWith("/@original", StringComparison.Ordinal) => Replies.Json(
                200,
                """{"id":"1500000000000000999","flags":64}"""
            ),
            { Method.Method: "DELETE" } => Replies.Json(200, "{}"),
            _ => Replies.Empty(204),
        };

    [Fact]
    public async Task Ur041_RerunOfGestureD_SendsTheDeferredTokenOfGestureCOnTheAutocomplete()
    {
        var fixture = new GatewayFixture { NetCordRest = new ScriptedNetCordRest() };
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        var played = 0;
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                server!.Push(Interaction(++played, text.Contains("choose its option", StringComparison.Ordinal)));
            }
        };
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-041")!.Describe);
        var transport = new ScriptedTransport(Answer);

        await fixture.RunAsync(plan, transport: transport, steps: ["0.connect", "3", "1.f", "6.run", "6.b"]);

        // Gesture C is the first one played here, gesture D the second.
        var foreign = Assert.Single(transport.Requests, r => r.Step == "1.f");
        Assert.Equal($"/interactions/1500000000000000902/{Token(1)}/callback", foreign.Path);
        Assert.Equal(8, JsonNode.Parse(foreign.Body!)!["type"]!.GetValue<int>());
        Assert.Equal(["3.a", "1.f", "6.b"], transport.Requests.Select(r => r.Step).Where(s => s is "3.a" or "1.f" or "6.b"));
        Assert.DoesNotContain("inconclusive", fixture.Verdicts().Values);
    }

    [Theory]
    [InlineData("UR-005", 3)]
    [InlineData("UR-041", 5)]
    public async Task Scenario_WithEveryGesturePlayed_SendsEveryStepAndLeaksNoToken(string id, int gestures)
    {
        var fixture = new GatewayFixture { NetCordRest = new ScriptedNetCordRest() };
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        var said = new List<string>();
        var played = 0;
        fixture.Say = text =>
        {
            said.Add(text);
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                server!.Push(Interaction(++played, text.Contains("choose its option", StringComparison.Ordinal)));
            }
        };
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find(id)!.Describe);
        var transport = new ScriptedTransport(Answer);

        var outcome = await fixture.RunAsync(plan, transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal(gestures, played);
        Assert.Equal(gestures, fixture.Journal.Of("human").Count(e => e["outcome"]!.GetValue<string>() == "done"));
        Assert.DoesNotContain("inconclusive", fixture.Verdicts().Values);
        var summary = SummaryWriter.Build(fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        for (var gesture = 1; gesture <= gestures; gesture++)
        {
            Assert.DoesNotContain(Token(gesture), fixture.Journal.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(Token(gesture), summary, StringComparison.Ordinal);
            Assert.All(said, line => Assert.DoesNotContain(Token(gesture), line, StringComparison.Ordinal));
        }
    }
}
