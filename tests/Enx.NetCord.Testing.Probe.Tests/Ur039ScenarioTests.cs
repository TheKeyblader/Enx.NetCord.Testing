using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>UR-039 end to end against a scripted server that answers as the fake does, and the raw frames it added.</summary>
public sealed class Ur039ScenarioTests
{
    private static ProbePlan Plan() => ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-039")!);

    private static async Task<(GatewayFixture Fixture, FakeRules Server)> RunAsync(IReadOnlyList<string>? steps = null)
    {
        var fixture = new GatewayFixture(plannedIdentify: 28);
        var server = new FakeRules();
        fixture.Transports.OnSocket = (_, socket) => server.Accept(socket);
        var outcome = await fixture.RunAsync(Plan(), steps: steps);
        Assert.True(outcome.Completed);
        return (fixture, server);
    }

    [Fact]
    public async Task Run_AgainstTheRulesOfTheFake_EveryStepMatches()
    {
        var (fixture, _) = await RunAsync();

        var verdicts = fixture.Verdicts();
        Assert.Equal(Plan().Steps.Count, verdicts.Count);
        Assert.Equal([], verdicts.Where(v => v.Value != "match").Select(v => $"{v.Key}: {v.Value}"));
        Assert.Equal(28, fixture.Runtime.IdentifyCount);
        Assert.DoesNotContain(FakeTokens.Bot(), fixture.Journal.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.d,1.e")]
    [InlineData("4")]
    [InlineData("7.a,7.c,7.d,7.e")]
    [InlineData("12,14,15")]
    public async Task Run_APartialRerunOfTheNewSteps_StandsOnItsOwn(string selection)
    {
        var (fixture, _) = await RunAsync(selection.Split(','));

        Assert.DoesNotContain(fixture.Verdicts(), v => v.Value is "mismatch" or "inconclusive");
    }

    [Fact]
    public async Task Run_TheBadlyTypedFields_AreSentAsTheStepsSay()
    {
        var (fixture, _) = await RunAsync(["12", "7", "15"]);

        var sent = fixture.Transports.Sockets.SelectMany(s => s.Sent).Select(t => JsonNode.Parse(t)!.AsObject()).ToList();
        Assert.Single(sent, f => f["op"]!.GetValue<int>() == 2 && f["d"]!.ToJsonString() == "1");
        var identify = sent.Where(f => f["op"]!.GetValue<int>() == 2).Select(f => f["d"]).OfType<JsonObject>().ToList();
        Assert.Single(identify, d => !d.ContainsKey("token"));
        Assert.Single(identify, d => d.ContainsKey("token") && d["token"] is null);
        Assert.Single(identify, d => d["token"] is JsonValue token && token.GetValueKind() == JsonValueKind.Number);
        Assert.Single(identify, d => d["shard"]?.ToJsonString() == "[0]");
        Assert.Single(identify, d => d["shard"]?.ToJsonString() == "[\"0\",1]");
        Assert.Single(identify, d => d["shard"]?.ToJsonString() == "[0,\"1\"]");
        Assert.Single(identify, d => d["intents"]!.ToJsonString() == "\"1\"");
        Assert.Equal(["1", "300"], identify.Where(d => d.ContainsKey("large_threshold")).Select(d => d["large_threshold"]!.ToJsonString()));
        var resumes = sent.Where(f => f["op"]!.GetValue<int>() == 6).Select(f => f["d"]!.AsObject()).ToList();
        Assert.Single(resumes, d => !d.ContainsKey("seq") && d.ContainsKey("token") && d.ContainsKey("session_id"));
        var seqs = resumes.Where(d => d.ContainsKey("seq")).Select(d => d["seq"]!.ToJsonString()).ToList();
        Assert.Contains("1.5", seqs);
        Assert.Contains("-1", seqs);
    }

    // 4.j is only worth something on a connection that still holds its session, and 4.i only after it.
    [Fact]
    public void Plan_Step4_RefusesTheWrongTokenWhileBoundThenTransfersAndResumesTheLeftSession()
    {
        var numbers = Plan().Steps.Select(s => s.Number).Where(n => n.StartsWith("4.", StringComparison.Ordinal)).ToList();

        Assert.Equal(["4.a", "4.b", "4.c", "4.f", "4.g", "4.h", "4.m", "4.j", "4.k", "4.i", "4.l"], numbers);
    }

    [Fact]
    public void Frames_AResumeWithoutSeq_DoesNotReadTheSeqOfItsConnection()
    {
        var scenario = new ScenarioBuilder();
        var never = scenario.RawGateway("A");

        var described = Frames.Resume(TokenKind.Bot, scenario.Unknown, SeqSpec.LastOf(never)).Without("seq").Describe();

        Assert.EndsWith("no seq)", described, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_ABinaryMessageThatCarriesTheToken_LeavesAsBinaryAndIsMaskedInTheJournal()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () => socket.PushClose(4002));
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "binary").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Binary(Frames.Identify())).ExpectClose(4002));
        });

        await fixture.RunAsync(plan);

        var socket = Assert.Single(fixture.Transports.Sockets);
        Assert.Contains(FakeTokens.Bot(), Assert.Single(socket.Binaries), StringComparison.Ordinal);
        Assert.DoesNotContain(FakeTokens.Bot(), fixture.Journal.Text, StringComparison.Ordinal);
        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"), f => f["dir"]!.GetValue<string>() == "out");
        Assert.True(entry["binary"]!.GetValue<bool>());
        Assert.StartsWith("<redacted:", entry["payload"]!["d"]!["token"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Equal("match", fixture.Verdicts()["1"]);
    }

    [Theory]
    [InlineData(true, "late op 9")]
    [InlineData(false, null)]
    public async Task Exchange_AFrameThatBreaksASilence_IsAMismatchThatNamesTheAlternativeItIs(bool known, string? alternative)
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.Push(known ? """{"op":9,"d":false}""" : """{"op":7,"d":null}""");
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "silence")
                .Raw(a, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Expect(Frame.Quiet(TimeSpan.FromSeconds(3)).Or("late op 9", Frame.Op(9).Where("d", Json.Is(false))))
                );
        });

        await fixture.RunAsync(plan);

        Assert.Equal("mismatch", fixture.Verdicts()["1"]);
        var entry = Assert.Single(fixture.Expectations("1"), x => x["verdict"]!.GetValue<string>() == "mismatch");
        Assert.Equal(alternative, entry["alternative"]?.GetValue<string>());
    }

    [Fact]
    public void Frames_ABinaryMessageCannotCarryWhatThePlanMustCheck()
    {
        var scenario = new ScenarioBuilder();

        Assert.Throws<ScenarioException>(() => Frames.Binary(Frames.Resume(TokenKind.Bot, scenario.Unknown, SeqSpec.Literal(1))));
        Assert.Throws<ScenarioException>(() => Frames.Binary(Frames.Heartbeat(SeqSpec.LastOf(scenario.RawGateway("A")))));
    }

    /// <summary>The rules of the fake's Gateway that the steps of UR-039 reach, over scripted sockets.</summary>
    private sealed class FakeRules
    {
        private const int MaxMessages = 16;

        private readonly object _lock = new();
        private readonly Dictionary<string, Connection> _sessions = new(StringComparer.Ordinal);
        private int _count;

        public void Accept(ScriptedRawSocket socket)
        {
            var connection = new Connection(socket);
            socket.Push(Wire.Hello());
            for (var i = 0; i < MaxMessages; i++)
            {
                var index = i;
                socket.WhenSent(index + 1, () => Receive(connection, socket.Sent[index]));
            }
        }

        private void Receive(Connection connection, string text)
        {
            lock (_lock)
            {
                if (connection.Closed)
                {
                    return;
                }

                var root = JsonNode.Parse(text)!.AsObject();
                if (root["op"] is not JsonValue op || !op.TryGetValue<int>(out var code))
                {
                    Close(connection, 4002);
                    return;
                }

                switch (code)
                {
                    case 1:
                        connection.Peer.Push(Wire.HeartbeatAck());
                        break;
                    case 2 when connection.Session is not null:
                        End(connection);
                        Close(connection, 4005);
                        break;
                    case 2 when root["d"] is JsonObject data:
                        Identify(connection, data);
                        break;
                    case 2:
                        connection.Peer.Push("""{"op":9,"d":false}""");
                        break;
                    case 6:
                        Resume(connection, root["d"]!.AsObject());
                        break;
                    default:
                        if (connection.Session is null && !connection.Dispossessed)
                        {
                            Close(connection, 4003);
                        }

                        break;
                }
            }
        }

        private void Identify(Connection connection, JsonObject d)
        {
            if (d["shard"] is { } shard && !(shard is JsonArray { Count: 2 } pair && IsInt(pair[0], 0, 0) && IsInt(pair[1], 1, 1)))
            {
                Close(connection, 4010);
            }
            else if (d["token"] is not JsonValue token || token.GetValueKind() != JsonValueKind.String)
            {
                connection.Peer.Push("""{"op":9,"d":false}""");
            }
            else if (token.GetValue<string>() != FakeTokens.Bot())
            {
                Close(connection, 4004);
            }
            else if (d["intents"] is not JsonValue intents)
            {
                Close(connection, 4013);
            }
            else if (intents.ToJsonString() is not ("1" or "\"1\""))
            {
                Close(connection, 4013);
            }
            else
            {
                var id = "s" + ++_count;
                Bind(connection, id);
                var version = connection.Peer.Opened!.Query.Contains("v=9", StringComparison.Ordinal) ? 9 : 10;
                connection.Peer.Push(
                    Wire.Dispatch("READY", 1, $$"""{"v":{{version}},"session_id":"{{id}}","guilds":[{"id":"{{Ids.G1}}"}]}""")
                );
                connection.Peer.Push(Wire.Dispatch("GUILD_CREATE", 2, $$"""{"id":"{{Ids.G1}}","large":false}"""));
            }
        }

        private void Resume(Connection connection, JsonObject d)
        {
            var id = d["session_id"]!.GetValue<string>();
            var accepted =
                d["token"]!.GetValue<string>() == FakeTokens.Bot()
                && d["seq"] is JsonValue seq
                && seq.GetValueKind() == JsonValueKind.Number
                && !seq.ToJsonString().StartsWith('-')
                && _sessions.ContainsKey(id);
            connection.Dispossessed = false;

            // A session the connection held and does not resume is left, still resumable.
            if (!accepted || connection.Session != id)
            {
                connection.Session = null;
            }

            if (!accepted)
            {
                connection.Peer.Push("""{"op":9,"d":false}""");
                return;
            }

            var previous = _sessions[id];
            if (previous != connection && previous.Session == id)
            {
                previous.Session = null;
                previous.Dispossessed = true;
            }

            Bind(connection, id);
            connection.Peer.Push(Wire.Dispatch("RESUMED", 3, "{}"));
        }

        private static bool IsInt(JsonNode? node, int min, int max) =>
            node is JsonValue value
            && value.GetValueKind() == JsonValueKind.Number
            && value.GetValue<int>() is var n
            && n >= min
            && n <= max;

        private void Bind(Connection connection, string id)
        {
            connection.Session = id;
            _sessions[id] = connection;
        }

        private void End(Connection connection)
        {
            if (connection.Session is { } id)
            {
                _sessions.Remove(id);
                connection.Session = null;
            }
        }

        private static void Close(Connection connection, int code)
        {
            connection.Closed = true;
            connection.Peer.PushClose(code);
        }

        private sealed class Connection(ScriptedRawSocket socket)
        {
            public ScriptedRawSocket Peer { get; } = socket;

            public string? Session { get; set; }

            public bool Closed { get; set; }

            public bool Dispossessed { get; set; }
        }
    }
}
