using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// Whole runs of UR-088, UR-209, UR-210, UR-212 to UR-214 and UR-216 against a Discord that answers each step with its main expectation, with a user
/// who makes every gesture, or skips one.
/// </summary>
public sealed class PermissionContentRunTests
{
    [Theory]
    [InlineData("UR-209")]
    [InlineData("UR-210")]
    [InlineData("UR-212")]
    [InlineData("UR-213")]
    [InlineData("UR-214")]
    [InlineData("UR-088")]
    [InlineData("UR-216")]
    public async Task Run_EveryGesturePlayed_EveryRequestMatches(string id)
    {
        var run = await PlayAsync(id);

        var requests = run.Plan.Steps.Where(step => step.Trigger == StepTrigger.Rest).ToList();
        Assert.NotEmpty(requests);
        Assert.Equal([], requests.Select(step => step.Number).Where(number => run.RestVerdict(number) != "match"));
        Assert.Equal([], run.Plan.Steps.Where(step => step.Human is not null).Select(step => step.Number).Except(run.Asked));
    }

    // A skipped gesture: the guard reads that nothing changed, and nothing that rests on the gesture is sent.
    [Theory]
    [InlineData("UR-209", "A.1", "A.2", """{"permission_overwrites":[]}""", "4,1.0,1.b,1.a")]
    [InlineData("UR-209", "B.1", "B.2", """{"permission_overwrites":[]}""", "3.a,3.b")]
    [InlineData("UR-212", "7.off", "7.guard", "[]", "7.a,7.back,7.b,7.c")]
    [InlineData("UR-212", "8.a", "8.a1", """{"permission_overwrites":[]}""", "8.e")]
    public async Task Run_AGestureSkipped_WhatRestsOnItIsNotSent(
        string id,
        string skipped,
        string guard,
        string unchanged,
        string dependents
    )
    {
        var run = await PlayAsync(id, skipped, replica => replica.Overrides[guard] = Replies.Json(200, unchanged));

        Assert.Equal("inconclusive", run.Verdicts[skipped]);
        Assert.All(dependents.Split(','), step => Assert.Equal("inconclusive", run.Verdicts[step]));
        Assert.Empty(run.Sent.Intersect(dependents.Split(',')));
    }

