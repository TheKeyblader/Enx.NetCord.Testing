using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The scenarios of MP-04D run in full against scripted transports: every gesture is played by the script.</summary>
public sealed class Mp04dScenarioTests
{
    private const string CommandId = "1500000000000000888";

    private static string Token(int gesture) => FakeTokens.Interaction($"SyntheticMp04dToken{gesture}0123456789");

    private static string Interaction(int gesture, JsonObject? extra = null)
    {
        var data = new JsonObject
        {
            ["id"] = $"15000000000000009{gesture:00}",
            ["type"] = 2,
            ["token"] = Token(gesture),
            ["guild_id"] = Ids.G1,
            ["channel_id"] = Ids.TempChannel,
            ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
            ["data"] = new JsonObject { ["id"] = CommandId },
        };
        foreach (var (name, value) in extra ?? [])
        {
            data[name] = value?.DeepClone();
        }

        return Wire.Dispatch("INTERACTION_CREATE", 10 + gesture, data.ToJsonString());
    }

    private static string UserMessage() =>
        Wire.Dispatch(
            "MESSAGE_CREATE",
            90,
            new JsonObject
            {
                ["id"] = "1500000000000000777",
                ["type"] = 0,
                ["channel_id"] = Ids.TempChannel,
                ["guild_id"] = Ids.G1,
                ["author"] = new JsonObject { ["id"] = Ids.Operator, ["username"] = "operator" },
            }.ToJsonString()
        );

