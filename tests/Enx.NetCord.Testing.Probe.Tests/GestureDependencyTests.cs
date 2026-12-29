using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// A gesture that is skipped leaves the steps that rest on it inconclusive (UR-145, UR-150): their expectations and alternatives
/// would otherwise name a behaviour of Discord that the run never provoked.
/// </summary>
public sealed class GestureDependencyTests
{
    private const string RawSession = "raw-session";

    private static readonly ProbePlan Voice = ScenarioPlans.Build(new Ur145VoiceByMemberPatch());
    private static readonly ProbePlan Presences = ScenarioPlans.Build(new Ur150Presences());
    private static readonly ProbePlan Commands = ScenarioPlans.Build(new Ur144GatewayCommands());

    [Fact]
    public async Task Run_Ur145_EveryGesturePlayed_EveryStepIsJudged()
    {
        var run = await RunAsync(Voice);

        AssertEveryRequestMatches(Voice, run);
        Assert.All(Voice.Steps.Where(s => s.Trigger != StepTrigger.NotAutomated && s.Dispatches is not null), s =>
            Assert.NotEqual("inconclusive", run.Verdicts[s.Number])
        );
    }

    [Theory]
    [InlineData("2.a", "2.b,2.c,3,4.a,4.b,5.a,5.b,152.2b", false)]
    [InlineData("152.2a", "152.2b", true)]
    public async Task Run_Ur145_AGestureSkipped_WhatRestsOnItIsInconclusive(string skipped, string dependents, bool muteSent)
    {
        var run = await RunAsync(Voice, skipped);

        AssertInconclusive(run, dependents);
        Assert.Contains("5.c", run.Asked);
        Assert.Equal(muteSent, LiftsTheMute(run));
    }

    [Fact]
    public async Task Run_Ur145_TheMuteAnsweredWithoutTheMember_IsStillLifted()
    {
        var run = await RunAsync(Voice, replica =>
        {
            replica.Overrides["2.b"] = Replies.Json(200, "{}");
            replica.Overrides["2.c"] = NotMuted();
        });

        Assert.True(LiftsTheMute(run));
        Assert.Equal("mismatch", run.Verdicts["2.c"]);
        AssertInconclusive(run, "152.2b");
    }