    // Without the gesture that gives Manage Roles back, the rename is refused: nothing says the permission returned.
    [Fact]
    public async Task Run_Ur212_ManageRolesNotGivenBack_WhatNeedsItIsNotSentAndTheGestureStaysListed()
    {
        var run = await PlayAsync("UR-212", "7.on", replica => replica.Overrides["7.back"] = Refused());

        Assert.DoesNotContain("7.b", run.Sent);
        Assert.DoesNotContain("7.c", run.Sent);
        Assert.Contains(run.Listed, gesture => gesture.StartsWith("turn Manage Roles back on", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("7.off", false)]
    public async Task Run_Ur212_ManageRolesGivenBack_NothingIsLeftToTurnOn(string? skipped, bool listed)
    {
        var run = await PlayAsync("UR-212", skipped);

        Assert.Equal(listed, run.Listed.Any(gesture => gesture.StartsWith("turn Manage Roles back on", StringComparison.Ordinal)));
    }

    // The dispatch of a ban carries the ID of the banned account, not that of the operator.
    [Fact]
    public async Task Run_Ur210_TheBanOfTheOtherBot_EndsTheGesture()
    {
        var run = await PlayAsync("UR-210");

        Assert.Equal("match", run.Verdicts["5.a"]);
    }

    // Nobody was banned: the unban is not judged, and the entry to undo stays listed (Enter proves nothing anyway).
    [Fact]
    public async Task Run_Ur210_TheBanSkipped_TheUnbanIsNotJudged()
    {
        var run = await PlayAsync("UR-210", "5.a");

        Assert.Equal("inconclusive", run.Verdicts["5.a"]);
        Assert.Equal("inconclusive", run.Verdicts["5.b"]);
        Assert.Contains(run.Listed, gesture => gesture.StartsWith("unban $OtherBot", StringComparison.Ordinal));
    }

    // The role that denies CONNECT on a channel also takes from the bot the right to delete it: the cleanup takes it back first.
    [Theory]
    [InlineData("UR-210", "{channel0e}")]
    [InlineData("UR-212", "{channel0g}")]
    public async Task Run_TheRoleThatDeniesConnect_IsTakenBackBeforeItsChannelIsDeleted(string id, string closed)
    {
        var run = await PlayAsync(id);

        var cleanups = run.Requests.Where(request => request.IsCleanup).ToList();
        var takenBack = cleanups.FindIndex(request => request.Method == HttpMethod.Delete && request.Path.Contains("/members/"));
        var deleted = cleanups.FindIndex(request =>
            request.Method == HttpMethod.Delete && request.Path == "/channels/" + run.Replica.IdOf(closed)
        );
        Assert.True(takenBack >= 0 && takenBack < deleted, $"taken back at {takenBack}, its channel deleted at {deleted}");
    }

    // UR-214. The silence of step 2 rests on the gestures, on the role and the overwrite that hid the channel, and on what was done.
    [Theory]
    [InlineData("1.c1", """{"user":{"id":"1"},"roles":[]}""", "2.v,2.t")]
    [InlineData("2.o", """{"id":"1","permission_overwrites":[]}""", "2.v,2.t")]
    [InlineData("2.p", """{"items":[]}""", "2.v,2.t")]
    [InlineData("5.v", """{"channel_id":null}""", "5.v2")]
    public async Task Run_Ur214_AProofMissing_WhatRestsOnItIsNotSent(string guard, string read, string dependents)
    {
        var run = await PlayAsync("UR-214", arrange: replica => replica.Overrides[guard] = Replies.Json(200, read));

        Assert.All(dependents.Split(','), step => Assert.Equal("inconclusive", run.Verdicts[step]));
        Assert.Empty(run.Sent.Intersect(dependents.Split(',')));
    }

    // Enter proves nothing: a window opened at a gesture that was skipped judges nothing.
    [Theory]
    [InlineData("2.act", "2.v,2.t")]
    [InlineData("5.join", "5.v2")]
    public async Task Run_Ur214_AGestureSkipped_ItsSilenceIsNotJudged(string gesture, string judged)
    {
        var run = await PlayAsync("UR-214", gesture);

        Assert.All(judged.Split(','), step =>
            Assert.Equal(
                "inconclusive",
                run.Fixture.Expectations(step).Single(e => e["subject"]!.GetValue<string>() == "gateway")["verdict"]!.GetValue<string>()
            )
        );
    }

    // The bot takes its roles back before it deletes what they hide: a channel it does not see cannot be deleted.
    [Fact]
    public async Task Run_Ur214_TheRoles_AreTakenBackBeforeAnyChannelIsDeleted()
    {
        var run = await PlayAsync("UR-214");

        var cleanups = run.Requests.Where(request => request.IsCleanup && request.Method == HttpMethod.Delete).ToList();
        var takenBack = cleanups.FindLastIndex(request => request.Path.Contains("/members/"));
        var deleted = cleanups.FindIndex(request => request.Path.StartsWith("/channels/", StringComparison.Ordinal));
        Assert.Equal(3, cleanups.Count(request => request.Path.Contains("/members/")));
        Assert.True(takenBack >= 0 && takenBack < deleted, $"last role taken back at {takenBack}, first channel deleted at {deleted}");
    }

    // UR-216: a skipped gesture leaves the guard unproved, and what rests on it is not sent.
    [Theory]
    [InlineData("4.b", "4.c", "4.d,4.e")]
    [InlineData("2.off", "2.m", "2.n,2.o,2.r,2.p,2.on")]
    [InlineData("2.e", "2.f", "2.g")]
    [InlineData("2.h", "2.i", "2.j")]
    public async Task Run_Ur216_AGestureSkipped_WhatRestsOnItIsNotSent(string gesture, string guard, string dependents)
    {
        var run = await PlayAsync("UR-216", gesture, replica => replica.Overrides[guard] = Replies.Json(200, "[]"));

        Assert.All(dependents.Split(','), step => Assert.Equal("inconclusive", run.Verdicts[step]));
        Assert.Empty(run.Sent.Intersect(dependents.Split(',')));
        Assert.Empty(run.Asked.Intersect(dependents.Split(',')));
    }

    // Done, then typed skip: the read finds the change, so what undoes it is still asked.
    [Theory]
    [InlineData("4.b", "4.e")]
    [InlineData("2.off", "2.on")]
    [InlineData("2.h", "2.k")]
    public async Task Run_Ur216_AGestureDoneThenSkipped_ItsUndoIsStillAsked(string gesture, string undo)
    {
        var run = await PlayAsync("UR-216", gesture);

        Assert.Contains(undo, run.Asked);
    }

    // The role is not above the bot's: the position read then is no mark to drag it below, and 2.l judges what is left to undo.
    [Fact]
    public async Task Run_Ur216_NotAbove_TheDragBackIsNotAskedAndTheReadAfterItJudges()
    {
        var run = await PlayAsync("UR-216", arrange: replica => replica.Rewrites["2.i"] = replica.Rewrites["2.l"] = Upside);

        Assert.DoesNotContain("2.k", run.Asked);
        Assert.Equal("mismatch", run.RestVerdict("2.i"));
        Assert.Equal("mismatch", run.RestVerdict("2.l"));
        Assert.Contains(run.Listed, gesture => gesture.StartsWith("drag the role probe-ur216-above", StringComparison.Ordinal));

        static void Upside(JsonNode roles)
        {
            foreach (var role in roles.AsArray())
            {
                role!["position"] = 11 - role["position"]!.GetValue<int>();
            }
        }
    }

    // UR-088: a designation of $G1 is not replaced unless it was read; an unset one is not a failed read.
    [Theory]
    [InlineData("8.a", "8.c")]
    [InlineData("8.f", "8.h")]
    public async Task Run_Ur088_ASettingNotRead_IsNotReplaced(string read, string replace)
    {
        var run = await PlayAsync("UR-088", arrange: replica => replica.Overrides[read] = Refused());

        Assert.Equal("inconclusive", run.Verdicts[replace]);
        Assert.DoesNotContain(replace, run.Sent);
    }

    [Theory]
    [InlineData("8.a", "system_channel_id", "8.c")]
    [InlineData("8.f", "afk_channel_id", "8.h")]
    public async Task Run_Ur088_AnUnsetSetting_DoesNotHoldItsReplacement(string read, string setting, string replace)
    {
        var run = await PlayAsync("UR-088", arrange: replica =>
            replica.Overrides[read] = Replies.Json(200, $$$"""{"id":"{{{Ids.G1}}}","{{{setting}}}":null}""")
        );

        Assert.Contains(replace, run.Sent);
    }

    // UR-088: the AFK channel is deleted to disconnect you only once you are in it.
    [Fact]
    public async Task Run_Ur088_TheJoinSkipped_TheAfkChannelIsNotJudged()
    {
        var run = await PlayAsync("UR-088", "8.j");

        Assert.DoesNotContain("8.k", run.Sent);
    }

    // Codes too short for the registry, and a vanity code: the run goes on, and neither is written or summed up.
    [Fact]
    public async Task Run_Ur088_ShortCodesAndAVanityCode_AreNeverWritten()
    {
        var run = await PlayAsync("UR-088", arrange: replica =>
        {
            replica.SecretValue = "abc1234";
            replica.Overrides["4.a"] = Replies.Json(
                200,
                """{"code":"abc1234","uses":0,"guild":{"id":"1","vanity_url_code":"my-server"}}"""
            );
            replica.Overrides["8.a"] = Replies.Json(200, $$"""{"id":"{{Ids.G1}}","system_channel_id":"1","vanity_url_code":"my-server"}""");
        });

        Assert.Contains(run.Requests, request => request.Path == "/invites/abc1234");
        var summary = SummaryWriter.Build(run.Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.All([run.Fixture.Journal.Text, summary], written =>
        {
            Assert.DoesNotContain("abc1234", written, StringComparison.Ordinal);
            Assert.DoesNotContain("my-server", written, StringComparison.Ordinal);
        });
        Assert.Contains(PathMasks.Invite, run.Fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Contains(PathMasks.VanityCode, run.Fixture.Journal.Text, StringComparison.Ordinal);
    }

    // UR-216: the list of step 3 is judged only once the bot is read to have View Audit Log.
    [Fact]
    public async Task Run_Ur216_ViewAuditLogNotRead_TheListIsNotJudged()
    {
        var run = await PlayAsync("UR-216", arrange: replica => replica.Overrides["3.c2"] = Replies.Json(200, "[]"));

        Assert.Equal("inconclusive", run.Verdicts["3.d"]);
        Assert.DoesNotContain("3.d", run.Sent);
    }

    // UR-214: a refusal of the voice state is named, and proves no join.
    [Fact]
    public async Task Run_Ur214_TheVoiceStateRefused_WhatCameWhileJoiningIsNotJudged()
    {
        var run = await PlayAsync("UR-214", arrange: replica => replica.Overrides["5.v"] = Refused());

        Assert.DoesNotContain("5.v2", run.Sent);
    }

    private static ProbeRestResponse Refused() => Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""");

    private static async Task<Run> PlayAsync(string id, string? skipped = null, Action<PlanReplica>? arrange = null)
    {
        var plan = ScenarioPlans.Build(ScenarioCatalog.Default.Find(id)!);
        var fixture = new GatewayFixture(configuration: Ids.ConfigurationWithOtherBot());
        var replica = new PlanReplica(plan, fixture.Configuration);
        if (id == "UR-210")
        {
            // The account the guard reads is the configured one, which the AboutAccount gesture then waits for.
            replica.Overrides["5.0"] = Replies.Json(200, $$$"""{"user":{"id":"{{{Ids.OtherBot}}}"}}""");
        }

        arrange?.Invoke(replica);

        var connections = new List<ScriptedWebSocketConnection>();
        fixture.Transports.Client = fixture.ScriptedClient((connection, _) => connections.Add(connection), Ids.G1);
        fixture.Transports.OnSocket = (_, socket) => RawServer(socket);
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

            var number = fixture.Runtime.CurrentStep!;
            asked.Add(number);
            var completion = plan.Steps.Single(step => step.Number == number).Human!.Completion;
            if (number == skipped)
            {
                lines.Writer.TryWrite("skip");
            }
            else if (completion is EventCompletion wanted)
            {
                connections[0].Push(Wire.Dispatch(wanted.Matcher.Name, sequence++, Gesture(wanted, replica).ToJsonString()));
            }
            else if (completion is InteractionCompletion used)
            {
                connections[0].Push(Wire.Dispatch("INTERACTION_CREATE", sequence++, Interaction(used, replica).ToJsonString()));
            }
            else
            {
                lines.Writer.TryWrite(string.Empty);
            }
        };

        var transport = new ScriptedTransport(request =>
        {
            var response = replica.Answer(request);
            if (id == "UR-210" && request.Step == "5.0" && !request.IsCleanup)
            {
                replica.Know("{banned}", Ids.OtherBot);
            }

            return response;
        });
        var running = fixture.Runner(transport: transport).RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);
        Assert.True(outcome.Completed, outcome.AbortReason);

        return new Run(plan, replica, fixture, transport.Requests, asked);
    }

    // The use of a slash command of the run by the operator.
    private static JsonObject Interaction(InteractionCompletion wanted, PlanReplica replica) =>
        new()
        {
            ["id"] = "800000000000000001",
            ["token"] = "replica-interaction-token",
            ["type"] = (int)wanted.Kind,
            ["application_id"] = Ids.App,
            ["guild_id"] = Ids.G1,
            ["channel_id"] = replica.Resolve(wanted.Channel!),
            ["data"] = new JsonObject { ["id"] = replica.Resolve(wanted.CommandRef!) },
            ["member"] = new JsonObject { ["user"] = new JsonObject { ["id"] = Ids.Operator } },
        };

    // The dispatch a gesture waits for, built from its own conditions.
    private static JsonObject Gesture(EventCompletion completion, PlanReplica replica)
    {
        var data = new JsonObject { ["guild_id"] = Ids.G1 };
        foreach (var condition in completion.Matcher.Conditions)
        {
            var names = condition.Path.Split('.');
            var parent = data;
            foreach (var name in names[..^1])
            {
                parent = (JsonObject)(parent[name] ??= new JsonObject());
            }

            parent[names[^1]] = Value(condition.Value, replica);
        }

        if (completion.Matcher.Name == "INTERACTION_CREATE")
        {
            data["id"] = "800000000000000001";
            data["token"] = "replica-interaction-token";
            data["type"] = 2;
        }
        else if (completion.Matcher.Name == "MESSAGE_CREATE")
        {
            data["id"] = "800000000000000002";
        }

        return data;
    }

    private static JsonNode? Value(JsonExpectation expected, PlanReplica replica) =>
        expected switch
        {
            JsonExpectation.IsReference reference => replica.Resolve(reference.Reference),
            JsonExpectation.Text text => text.Value,
            JsonExpectation.Item item => new JsonArray(
                new JsonObject { ["id"] = replica.Resolve(item.Id), [item.Path] = Value(item.Value, replica) }
            ),
            JsonExpectation.PermissionBits bits => (bits.Held ? bits.Permissions : 0).ToString(
                System.Globalization.CultureInfo.InvariantCulture
            ),
            JsonExpectation.Against against => long.Parse(
                replica.Resolve(against.Bound),
                System.Globalization.CultureInfo.InvariantCulture
            ),
            _ => throw new NotSupportedException($"No gesture holds {expected}."),
        };

    // A READY, then an acknowledgement of each heartbeat: the voice states are Discord's to say.
    private static void RawServer(ScriptedRawSocket socket)
    {
        socket.Push(Wire.Hello(41250));
        socket.WhenSent(1, () => socket.Push(Wire.Dispatch("READY", 1, """{"session_id":"raw-session","guilds":[]}""")));
        for (var count = 2; count <= 30; count++)
        {
            var index = count - 1;
            socket.WhenSent(count, () =>
            {
                if (JsonNode.Parse(socket.Sent[index])!["op"]!.GetValue<int>() == 1)
                {
                    socket.Push(Wire.HeartbeatAck());
                }
            });
        }
    }

    private sealed record Run(
        ProbePlan Plan,
        PlanReplica Replica,
        GatewayFixture Fixture,
        IReadOnlyList<ProbeRestRequest> Requests,
        IReadOnlyList<string> Asked
    )
    {
        public IReadOnlyDictionary<string, string> Verdicts { get; } = Fixture.Verdicts();

        public IEnumerable<string> Sent => Requests.Where(request => !request.IsCleanup).Select(request => request.Step);

        public IReadOnlyList<string> Listed =>
            [
                .. Enx
                    .NetCord.Testing.Probe.Journal.UndoList.Read(
                        Enx.NetCord.Testing.Probe.Journal.SummaryWriter.Parse(
                            Fixture.Journal.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        )
                    )
                    .Select(undo => undo.Gesture),
            ];

        public string RestVerdict(string step) =>
            Fixture
                .Expectations(step)
                .SingleOrDefault(entry => entry["subject"]!.GetValue<string>() == "rest")
                ?["verdict"]?.GetValue<string>()
            ?? "not sent";
    }
}
