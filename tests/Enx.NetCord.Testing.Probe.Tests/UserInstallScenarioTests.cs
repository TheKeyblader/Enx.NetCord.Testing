using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The scenarios of MP-UR125 (application installed by a user) run in full against scripted transports: every gesture is played by the
/// script, with the payloads the fake writes, by hand, so that a wrong expectation of the scenario shows.
/// </summary>
public sealed class UserInstallScenarioTests
{
    private const string GlobalId = "1600000000000000001";
    private const string LocalId = "1600000000000000002";
    private const string BotDm = "1600000000000000003";
    private const string PairDm = "1600000000000000004";
    private const string GroupDm = "1600000000000000005";
    private const string GuildCommandId = "1600000000000000006";
    private const string BothId = "1600000000000000007";
    private const string UserOnlyId = "1600000000000000008";

    // Separates the frames that one gesture makes Discord send.
    private const char Then = '\u001e';

    private static string Token(int gesture) => FakeTokens.Interaction($"SyntheticUr125Token{gesture}0123456789");

    private static JsonObject User(string id) => new() { ["id"] = id, ["username"] = "someone" };

    private static JsonObject Owners(string? guild, string? user)
    {
        var owners = new JsonObject();
        if (guild is not null)
        {
            owners["0"] = guild;
        }

        if (user is not null)
        {
            owners["1"] = user;
        }

        return owners;
    }

    // What every interaction holds; a gesture adds its place, its invoker and its data.
    private static string Interaction(int gesture, int type, JsonObject data, JsonObject owners, int context, JsonObject rest)
    {
        var payload = new JsonObject
        {
            ["id"] = $"17000000000000000{gesture:00}",
            ["type"] = type,
            ["token"] = Token(gesture),
            ["data"] = data,
            ["authorizing_integration_owners"] = owners,
            ["context"] = context,
        };
        foreach (var (name, value) in rest)
        {
            payload[name] = value?.DeepClone();
        }

        return Wire.Dispatch("INTERACTION_CREATE", 100 + gesture, payload.ToJsonString());
    }

    private static JsonObject InGuild(string guild, string channel, string user, string appPermissions, string? channelAppPermissions)
    {
        var channelObject = new JsonObject
        {
            ["id"] = channel,
            ["type"] = 0,
            ["permissions"] = "8",
        };
        if (channelAppPermissions is not null)
        {
            channelObject["app_permissions"] = channelAppPermissions;
        }

        return new JsonObject
        {
            ["guild_id"] = guild,
            ["guild"] = new JsonObject
            {
                ["id"] = guild,
                ["locale"] = "en-US",
                ["features"] = new JsonArray(),
            },
            ["channel_id"] = channel,
            ["channel"] = channelObject,
            ["member"] = new JsonObject { ["user"] = User(user), ["permissions"] = "8" },
            ["app_permissions"] = appPermissions,
        };
    }

    private static JsonObject InPrivate(string channel, string user, string appPermissions, JsonObject channelObject)
    {
        channelObject["id"] = channel;
        return new JsonObject
        {
            ["channel_id"] = channel,
            ["channel"] = channelObject,
            ["user"] = User(user),
            ["app_permissions"] = appPermissions,
        };
    }

    private static JsonObject PairChannel() => new() { ["type"] = 1, ["recipients"] = new JsonArray(User(Ids.Operator), User(Ids.Second)) };

    private static JsonObject GroupChannel() =>
        new()
        {
            ["type"] = 3,
            ["owner_id"] = Ids.Second,
            ["managed"] = false,
            ["recipients"] = new JsonArray(User(Ids.Operator), User(Ids.Second)),
        };

    private static JsonObject Command(string id) => new() { ["id"] = id, ["name"] = "probe" };

    private static JsonObject Resolving(JsonObject data, string channel)
    {
        data["resolved"] = new JsonObject
        {
            ["channels"] = new JsonObject
            {
                [channel] = new JsonObject
                {
                    ["id"] = channel,
                    ["type"] = 0,
                    ["permissions"] = "8",
                },
            },
        };
        return data;
    }

    private static JsonObject Click(string customId) => new() { ["custom_id"] = customId, ["component_type"] = 2 };

