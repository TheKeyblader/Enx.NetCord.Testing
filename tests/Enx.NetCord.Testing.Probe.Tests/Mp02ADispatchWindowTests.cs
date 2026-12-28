using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The dispatch windows of UR-016 (2.b) and UR-023 (3.b, 5.a, 5.c), with a scripted Gateway that says what each case says, behind the
/// guard of a real run.
/// </summary>
public sealed class Mp02ADispatchWindowTests
{
    [Theory]
    [InlineData(new[] { "GUILD_UPDATE", "CHANNEL_DELETE" }, "match", null)]
    [InlineData(new[] { "CHANNEL_DELETE", "GUILD_UPDATE" }, "mismatch", "CHANNEL_DELETE comes first (the fake before PAR-REST-04A)")]
    [InlineData(new[] { "CHANNEL_DELETE" }, "mismatch", "no GUILD_UPDATE")]
    public async Task Ur016_TheOrderOfTheDeletion_IsJudged(string[] dispatches, string verdict, string? alternative)
    {
        var (fixture, journal) = await RunAsync("UR-016", (request, push) =>
        {
            if (request.Step != "2.b")
            {
                return;
            }

            var channel = request.Path.Split('/')[^1];
            foreach (var name in dispatches)
            {
                push(
                    name,
                    name == "GUILD_UPDATE"
                        ? new JsonObject { ["id"] = Ids.G1, ["system_channel_id"] = null }
                        : new JsonObject { ["id"] = channel, ["guild_id"] = Ids.G1 }
                );
            }
        });

        AssertWindow(fixture, journal, "2.b", verdict, alternative);
    }

    [Theory]
    [InlineData("ordinary", "match", null)]
    [InlineData("ordinary,starter", "mismatch", "the bulk event names the kept system message too")]
    [InlineData("", "mismatch", null)]
    [InlineData("single", "mismatch", "a MESSAGE_DELETE is sent instead")]
    public async Task Ur023_TheBulkEventOfTheMixedDeletion_IsJudged(string named, string verdict, string? alternative)
    {
        var (fixture, journal) = await RunAsync("UR-023", (request, push) =>
        {
            if (request.Step != "3.b" || named.Length == 0)
            {
                return;
            }

            var body = JsonNode.Parse(request.Body!)!["messages"]!.AsArray();
            if (named == "single")
            {
                push(
                    "MESSAGE_DELETE",
                    new JsonObject
                    {
                        ["guild_id"] = Ids.G1,
                        ["channel_id"] = ChannelOf(request),
                        ["id"] = body[0]!.GetValue<string>(),
                    }
                );
                return;
            }

            var ids = new JsonArray();
            foreach (var name in named.Split(','))
            {
                ids.Add(body[name == "ordinary" ? 0 : 1]!.GetValue<string>());
            }

            push("MESSAGE_DELETE_BULK", Bulk(request, ids));
        });

        AssertWindow(fixture, journal, "3.b", verdict, alternative);
    }

    [Theory]
    [InlineData(false, "match", null)]
    [InlineData(true, "mismatch", "a MESSAGE_DELETE_BULK is sent")]
    public async Task Ur023_TheSilenceOfTheDeletionOfSystemMessagesAlone_IsJudged(bool sent, string verdict, string? alternative)
    {
        var (fixture, journal) = await RunAsync("UR-023", (request, push) =>
        {
            if (request.Step == "5.c" && sent)
            {
                push("MESSAGE_DELETE_BULK", Bulk(request, new JsonArray()));
            }
        });

        AssertWindow(fixture, journal, "5.c", verdict, alternative);
    }

    [Theory]
    [InlineData(4, "match", null)]
    [InlineData(null, "mismatch", "no MESSAGE_CREATE for the renaming")]
    public async Task Ur023_TheWitnessOfTheRenaming_IsJudged(int? type, string verdict, string? alternative)
    {
        var (fixture, journal) = await RunAsync("UR-023", (request, push) =>
        {
            if (request.Step == "5.a" && type is { } created)
            {
                push(
                    "MESSAGE_CREATE",
                    new JsonObject
                    {
                        ["id"] = "600000000000000004",
                        ["guild_id"] = Ids.G1,
                        ["channel_id"] = ChannelOf(request),
                        ["type"] = created,
                        ["author"] = new JsonObject { ["id"] = Ids.Bot },
                    }
                );
            }
        });

        AssertWindow(fixture, journal, "5.a", verdict, alternative);
    }

    private static string ChannelOf(ProbeRestRequest request) => request.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)[1];

    private static JsonObject Bulk(ProbeRestRequest request, JsonArray ids) =>
        new()
        {
            ["guild_id"] = Ids.G1,
            ["channel_id"] = ChannelOf(request),
            ["ids"] = ids,
        };

    private static void AssertWindow(
        GatewayFixture fixture,
        IReadOnlyList<JsonObject> expectations,
        string step,
        string verdict,
        string? alternative
    )
    {
        var window = Assert.Single(expectations, e =>
            e["step"]!.GetValue<string>() == step && e["subject"]!.GetValue<string>() == "gateway"
        );
        Assert.Equal(verdict, window["verdict"]!.GetValue<string>());
        Assert.Equal(alternative, window["alternative"]?.GetValue<string>());
        Assert.Empty(fixture.Refusals);
    }

    private static async Task<(GatewayFixture Fixture, IReadOnlyList<JsonObject> Expectations)> RunAsync(
        string id,
        Action<ProbeRestRequest, Action<string, JsonObject>> server
    )
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var fixture = new GatewayFixture { Guarded = true };
        var replica = new PlanReplica(plan, fixture.Configuration);
        ScriptedWebSocketConnection? connection = null;
        fixture.Transports.Client = fixture.ScriptedClient((opened, _) => connection = opened, Ids.G1);
        var sequence = 100;
        void Push(string type, JsonObject data) => connection!.Push(Wire.Dispatch(type, sequence++, data.ToJsonString()));

        var outcome = await fixture.RunAsync(plan, request =>
        {
            var response = replica.Answer(request);
            if (!request.IsCleanup)
            {
                server(request, Push);
            }

            return response;
        });

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        return (fixture, [.. fixture.Journal.Of("expectation")]);
    }
}
