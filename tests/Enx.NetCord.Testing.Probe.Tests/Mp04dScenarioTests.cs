using System.Globalization;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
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

    // Setup and cleanup: the resources get the IDs the gestures name. A step of the plan is answered by the caller.
    private static ProbeRestResponse Resources(ProbeRestRequest request) =>
        request switch
        {
            { Method.Method: "DELETE" } => Replies.Json(200, "{}"),
            { RouteTemplate: var route } when route.EndsWith("/channels", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{Ids.TempChannel}}"}"""
            ),
            { RouteTemplate: var route } when route.EndsWith("/commands", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{CommandId}}"}"""
            ),
            _ => Replies.Json(201, """{"id":"1500000000000000555"}"""),
        };

    // The bodies of the fake, written by hand: the replica builds its answers from the plan, so it cannot show a wrong expectation.
    private const string ExclusiveMentions =
        """{"_errors":[{"code":"MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE","message":"parse:[\"users\"] and users: [ids...] are mutually exclusive."}]}""";

    private const string LongTitle = """{"_errors":[{"code":"BASE_TYPE_MAX_LENGTH","message":"Must be 1024 or fewer in length."}]}""";

    private const string UnknownMessage = """{"message":"Unknown Message","code":10008}""";

    private const string UnknownChannel = """{"message":"Unknown Channel","code":10003}""";

    private static ProbeRestResponse InvalidForm(string errors) =>
        Replies.Json(400, $$"""{"message":"Invalid Form Body","code":50035,"errors":{{errors}}}""");

    /// <summary>
    /// Runs a whole scenario against a Discord that answers each step with its main expectation, or with the answer given for it, so that
    /// every REST step must match, and checks that no token is written. Each gesture is the command of the run, unless the instruction
    /// asks for a message.
    /// </summary>
    private static async Task<(ScriptedTransport Transport, GatewayFixture Fixture)> PlayAsync(
        string id,
        int gestures,
        params (string Step, ProbeRestResponse Response)[] answers
    )
    {
        var fixture = new GatewayFixture { NetCordRest = new ScriptedNetCordRest(), Guarded = true };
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
        var replica = new PlanReplica(plan, fixture.Configuration);
        foreach (var (step, response) in answers)
        {
            replica.Overrides.Add(step, response);
        }

        var transport = new ScriptedTransport(request =>
            request.Step == "setup" || request.IsCleanup ? Resources(request) : replica.Answer(request)
        );

        var outcome = await fixture.RunAsync(plan, transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(fixture.Refusals);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal(gestures, played);
        Assert.Equal(gestures, fixture.Journal.Of("human").Count(e => e["outcome"]!.GetValue<string>() == "done"));
        var verdicts = fixture.Verdicts();
        Assert.DoesNotContain("inconclusive", verdicts.Values);
        Assert.All(plan.Steps.Where(s => s.Trigger == StepTrigger.Rest), step => Assert.Equal("match", verdicts[step.Number]));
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
        var (transport, _) = await PlayAsync("UR-052", 3, ("4.a", Replies.Json(404, UnknownMessage)));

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
        var (transport, _) = await PlayAsync(
            "UR-043",
            3,
            ("5.a", Replies.Json(404, UnknownMessage)),
            ("5.g", Replies.Json(404, UnknownChannel))
        );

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
    public async Task Ur044_WithoutAGuildOnShard1_StopsBeforeAnyIdentifyAndAnyGesture()
    {
        // Both guilds of the offline configuration are on shard 0.
        var fixture = new GatewayFixture();
        fixture.Transports.Client = fixture.ScriptedClient();
        var said = new List<string>();
        fixture.Say = said.Add;
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-044")!.Describe);
        var transport = new ScriptedTransport(Resources);

        var outcome = await fixture.RunAsync(plan, transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(transport.Requests);
        Assert.Empty(fixture.Journal.Of("gateway.frame"));
        Assert.DoesNotContain(said, line => line.StartsWith("ACTION", StringComparison.Ordinal));
        Assert.All(fixture.Verdicts().Values, verdict => Assert.Equal("inconclusive", verdict));
        var end = fixture.Journal.Of("step.end").First(e => e["step"]!.GetValue<string>() == "0.guild");
        Assert.Contains("maps to shard 1 of 2", end["reason"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains(said, line => line.Contains("maps to shard 1 of 2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur044_WithAGuildOnShard1_JudgesTheThreePassesAndAnEphemeralLeakedUnderGuildMessages()
    {
        // Adding 2^22 to a snowflake moves it to the next shard of two.
        var shard1 = (ulong.Parse(Ids.G1, CultureInfo.InvariantCulture) + (1UL << 22)).ToString(CultureInfo.InvariantCulture);
        var fixture = new GatewayFixture(
            configuration: ProbeConfiguration.FromPairs([
                .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
                new("Guilds:G3", shard1),
            ])
        )
        {
            Guarded = true,
        };

        // The handles connect one at a time: the last connection of a shard is the one of the current pass.
        var shards = new ScriptedWebSocketConnection[2];
        fixture.Transports.Client = fixture.ScriptedClient((connection, shard) => shards[shard] = connection);
        fixture.Say = text =>
        {
            if (text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                shards[1].Push(Interaction(1, new JsonObject { ["guild_id"] = shard1 }));
            }
        };

        // An ephemeral message reaches the bot on shard 0, without guild.
        var sequence = 20;
        void Ephemeral(string name, string id, string? content)
        {
            var data = new JsonObject { ["id"] = id, ["channel_id"] = Ids.TempChannel };
            if (content is not null)
            {
                data["content"] = content;
                data["flags"] = 64;
                data["author"] = new JsonObject { ["id"] = Ids.Bot, ["username"] = "bot" };
            }

            shards[0].Push(Wire.Dispatch(name, sequence++, data.ToJsonString()));
        }

        const string Original = "1500000000000000601";
        const string Leaked = "1500000000000000602";
        const string Followup = "1500000000000000603";
        var transport = new ScriptedTransport(request =>
        {
            if (request.Step == "setup" || request.IsCleanup)
            {
                return Resources(request);
            }

            switch (request.Step)
            {
                case "0.guild":
                    return Replies.Json(200, "{}");
                case "1.a":
                    Ephemeral("MESSAGE_CREATE", Original, "ur044 direct");
                    return Replies.Empty(204);
                case "1.b":
                    Ephemeral("MESSAGE_UPDATE", Original, "ur044 direct edited");
                    return Replies.Json(200, $$"""{"id":"{{Original}}"}""");
                case "1.c":
                    Ephemeral("MESSAGE_DELETE", Original, null);
                    return Replies.Empty(204);
                case "2.a":
                    // The leak: GUILD_MESSAGES alone receives the creation.
                    Ephemeral("MESSAGE_CREATE", Leaked, "ur044 pass 2");
                    return Replies.Json(200, $$"""{"id":"{{Leaked}}"}""");
                case "2.b":
                    return Replies.Json(200, $$"""{"id":"{{Leaked}}"}""");
                case "3.a":
                    Ephemeral("MESSAGE_CREATE", Followup, "ur044 pass 3");
                    return Replies.Json(200, $$"""{"id":"{{Followup}}"}""");
                case "3.b":
                    Ephemeral("MESSAGE_UPDATE", Followup, "ur044 pass 3 edited");
                    return Replies.Json(200, $$"""{"id":"{{Followup}}"}""");
                case "3.c":
                    Ephemeral("MESSAGE_DELETE", Followup, null);
                    return Replies.Empty(204);
                default:
                    return Replies.Empty(204);
            }
        });

        var outcome = await fixture.RunAsync(GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-044")!.Describe), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(fixture.Refusals);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal($"/guilds/{shard1}", transport.Requests.Single(r => r.Step == "0.guild").Path);
        var verdicts = fixture.Verdicts();
        Assert.All(new[] { "0.guild", "1.a", "1.b", "1.c", "2.b", "2.c", "3.a", "3.b", "3.c" }, step =>
            Assert.Equal("match", verdicts[step])
        );
        Assert.Equal("mismatch", verdicts["2.a"]);
        var window = Assert.Single(fixture.Journal.Of("expectation"), e =>
            e["step"]!.GetValue<string>() == "2.a" && e["subject"]!.GetValue<string>() == "gateway"
        );
        Assert.Equal("received under GUILD_MESSAGES", window["alternative"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ur033_JudgesTheThreePayloadsAndDeletesTheGlobalCommand()
    {
        const string GlobalId = "1500000000000000444";
        var fixture = new GatewayFixture { Guarded = true };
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
                        ["resolved"] = new JsonObject
                        {
                            ["channels"] = new JsonObject
                            {
                                [Ids.TempChannel] = new JsonObject { ["type"] = 0, ["permissions"] = "8" },
                            },
                        },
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
                    ["data"] = new JsonObject
                    {
                        ["id"] = GlobalId,
                        ["options"] = new JsonArray(new JsonObject { ["value"] = Ids.Dm }),
                        ["resolved"] = new JsonObject { ["channels"] = new JsonObject { [Ids.Dm] = new JsonObject { ["type"] = 1 } } },
                    },
                },
            };
            server!.Push(Interaction(played, extra));
        };
        var transport = new ScriptedTransport(request =>
            request.Step switch
            {
                "3.dm" => Replies.Json(200, $$"""{"id":"{{Ids.Dm}}"}"""),
                "3.global" when request.Method == HttpMethod.Post => Replies.Json(201, $$"""{"id":"{{GlobalId}}"}"""),
                _ => Resources(request),
            }
        );

        var outcome = await fixture.RunAsync(GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-033")!.Describe), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(fixture.Refusals);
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
        var fixture = new GatewayFixture { Guarded = true };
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
            request is { Method.Method: "POST", Step: "0.global" } ? Replies.Json(201, $$"""{"id":"{{GlobalId}}"}""") : Resources(request)
        );

        var outcome = await fixture.RunAsync(GatewayFixture.Plan(ScenarioCatalog.Default.Find("UR-049")!.Describe), transport: transport);

        Assert.Null(outcome.AbortReason);
        Assert.Empty(fixture.Refusals);
        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal(expected, fixture.Verdicts()["1"]);
        Assert.Equal("match", fixture.Verdicts()["2"]);
        Assert.Contains(transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/applications/{Ids.App}/commands/{GlobalId}");
    }

    [Fact]
    public async Task Ur042_SendsBothCasesOnEveryRouteWithoutAddingOrDroppingAField()
    {
        var (transport, _) = await PlayAsync(
            "UR-042",
            2,
            ("1.a", InvalidForm("""{"data":{"allowed_mentions":""" + ExclusiveMentions + "}}")),
            ("2.a", InvalidForm("""{"data":{"attachments":{"0":{"title":""" + LongTitle + "}}}}"))
        );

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