    private static string[] Ur125Payloads() =>
        [
            Interaction(
                1,
                2,
                // The channel option of 1.run: without the bot, the resolved channel has no app_permissions either.
                Resolving(Command(GlobalId), Ids.CH2),
                Owners(null, Ids.Operator),
                0,
                InGuild(Ids.G2, Ids.CH2, Ids.Operator, "442368", null)
            ),
            Interaction(2, 3, Click("probe-ur125-go"), Owners(null, Ids.Operator), 0, InGuild(Ids.G2, Ids.CH2, Ids.Second, "311296", null)),
            Interaction(3, 2, Command(GlobalId), Owners(Ids.G1, Ids.Operator), 0, InGuild(Ids.G1, Ids.TempChannel, Ids.Operator, "8", "8")),
            Interaction(
                4,
                2,
                Command(GlobalId),
                Owners("0", Ids.Operator),
                1,
                InPrivate(BotDm, Ids.Operator, "442368", new JsonObject { ["type"] = 1 })
            ),
            Interaction(5, 2, Command(GlobalId), Owners(null, Ids.Operator), 2, InPrivate(PairDm, Ids.Operator, "180224", PairChannel())),
            Interaction(
                6,
                3,
                Click("probe-ur125-pair"),
                Owners(null, Ids.Operator),
                2,
                InPrivate(PairDm, Ids.Second, "180224", PairChannel())
            ),
            Interaction(7, 2, Command(GlobalId), Owners(null, Ids.Operator), 2, InPrivate(GroupDm, Ids.Operator, "180224", GroupChannel())),
            Interaction(8, 2, Command(LocalId), Owners(Ids.G1, null), 0, InGuild(Ids.G1, Ids.TempChannel, Ids.Operator, "8", "8")),
        ];

    private static ProbeRestResponse Resources(ProbeRestRequest request) =>
        request switch
        {
            { Method.Method: "DELETE" } => Replies.Json(200, "{}"),
            { RouteTemplate: var route } when route.EndsWith("/channels", StringComparison.Ordinal) => Replies.Json(
                201,
                $$"""{"id":"{{Ids.TempChannel}}"}"""
            ),
            _ => Replies.Json(201, $$"""{"id":"{{LocalId}}"}"""),
        };

    private sealed record Run(ScriptedTransport Transport, GatewayFixture Fixture, ProbePlan Plan, RunOutcomeView Outcome);

    private sealed record RunOutcomeView(string? AbortReason, int CleanupFailures, int Gestures, IReadOnlyList<string> Said);

    // The gesture n of the run is the payload n: each instruction of the runner pushes the next one.
    private static async Task<Run> PlayAsync(
        string id,
        string[] payloads,
        Func<ProbeRestRequest, ScriptedWebSocketConnection, PlanReplica, ProbeRestResponse> rest,
        string? skip = null
    )
    {
        var fixture = new GatewayFixture { NetCordRest = new ScriptedNetCordRest() };
        var shards = new ScriptedWebSocketConnection[2];
        fixture.Transports.Client = fixture.ScriptedClient((connection, shard) => shards[shard] = connection, Ids.G1);
        var said = new List<string>();
        var played = 0;
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        fixture.Say = text =>
        {
            said.Add(text);
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            if (skip is not null && text.Contains(skip, StringComparison.Ordinal))
            {
                // A skipped gesture sends nothing: its payload is dropped so that the next gesture gets its own.
                played++;
                lines.Writer.TryWrite("skip");
            }
            else if (text.Contains("Press Enter", StringComparison.OrdinalIgnoreCase))
            {
                lines.Writer.TryWrite(string.Empty);
            }
            else if (played < payloads.Length)
            {
                foreach (var frame in payloads[played++].Split(Then))
                {
                    shards[0].Push(frame);
                }
            }
        };
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find(id)!.Describe);
        var replica = new PlanReplica(plan, fixture.Configuration);
        var transport = new ScriptedTransport(request =>
            request.Step == "setup" || request.IsCleanup ? Resources(request) : rest(request, shards[0], replica)
        );

        var outcome = await fixture.RunAsync(plan, transport: transport);