    private static ProbeRestResponse Answer(ProbeRestRequest request) =>
        request switch
        {
            { Method.Method: "POST" } when request.Path.StartsWith("/webhooks/", StringComparison.Ordinal) => Replies.Json(
                200,
                $$"""{"id":"15000000000000006{{request.Step[0]}}0","type":20}"""
            ),
            { Method.Method: "POST" } when request.Path.EndsWith("/messages", StringComparison.Ordinal) => Replies.Json(
                201,
                """{"id":"1500000000000000555"}"""
            ),
            { Method.Method: "POST", RouteTemplate: var route } when route.EndsWith("/channels", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{Ids.TempChannel}}"}"""
            ),
            { Method.Method: "POST", RouteTemplate: var route } when route.EndsWith("/commands", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{CommandId}}"}"""
            ),
            { Method.Method: "DELETE" or "GET" } => Replies.Json(200, "{}"),
            _ => Replies.Empty(204),
        };

    /// <summary>
    /// Runs a whole scenario and checks that no token is written. Each gesture is the command of the run, unless the instruction asks for a
    /// message.
    /// </summary>
    private static async Task<(ScriptedTransport Transport, GatewayFixture Fixture)> PlayAsync(string id, int gestures)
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
                ++played;
                server!.Push(text.Contains("send a message", StringComparison.Ordinal) ? UserMessage() : Interaction(played));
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

        return (transport, fixture);
    }

    [Fact]
    public async Task Ur052_TriesTheTokenOfAOnTheFollowupOfBAndNeverChangesTheMessageOfTheUser()
    {
        var (transport, _) = await PlayAsync("UR-052", 3);

        var followupB = transport.Requests.Single(r => r.Step == "4.d").Path.Split('/')[^1];
        Assert.All(transport.Requests.Where(r => r.Step is "4.a" or "4.b" or "4.c"), request =>
            Assert.Equal($"/webhooks/{Ids.App}/{Token(1)}/messages/{followupB}", request.Path)
        );

        // The message of the operator is only read: the run did not create it.
        var onUserMessage = transport.Requests.Where(r => r.Path.EndsWith("/1500000000000000777", StringComparison.Ordinal));
        Assert.Equal(HttpMethod.Get, Assert.Single(onUserMessage).Method);
    }

    [Fact]
    public async Task Ur043_ReadsBeforeTheDeletionThenTriesEveryRouteOfBothPasses()
    {
        var (transport, _) = await PlayAsync("UR-043", 3);

        var steps = transport.Requests.Select(r => r.Step).ToList();
        var deletion = steps.IndexOf("4");
        Assert.All(new[] { "1.c", "1.d", "2.c", "2.d", "3.a" }, step => Assert.InRange(steps.IndexOf(step), 0, deletion - 1));
        Assert.Equal(
            new[]
            {
                HttpMethod.Get,
                HttpMethod.Get,
                HttpMethod.Patch,
                HttpMethod.Patch,
                HttpMethod.Delete,
                HttpMethod.Delete,
                HttpMethod.Post,
            },
            transport.Requests.Where(r => r.Step.StartsWith("5.", StringComparison.Ordinal)).Select(r => r.Method)
        );
        Assert.Equal($"/webhooks/{Ids.App}/{Token(3)}", transport.Requests.Single(r => r.Step == "7.a").Path);
    }

    [Fact]
    public void Ur044_WatchesEachPassOnItsOwnTwoShards()
    {
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-044")!.Describe);

        Assert.Equal(
            [GatewayIntents.DirectMessages, GatewayIntents.GuildMessages, GatewayIntents.GuildMessages | GatewayIntents.DirectMessages],
            plan.Gateways.Select(g => g.Intents)
        );
        Assert.All(plan.Gateways, gateway => Assert.Equal(2, gateway.Shards));
        foreach (var (pass, handle) in new[] { ("1", "direct"), ("2", "guild"), ("3", "both") })
        {
            var windows = plan.Steps.Where(s => s.Number.StartsWith(pass + ".", StringComparison.Ordinal) && s.Dispatches is not null);
            Assert.Equal(3, windows.Count());
            Assert.All(windows, step => Assert.Equal(handle, step.Dispatches!.Handle.Label));
        }

        // Only GUILD_MESSAGES expects silence.
        Assert.All(plan.Steps.Where(s => s.Dispatches is not null), step =>
            Assert.Equal(step.Number.StartsWith("2.", StringComparison.Ordinal), step.Dispatches!.Expectation.Ordered.IsEmpty)
        );
    }

    [Fact]
    public async Task Ur033_JudgesTheThreePayloadsAndDeletesTheGlobalCommand()
    {
        const string GlobalId = "1500000000000000444";
        var fixture = new GatewayFixture();
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        var played = 0;
        fixture.Say = text =>
        {
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            var extra = ++played switch
            {
                1 => new JsonObject
                {
                    ["channel"] = new JsonObject { ["id"] = Ids.TempChannel, ["type"] = 0 },
                    ["data"] = new JsonObject
                    {
                        ["id"] = CommandId,
                        ["options"] = new JsonArray(new JsonObject { ["value"] = Ids.TempChannel }),
                    },
                },
                2 => new JsonObject
                {
                    ["data"] = new JsonObject
                    {
                        ["id"] = CommandId,
                        ["options"] = new JsonArray(
                            new JsonObject
                            {
                                ["name"] = "list",
                                ["type"] = 1,
                                ["options"] = new JsonArray(),
                            }
                        ),
                    },
                },
                _ => new JsonObject
                {
                    ["guild_id"] = null,
                    ["member"] = null,
                    ["user"] = new JsonObject { ["id"] = Ids.Operator, ["username"] = "operator" },
                    ["channel_id"] = Ids.Dm,
                    ["app_permissions"] = "442368",
                    ["data"] = new JsonObject { ["id"] = GlobalId, ["options"] = new JsonArray(new JsonObject { ["value"] = Ids.Dm }) },
                },
            };
            server!.Push(Interaction(played, extra));
        };
        var transport = new ScriptedTransport(request =>
            request.Step switch
            {
                "3.dm" => Replies.Json(200, $$"""{"id":"{{Ids.Dm}}"}"""),
                "3.global" when request.Method == HttpMethod.Post => Replies.Json(201, $$"""{"id":"{{GlobalId}}"}"""),
                _ => Answer(request),
            }
        );

        var outcome = await fixture.RunAsync(GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-033")!.Describe), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.All(new[] { "1", "2", "3.run" }, step => Assert.Equal("match", fixture.Verdicts()[step]));
        Assert.Contains(transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/applications/{Ids.App}/commands/{GlobalId}");
    }

    [Theory]
    [InlineData(false, "match")]
    [InlineData(true, "mismatch")]
    public async Task Ur049_JudgesTheIdOfTheChosenEntryAndDeletesTheGlobalCommand(bool guildIdForGlobal, string expected)
    {
        const string GlobalId = "1500000000000000444";
        var fixture = new GatewayFixture();
        ScriptedWebSocketConnection? server = null;
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => server = connection, Ids.G1);
        var played = 0;
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                // Gesture 1 chooses the global entry: the wrong case answers the guild command's ID instead.
                var data =
                    ++played == 1 && !guildIdForGlobal
                        ? new JsonObject { ["id"] = GlobalId }
                        : new JsonObject { ["id"] = CommandId, ["guild_id"] = Ids.G1 };
                server!.Push(Interaction(played, new JsonObject { ["data"] = data }));
            }
        };
        var transport = new ScriptedTransport(request =>
            request is { Method.Method: "POST", Step: "0.global" } ? Replies.Json(201, $$"""{"id":"{{GlobalId}}"}""") : Answer(request)
        );

        var outcome = await fixture.RunAsync(GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-049")!.Describe), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal(expected, fixture.Verdicts()["1"]);
        Assert.Equal("match", fixture.Verdicts()["2"]);
        Assert.Contains(transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/applications/{Ids.App}/commands/{GlobalId}");
    }

    [Fact]
    public async Task Ur042_SendsBothCasesOnEveryRouteWithoutAddingOrDroppingAField()
    {
        var (transport, _) = await PlayAsync("UR-042", 2);

        var exclusive = transport.Requests.Where(r => r.Step is "1.a" or "3.a" or "3.c" or "4.a").ToList();
        Assert.Equal(4, exclusive.Count);
        Assert.All(exclusive, request =>
        {
            var body = JsonNode.Parse(request.Body!)!;
            var mentions = (body["data"] ?? body)["allowed_mentions"]!;
            Assert.Equal("users", mentions["parse"]![0]!.GetValue<string>());
            Assert.Equal("1", mentions["users"]![0]!.GetValue<string>());
        });

        var titled = transport.Requests.Where(r => r.Step is "2.a" or "3.b" or "3.d" or "4.b").ToList();
        Assert.Equal(4, titled.Count);
        Assert.All(titled, request =>
        {
            var body = JsonNode.Parse(request.Body!)!;
            Assert.Equal(1025, (body["data"] ?? body)["attachments"]![0]!["title"]!.GetValue<string>().Length);
        });
    }
}