    // Step 3 only expects an absence besides the move: a frame nobody can read may be the dispatch that must not come.
    [Theory]
    [InlineData(false, "match")]
    [InlineData(true, "inconclusive")]
    public async Task Run_Ur145_AnUnreadableFrameInAWindowWithANever_ProvesNoAbsence(bool unreadable, string verdict)
    {
        var moveTo = string.Empty;

        var run = await RunAsync(
            Voice,
            _ => { },
            answered: (request, response, push) =>
            {
                if (request.Step == "0.c" && !request.IsCleanup)
                {
                    moveTo = response.Json!["id"]!.GetValue<string>();
                }
                else if (request.Step == "3" && !request.IsCleanup)
                {
                    if (unreadable)
                    {
                        push("""{"op":0,"t":"UNKNOWN","s":900,"d":{"a":1,"a":2}}""");
                    }

                    var moved = new JsonObject
                    {
                        ["guild_id"] = Ids.G1,
                        ["user_id"] = Ids.Second,
                        ["channel_id"] = moveTo,
                    };
                    push(Wire.Dispatch("VOICE_STATE_UPDATE", 901, moved.ToJsonString()));
                }
            }
        );

        var window = run.Fixture.Expectations("3").Single(e => e["subject"]!.GetValue<string>() == "gateway");
        Assert.Equal(verdict, window["verdict"]!.GetValue<string>());
        var summary = SummaryWriter.Build(run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(unreadable, summary.Contains("## Unreadable frames", StringComparison.Ordinal));
        Assert.Equal(unreadable, summary.Contains("- **3**: ×1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_Ur145_TheMuteRefused_TheReturnIsInconclusive()
    {
        var run = await RunAsync(Voice, replica =>
        {
            replica.Overrides["2.b"] = Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""");
            replica.Overrides["2.c"] = NotMuted();
        });

        Assert.Equal("mismatch", run.Verdicts["2.b"]);
        AssertInconclusive(run, "152.2b");
    }

    [Fact]
    public async Task Run_Ur145_SecondOutOfVoiceAtTheRestore_IsNamed()
    {
        var outOfVoice = Replies.Json(400, """{"code":40032,"message":"Target user is not connected to voice."}""");

        var run = await RunAsync(Voice, replica =>
        {
            replica.Overrides["5.a"] = outOfVoice;
            replica.Overrides["5.b"] = outOfVoice;
        });

        Assert.All(new[] { "5.a", "5.b" }, step =>
            Assert.Equal(
                "$Second is out of voice",
                run.Fixture.Expectations(step).Single(e => e["subject"]!.GetValue<string>() == "rest")["alternative"]!.GetValue<string>()
            )
        );
    }

    [Fact]
    public async Task Run_Ur150_EveryGesturePlayed_EveryStepIsJudged()
    {
        var run = await RunAsync(Presences);

        AssertEveryRequestMatches(Presences, run);
        Assert.All(Presences.Steps.Where(s => s.Trigger != StepTrigger.NotAutomated && s.Dispatches is not null), s =>
            Assert.NotEqual("inconclusive", run.Verdicts[s.Number])
        );
    }

    [Theory]
    [InlineData("1.c", "2.a")]
    [InlineData("2.b", "2.c")]
    [InlineData("4.a", "4.b")]
    [InlineData("151.w", "151.3,151.3b,151.1,151.2b")]
    [InlineData("151.3", "151.3b")]
    [InlineData("151.1", "151.2b")]
    public async Task Run_Ur150_AGestureSkipped_WhatRestsOnItIsInconclusive(string skipped, string dependents)
    {
        var run = await RunAsync(Presences, skipped);

        AssertInconclusive(run, dependents);
        Assert.Contains("151.1", run.Asked);
    }

    // The silence of UR-144 (12) means nothing unless 12.w showed that a PRESENCE_UPDATE is received: without that gesture, its
    // connection is not even opened.
    [Theory]
    [InlineData(null, 1)]
    [InlineData("12.w", 0)]
    public async Task Run_Ur144_TheSilenceOfTheOwnPresence_RestsOnItsWitness(string? skipped, int connections)
    {
        var run = await RunAsync(Commands, skipped);

        // GUILDS | GUILD_PRESENCES: the IDENTIFY of step 12 alone.
        var opened = run.Fixture.Transports.Sockets.Count(socket =>
            socket.Sent.Any(text => JsonNode.Parse(text) is { } frame && frame["d"] is JsonObject d && d["intents"]?.ToString() == "257")
        );
        Assert.Equal(connections, opened);
        if (skipped is not null)
        {
            Assert.Equal("inconclusive", run.Verdicts["12"]);
        }
    }

    // The departure of 151.3 is undone by the return of 151.1, which gives back neither the roles nor the nickname; the custom
    // status and the preparation have no undoing step.
    [Theory]
    [InlineData(null, false)]
    [InlineData("151.1", true)]
    [InlineData("151.3", false)]
    public async Task Run_Ur150_ListsWhatIsLeftToUndo(string? skipped, bool departed)
    {
        var run = await RunAsync(Presences, skipped);

        var listed = Listed(run);
        Assert.Equal(departed, listed[0].StartsWith("$Second may be out of $G1", StringComparison.Ordinal));
        Assert.Contains("give $Second its roles and nickname back in $G1 (lost if it left at 151.3)", listed);
        Assert.Contains("remove the custom status probe of $Second", listed);
        Assert.Contains(listed, gesture => gesture.StartsWith("set back the status you want", StringComparison.Ordinal));
        Assert.Contains("revoke the invite link to $G1 if it should not stay", listed);
        Assert.Equal(departed ? 5 : 4, listed.Count);
    }

    // The sticker is off the list only once Discord says it does not exist, which needs the ID the upload gave.
    [Theory]
    [InlineData(null, false)]
    [InlineData("7.a", true)]
    [InlineData("7.d", false)]
    public async Task Run_Ur081_ListsTheStickerUntilItsDeletionIsRead(string? skipped, bool listed)
    {
        var run = await RunAsync(ScenarioPlans.Build(new Ur081ExpressionEvents()), skipped);

        Assert.Equal(listed, Listed(run).Any(gesture => gesture.Contains("sticker probe-ur081", StringComparison.Ordinal)));
    }

    private static List<string> Listed(Run run) =>
        [
            .. UndoList
                .Read(SummaryWriter.Parse(run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)))
                .Select(u => u.Gesture),
        ];

    // The captures the steps depend on take configured IDs: the summary keeps naming them by their configured alias.
    [Theory]
    [InlineData("UR-145", "{joinedIn},{muted},{leftIn},{movedIn}")]
    [InlineData("UR-150", "{offlineIn},{onlineIn},{voiceIn},{dndIn},{leftIn},{rejoinedIn}")]
    public async Task Run_ACaptureOfAConfiguredId_LeavesTheConfiguredAliasInTheSummary(string scenario, string captures)
    {
        var plan = scenario == Voice.Id ? Voice : Presences;
        var run = await RunAsync(plan, replica =>
        {
            if (plan == Voice)
            {
                replica.Overrides["2.c"] = Replies.Json(200, $$$"""{"user":{"id":"{{{Ids.Second}}}"},"mute":true}""");
            }
        });
        var labels = captures.Split(',');
        var configured = run.Fixture.Journal.Of("resource").Where(r => r["id"]!.GetValue<string>() is Ids.G1 or Ids.Second);
        Assert.Equal(labels.Order(), configured.Select(r => r["alias"]!.GetValue<string>()).Order());
        var observation = new JsonObject
        {
            ["kind"] = "observation",
            ["step"] = "0.a",
            ["name"] = "ids",
            ["value"] = $"{Ids.G1} {Ids.Second}",
        };

        var summary = SummaryWriter.Build([
            .. run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries),
            observation.ToJsonString(),
        ]);

        Assert.Contains("$G1 $Second", summary, StringComparison.Ordinal);
        Assert.All(labels, label => Assert.DoesNotContain(label, summary, StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_NeedsIsShown()
    {
        Assert.Contains("sent only with a value for {dndIn}, {rejoinedIn}", PlanRenderer.Render(Presences), StringComparison.Ordinal);
    }

    // A step left to the user has nothing for the runner to hold back.
    [Fact]
    public void Builder_NeedsOnAStepLeftToTheUser_IsAPlanError()
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                s.Step("1", "create").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").Capture("id", out var id);
                s.Step("2", "by hand").NotAutomated("no route does it").Needs(id);
            })
        );

        Assert.Contains("Needs holds back a single Rest request", error.Message, StringComparison.Ordinal);
    }

    private static Rest.ProbeRestResponse NotMuted() => Replies.Json(200, """{"mute":false}""");

    private static bool LiftsTheMute(Run run) =>
        run.Requests.Any(r => r.IsCleanup && r.Body is { } body && body.Contains("\"mute\"", StringComparison.Ordinal));

    // The REST verdict alone: the script plays the gestures, not what Discord dispatches after a request of the bot.
    private static void AssertEveryRequestMatches(ProbePlan plan, Run run) =>
        Assert.All(plan.Steps.Where(s => s.Trigger == StepTrigger.Rest), s =>
            Assert.Equal(
                "match",
                run.Fixture.Expectations(s.Number).Single(e => e["subject"]!.GetValue<string>() == "rest")["verdict"]!.GetValue<string>()
            )
        );

    private static void AssertInconclusive(Run run, string steps)
    {
        Assert.All(steps.Split(','), step => Assert.Equal("inconclusive", run.Verdicts[step]));
        var sent = run.Requests.Where(r => !r.IsCleanup).Select(r => r.Step);
        Assert.Empty(sent.Intersect(steps.Split(',')));
    }

    private static Task<Run> RunAsync(ProbePlan plan, string? skipped = null) => RunAsync(plan, _ => { }, skipped);

    // Plays the run with a user who makes every gesture, but types "skip" at the step named.
    private static async Task<Run> RunAsync(
        ProbePlan plan,
        Action<PlanReplica> arrange,
        string? skipped = null,
        Action<Rest.ProbeRestRequest, Rest.ProbeRestResponse, Action<string>>? answered = null
    )
    {
        var fixture = new GatewayFixture();
        var replica = new PlanReplica(plan, fixture.Configuration);
        arrange(replica);
        var voiceChannel = string.Empty;
        var secondVoiceChannel = string.Empty;
        var connections = new List<ScriptedWebSocketConnection>();
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => connections.Add(connection), Ids.G1);
        fixture.Transports.OnSocket = (_, socket) => RawServer(socket, () => voiceChannel);
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var asked = new List<string>();
        var sequence = 100;
        fixture.Say = text =>
        {
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            var step = fixture.Runtime.CurrentStep!;
            asked.Add(step);
            if (step == skipped)
            {
                lines.Writer.TryWrite("skip");
                return;
            }

            // The first connection is the one of the bot: every gesture is read on it.
            // The moderator of UR-152 (case 1) moves the bot to the second voice channel of the run.
            foreach (var (type, data) in Gesture(plan.Id, step, step is "152.1b" or "11.a" ? secondVoiceChannel : voiceChannel))
            {
                data["guild_id"] = Ids.G1;
                connections[0].Push(Wire.Dispatch(type, sequence++, data.ToJsonString()));
            }
        };

        // The join of a voice channel is waited for in the channel the run created first.
        var created = plan
            .Steps.Where(s =>
                s.Trigger == StepTrigger.Rest && s.Title.StartsWith("create the temporary voice channel", StringComparison.Ordinal)
            )
            .Select(s => s.Number)
            .ToList();
        var transport = new ScriptedTransport(request =>
        {
            var response = replica.Answer(request);
            var order = request.IsCleanup ? -1 : created.IndexOf(request.Step);
            if (order == 0)
            {
                voiceChannel = response.Json!["id"]!.GetValue<string>();
            }
            else if (order == 1)
            {
                secondVoiceChannel = response.Json!["id"]!.GetValue<string>();
            }

            answered?.Invoke(request, response, text => connections[0].Push(text));
            return response;
        });
        var running = fixture.Runner(transport: transport).RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);
        Assert.True(outcome.Completed, outcome.AbortReason);

        return new Run(fixture, fixture.Verdicts(), transport.Requests, asked);
    }

    // What the raw connections of UR-152 (case 1) and UR-150 (step 3) get back: a READY, then the answer to the command.
    private static void RawServer(ScriptedRawSocket socket, Func<string> voiceChannel)
    {
        socket.Push(Wire.Hello(41250));
        socket.WhenSent(1, () => socket.Push(Wire.Dispatch("READY", 1, $$"""{"session_id":"{{RawSession}}","guilds":[]}""")));
        socket.WhenSent(2, () =>
        {
            var sent = JsonNode.Parse(socket.Sent[1])!;
            var (type, data) =
                sent["op"]!.GetValue<int>() == 4
                    ? (
                        "VOICE_STATE_UPDATE",
                        new JsonObject
                        {
                            ["guild_id"] = Ids.G1,
                            ["user_id"] = Ids.Bot,
                            ["channel_id"] = voiceChannel(),
                            ["session_id"] = RawSession,
                        }
                    )
                    : (
                        "GUILD_MEMBERS_CHUNK",
                        new JsonObject
                        {
                            ["guild_id"] = Ids.G1,
                            ["members"] = new JsonArray(),
                            ["presences"] = new JsonArray(
                                new JsonObject
                                {
                                    ["user"] = new JsonObject { ["id"] = Ids.Second },
                                    ["status"] = "online",
                                    ["activities"] = new JsonArray(),
                                    ["client_status"] = new JsonObject(),
                                }
                            ),
                        }
                    );
            socket.Push(Wire.Dispatch(type, 2, data.ToJsonString()));
        });
    }

    private static IEnumerable<(string Type, JsonObject Data)> Gesture(string scenario, string step, string voiceChannel)
    {
        (string, JsonObject) OfTheBot(string? channel) =>
            (
                "VOICE_STATE_UPDATE",
                new JsonObject
                {
                    ["user_id"] = Ids.Bot,
                    ["channel_id"] = channel,
                    ["session_id"] = RawSession,
                }
            );
        (string, JsonObject) InVoice(string? channel, bool mute = false) =>
            (
                "VOICE_STATE_UPDATE",
                new JsonObject
                {
                    ["user_id"] = Ids.Second,
                    ["channel_id"] = channel,
                    ["mute"] = mute,
                }
            );
        (string, JsonObject) Presence(string status, bool activity = false) =>
            (
                "PRESENCE_UPDATE",
                new JsonObject
                {
                    ["user"] = new JsonObject { ["id"] = Ids.Second },
                    ["status"] = status,
                    ["activities"] = activity ? new JsonArray(new JsonObject { ["type"] = 4 }) : new JsonArray(),
                    ["client_status"] = new JsonObject(),
                }
            );
        (string, JsonObject) Member(string type) => (type, new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Second } });
        (string, JsonObject) Stickers(JsonArray stickers) => ("GUILD_STICKERS_UPDATE", new JsonObject { ["stickers"] = stickers });

        return (scenario, step) switch
        {
            ("UR-144", "11.a") => [InVoice(voiceChannel)],
            ("UR-144", "12.w") => [Presence("dnd")],
            ("UR-145", "2.a" or "5.c") => [InVoice(voiceChannel)],
            // UR-152, case 1: the facts are about the bot.
            ("UR-145", "152.1b") => [OfTheBot(voiceChannel)],
            ("UR-145", "152.1c") => [OfTheBot(null)],
            ("UR-145", "152.2a") => [InVoice(null, mute: true)],
            ("UR-145", "152.2b") => [InVoice(voiceChannel, mute: true)],
            ("UR-150", "1.a" or "2.b") => [Presence("online")],
            ("UR-150", "1.b") => [Presence("online", activity: true)],
            ("UR-150", "1.c") => [Presence("offline")],
            ("UR-150", "4.a") => [InVoice(voiceChannel)],
            ("UR-150", "4.d") => [InVoice(null)],
            ("UR-150", "151.w") => [Presence("dnd")],
            ("UR-150", "151.3") => [Member("GUILD_MEMBER_REMOVE")],
            ("UR-150", "151.1") => [Member("GUILD_MEMBER_ADD")],
            ("UR-081", "7.a") => [Stickers(new JsonArray(new JsonObject { ["id"] = "1900000000000000001" }))],
            ("UR-081", "7.d") => [Stickers([])],
            _ => throw new NotSupportedException($"No gesture is written for step {step} of {scenario}."),
        };
    }

    private sealed record Run(
        GatewayFixture Fixture,
        IReadOnlyDictionary<string, string> Verdicts,
        IReadOnlyList<Enx.NetCord.Testing.Probe.Rest.ProbeRestRequest> Requests,
        IReadOnlyList<string> Asked
    );
}