        return new Run(transport, fixture, plan, new RunOutcomeView(outcome.AbortReason, outcome.CleanupFailures.Count, played, said));
    }

    private static ProbeRestResponse Ur125Rest(ProbeRestRequest request, ScriptedWebSocketConnection shard, PlanReplica replica)
    {
        switch (request.Step)
        {
            case "0.global":
                return Replies.Json(201, $$"""{"id":"{{GlobalId}}"}""");
            case "0.dm":
                return Replies.Json(200, $$"""{"id":"{{BotDm}}"}""");
            case "1.e" or "3.b" or "5.d":
                return Replies.Json(200, """{"id":"1800000000000000001"}""");
            case "2.a":
                shard.Push(Ephemeral(Ids.CH2, "ur125 ephemeral click", 200));
                return replica.Answer(request);
            case "6.a":
                shard.Push(Ephemeral(PairDm, "ur125 ephemeral user dm", 201));
                return replica.Answer(request);
            default:
                return replica.Answer(request);
        }
    }

    private static string Ephemeral(string channel, string content, int sequence) =>
        Wire.Dispatch(
            "MESSAGE_CREATE",
            sequence,
            new JsonObject
            {
                ["id"] = "1800000000000000002",
                ["channel_id"] = channel,
                ["content"] = content,
                ["flags"] = 64,
                ["author"] = User(Ids.Bot),
            }.ToJsonString()
        );

    private static void AssertEveryStepMatched(Run run, int gestures)
    {
        Assert.Null(run.Outcome.AbortReason);
        Assert.Equal(0, run.Outcome.CleanupFailures);
        Assert.Equal(gestures, run.Outcome.Gestures);
        Assert.Equal(gestures, run.Fixture.Journal.Of("human").Count(e => e["outcome"]!.GetValue<string>() == "done"));
        var verdicts = run.Fixture.Verdicts();
        Assert.All(run.Plan.Steps.Where(s => s.Trigger is not StepTrigger.NotAutomated), step =>
            Assert.Equal((step.Number, "match"), (step.Number, verdicts[step.Number]))
        );

        var summary = SummaryWriter.Build(run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        for (var gesture = 1; gesture <= gestures; gesture++)
        {
            Assert.DoesNotContain(Token(gesture), run.Fixture.Journal.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(Token(gesture), summary, StringComparison.Ordinal);
            Assert.All(run.Outcome.Said, line => Assert.DoesNotContain(Token(gesture), line, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Ur125_WithThePayloadsOfTheFake_MatchesEveryStepAndDeletesTheGlobalCommand()
    {
        var run = await PlayAsync("UR-125", Ur125Payloads(), Ur125Rest);

        AssertEveryStepMatched(run, 8);
        Assert.Contains(run.Transport.Requests, r => r.IsCleanup && r.Path == $"/applications/{Ids.App}/commands/{GlobalId}");

        // The witness with the key "0" sends six followups, the interaction without it five plus one refused, the deferred one six plus one.
        Assert.Equal(6, run.Transport.Requests.Count(r => r.Step == "3.b"));
        Assert.Equal(4, run.Transport.Requests.Count(r => r.Step == "1.e"));
        Assert.Equal(4, run.Transport.Requests.Count(r => r.Step == "5.d"));
    }

    [Fact]
    public async Task Ur125_WhenTheApplicationIsAuthorizedInG2_StopsBeforeAnyWriteAndAnyGesture()
    {
        var run = await PlayAsync("UR-125", Ur125Payloads(), (request, shard, replica) =>
            request.Step == "0.g2" ? Replies.Json(200, "[]") : Ur125Rest(request, shard, replica)
        );

        Assert.Equal(0, run.Outcome.Gestures);
        Assert.Equal(["0.app", "0.g2"], run.Transport.Requests.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step));
        Assert.Empty(run.Fixture.Journal.Of("gateway.frame"));
    }

    [Fact]
    public async Task Ur125_SixthFollowupAccepted_IsAMismatchThatNamesTheAlternative()
    {
        var run = await PlayAsync("UR-125", Ur125Payloads(), (request, shard, replica) =>
            request.Step == "5.f" ? Replies.Json(200, """{"id":"1800000000000000003"}""") : Ur125Rest(request, shard, replica)
        );

        Assert.Equal("mismatch", run.Fixture.Verdicts()["5.f"]);
        var alternative = run.Fixture.Expectations("5.f").Single()["alternative"]!.GetValue<string>();
        Assert.StartsWith("accepted", alternative, StringComparison.Ordinal);
    }

    private static string[] Ur135Payloads(string clickPermissions = "311296") =>
        [
            Interaction(1, 2, Command(GuildCommandId), Owners(Ids.G2, null), 0, InGuild(Ids.G2, Ids.CH2, Ids.Operator, "311296", null)),
            Interaction(2, 2, Command(BothId), Owners(Ids.G2, Ids.Operator), 0, InGuild(Ids.G2, Ids.CH2, Ids.Operator, "311296", null)),
            Interaction(3, 2, Command(GuildCommandId), Owners(Ids.G2, null), 0, InGuild(Ids.G2, Ids.CH2, Ids.Operator, "442368", null)),
            Wire.GuildCreate(Ids.G2, 150),
            Wire.GuildCreate(Ids.G2, 152) + Then + GuildDelete(153),
            Interaction(
                6,
                3,
                Click("probe-ur135-go"),
                Owners(null, Ids.Operator),
                0,
                InGuild(Ids.G2, Ids.CH2, Ids.Second, clickPermissions, null)
            ),
            PermissionsUpdate(Ids.G1, 160),
            Interaction(
                8,
                2,
                Command(UserOnlyId),
                Owners(null, Ids.Operator),
                0,
                InGuild(Ids.G1, Ids.TempChannel, Ids.Operator, "442368", "8")
            ),
            Interaction(9, 2, Command(LocalId), Owners(Ids.G1, null), 0, InGuild(Ids.G1, Ids.TempChannel, Ids.Operator, "8", "8")),
        ];

    private static string PermissionsUpdate(string guild, int sequence) =>
        Wire.Dispatch(
            "APPLICATION_COMMAND_PERMISSIONS_UPDATE",
            sequence,
            new JsonObject
            {
                ["id"] = LocalId,
                ["application_id"] = Ids.App,
                ["guild_id"] = guild,
                ["permissions"] = new JsonArray(),
            }.ToJsonString()
        );

    private static string GuildDelete(int sequence) =>
        Wire.Dispatch("GUILD_DELETE", sequence, new JsonObject { ["id"] = Ids.G2 }.ToJsonString());

    private static ProbeRestResponse Ur135Rest(ProbeRestRequest request, ScriptedWebSocketConnection shard, PlanReplica replica)
    {
        switch (request.Step)
        {
            case "1.a":
                return Replies.Json(201, $$"""{"id":"{{GuildCommandId}}"}""");
            case "0.global01":
                return Replies.Json(201, $$"""{"id":"{{BothId}}"}""");
            case "0.global1":
                return Replies.Json(201, $$"""{"id":"{{UserOnlyId}}"}""");
            case "0.g1cmd":
                return Replies.Json(201, $$"""{"id":"{{LocalId}}"}""");
            case "4.d":
                return Replies.Json(200, """{"id":"1800000000000000001"}""");
            case "9.a":
                return Replies.Json(200, $$"""{"id":"{{GuildCommandId}}"}""");
            case "7.a":
                return GuildWithEveryone("0");
            case "7.b":
                shard.Push(GuildDelete(151));
                return replica.Answer(request);
            default:
                return replica.Answer(request);
        }
    }

    private static ProbeRestResponse GuildWithEveryone(string permissions) =>
        Replies.Json(200, $$"""{"roles":[{"id":"{{Ids.G1}}","permissions":"8"},{"id":"{{Ids.G2}}","permissions":"{{permissions}}"}]}""");

    [Fact]
    public async Task Ur135_WithThePayloadsOfTheFake_MatchesEveryStepAndUndoesWhatItCreated()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), Ur135Rest);

        Assert.Null(run.Outcome.AbortReason);
        Assert.Equal(0, run.Outcome.CleanupFailures);
        Assert.Equal(9, run.Outcome.Gestures);
        // Eleven gestures and 6.restore.
        Assert.Equal(12, run.Fixture.Journal.Of("human").Count(e => e["outcome"]!.GetValue<string>() == "done"));
        var verdicts = run.Fixture.Verdicts();
        Assert.All(run.Plan.Steps, step =>
            Assert.True(verdicts[step.Number] is "match" or "observed", $"{step.Number}: {verdicts[step.Number]}")
        );
        Assert.Equal(6, run.Transport.Requests.Count(r => r.Step == "4.d"));

        var cleanups = run.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Path).ToList();
        Assert.Contains($"/users/@me/guilds/{Ids.G2}", cleanups);
        Assert.Contains($"/applications/{Ids.App}/commands/{BothId}", cleanups);
        Assert.Contains($"/applications/{Ids.App}/commands/{UserOnlyId}", cleanups);
        Assert.Contains($"/applications/{Ids.App}/guilds/{Ids.G2}/commands/{GuildCommandId}", cleanups);
        Assert.Contains($"/applications/{Ids.App}/guilds/{Ids.G1}/commands/{LocalId}", cleanups);
    }

    [Fact]
    public async Task Ur135_WhenTheApplicationIsNotAuthorizedInG2_StopsBeforeAnyWriteAndAnyGesture()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), (request, shard, replica) =>
            request.Step == "0.g2" ? Replies.Json(403, """{"message":"Missing Access","code":50001}""") : Ur135Rest(request, shard, replica)
        );

        Assert.Equal(0, run.Outcome.Gestures);
        Assert.Equal(["0.app", "0.g2"], run.Transport.Requests.Where(r => r.Step != "setup" && !r.IsCleanup).Select(r => r.Step));
        Assert.Empty(run.Fixture.Journal.Of("gateway.frame"));
    }

    [Fact]
    public async Task Ur135_WhenTheAdministratorGestureIsSkipped_StillAsksToRemoveItNext()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), Ur135Rest, skip: "switch Administrator on");

        var steps = run.Fixture.Journal.Of("human").Select(e => (e["step"]!.GetValue<string>(), e["outcome"]!.GetValue<string>())).ToList();
        var skipped = steps.IndexOf(("6.run", "skipped"));
        Assert.True(skipped >= 0);
        Assert.Equal(("6.restore", "done"), steps[skipped + 1]);
        Assert.Contains(run.Outcome.Said, line => line.Contains("NOW remove Administrator", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur135_WhenTheInvitationOf7IsSkipped_SendsNothingThatWouldProveTheDeparture()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), Ur135Rest, skip: "Then invite the bot into $G2");

        AssertNotSent(run, "7.b", "7.c");
        Assert.Equal("match", run.Fixture.Verdicts()["8.a"]);
    }

    [Fact]
    public async Task Ur135_WhenTheExpulsionOf8IsSkipped_SendsNothingThatWouldProveIt()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), Ur135Rest, skip: "Invite the bot into $G2 again");

        AssertNotSent(run, "8.a", "9.a");
        Assert.Equal("inconclusive", run.Fixture.Verdicts()["8.click"]);
    }

    [Fact]
    public async Task Ur135_WhenTheBotIsInvitedAgainButNotExpelled_DoesNotProveTheExpulsion()
    {
        var payloads = Ur135Payloads();
        payloads[4] = Wire.GuildCreate(Ids.G2, 152);

        var run = await PlayAsync("UR-135", payloads, Ur135Rest);

        Assert.Contains(run.Fixture.Journal.Of("human"), e =>
            e["step"]!.GetValue<string>() == "8.run" && e["outcome"]!.GetValue<string>() == "timeout"
        );
        AssertNotSent(run, "8.a", "9.a");
        Assert.Equal("inconclusive", run.Fixture.Verdicts()["8.click"]);
    }

    [Fact]
    public async Task Ur135_WhenOnlyAGuildDeleteArrivesDuring8_IsAMismatchThatNamesIt()
    {
        var payloads = Ur135Payloads();
        payloads[4] = GuildDelete(152);

        var run = await PlayAsync("UR-135", payloads, Ur135Rest);

        Assert.Equal("mismatch", run.Fixture.Verdicts()["8.run"]);
        var alternative = run.Fixture.Expectations("8.run").Single()["alternative"]!.GetValue<string>();
        Assert.StartsWith("a GUILD_DELETE without the return of the bot", alternative, StringComparison.Ordinal);
    }

    // The steps that read what a gesture changed are not sent without it.
    private static void AssertNotSent(Run run, params string[] steps)
    {
        Assert.Null(run.Outcome.AbortReason);
        var verdicts = run.Fixture.Verdicts();
        Assert.All(steps, step =>
        {
            Assert.Equal((step, "inconclusive"), (step, verdicts[step]));
            Assert.DoesNotContain(run.Transport.Requests, r => r.Step == step);
        });
    }

    [Fact]
    public async Task Ur135_EveryGestureMade_LeavesOnlyThePreparationToUndo()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), Ur135Rest);

        Assert.Equal(Preparations(run.Plan), ListedAtTheEnd(run));
    }

    [Fact]
    public async Task Ur135_EveryGestureSkipped_ListsAdministratorFirstAndWhatTheCleanupCannotUndo()
    {
        // 7.a finds Administrator still on: nothing proves that it was removed.
        var run = await PlayAsync(
            "UR-135",
            Ur135Payloads(),
            (request, shard, replica) => request.Step == "7.a" ? GuildWithEveryone("8") : Ur135Rest(request, shard, replica),
            skip: string.Empty
        );

        var listed = ListedAtTheEnd(run);
        Assert.StartsWith("Administrator OFF on @everyone of $G2", listed[0], StringComparison.Ordinal);
        Assert.Equal(Preparations(run.Plan), listed.Skip(1));

        // The bot and the two overrides were listed once asked; the cleanup of what they rest on took them off.
        var asked = run
            .Fixture.Journal.Of("by_hand")
            .Where(e => e["state"]!.GetValue<string>() == "pending")
            .Select(e => e["gesture"]!.GetValue<string>())
            .ToList();
        Assert.Contains("kick the bot from $G2 if it is still there", asked);
        Assert.Contains(asked, gesture => gesture.Contains("/probe-ur135g", StringComparison.Ordinal));
        Assert.Contains(asked, gesture => gesture.Contains("/probe-ur135c", StringComparison.Ordinal));
    }

    // Enter at 6.restore is no proof: only the roles read by 7.a take the line off.
    [Theory]
    [InlineData("8", "mismatch", true)]
    [InlineData("2147483656", "mismatch", true)]
    [InlineData("not a number", "mismatch", true)]
    [InlineData("2147483648", "match", false)]
    public async Task Ur135_AdministratorStaysListed_UnlessTheRolesOf7aProveItOff(string permissions, string verdict, bool listed)
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), (request, shard, replica) =>
            request.Step == "7.a" ? GuildWithEveryone(permissions) : Ur135Rest(request, shard, replica)
        );

        Assert.Equal(verdict, run.Fixture.Verdicts()["7.a"]);
        Assert.Contains(run.Fixture.Journal.Of("human"), e => e["step"]!.GetValue<string>() == "6.restore");
        Assert.Equal(listed, ListedAtTheEnd(run).Any(gesture => gesture.StartsWith("Administrator OFF", StringComparison.Ordinal)));
    }

    // No role to read is no proof either: @everyone missing, no roles at all, or the bot not in $G2.
    [Theory]
    [InlineData(200, """{"roles":[{"id":"100000000000000001","permissions":"0"}]}""")]
    [InlineData(200, """{"name":"a guild without roles"}""")]
    [InlineData(404, """{"message":"Unknown Guild","code":10004}""")]
    public async Task Ur135_AdministratorStaysListed_WhenEveryoneCannotBeRead(int status, string body)
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(), (request, shard, replica) =>
            request.Step == "7.a" ? Replies.Json(status, body) : Ur135Rest(request, shard, replica)
        );

        Assert.Equal("mismatch", run.Fixture.Verdicts()["7.a"]);
        Assert.Contains(ListedAtTheEnd(run), gesture => gesture.StartsWith("Administrator OFF", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ur125_ListsItsPreparation()
    {
        var run = await PlayAsync("UR-125", Ur125Payloads(), Ur125Rest);

        Assert.Equal(Preparations(run.Plan), ListedAtTheEnd(run));
        Assert.Contains(ListedAtTheEnd(run), gesture => gesture.StartsWith("leave the group DM", StringComparison.Ordinal));
    }

    private static IEnumerable<string> Preparations(ProbePlan plan) => plan.Undos.Where(u => u.Prepared).Select(u => u.Gesture);

    private static List<string> ListedAtTheEnd(Run run) =>
        [
            .. UndoList
                .Read(SummaryWriter.Parse(run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)))
                .Select(u => u.Gesture),
        ];

    // The run command passes this text to the journal, and the summary repeats it as "Costs accepted", even of a run cut short.
    [Theory]
    [InlineData("UR-125", "leave the group DM")]
    [InlineData("UR-135", "Administrator OFF on @everyone of $G2")]
    public void WhatToUndoByHand_IsInTheAcceptedCosts(string scenario, string expected)
    {
        var costs = CostAnalyzer.Analyze(ScenarioPlans.Build(ScenarioCatalog.Default.Find(scenario)!)).Describe();

        Assert.Contains("TO UNDO BY HAND", costs, StringComparison.Ordinal);
        Assert.Contains(expected, costs, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ur135_ClickWithTheResponseBitsOfTheAuthorizer_IsAMismatch()
    {
        var run = await PlayAsync("UR-135", Ur135Payloads(clickPermissions: "442368"), Ur135Rest);

        Assert.Equal("mismatch", run.Fixture.Verdicts()["8.click"]);
    }
}
