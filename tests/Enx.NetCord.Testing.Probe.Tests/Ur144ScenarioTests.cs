using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur144ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur144GatewayCommands());

    // A server that only opens and resumes sessions, and at most confirms the join of 7.c: what the commands answer is Discord's to
    // say. Every frame that cites an ID must still leave, with the values of the run. A silence that rests on a join never read is
    // neither sent nor judged.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunAsync_Ur144_EveryFrameThatCitesAnIdPassesTheGuard(bool joinSeen)
    {
        var fixture = new GatewayFixture();
        var replica = new PlanReplica(Scenario, fixture.Configuration);
        fixture.Transports.Client = fixture.ScriptedClient(null, Ids.G1);
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello(41250));
            socket.WhenSent(1, () =>
            {
                var op = JsonNode.Parse(socket.Sent[0])!["op"]!.GetValue<int>();
                socket.Push(Wire.Dispatch(op == 6 ? "RESUMED" : "READY", 1, """{"session_id":"raw-session","guilds":[]}"""));
            });
            if (joinSeen)
            {
                // The sixth frame of the connection of 7 is the op 4 of 7.c: IDENTIFY, 7.a, a heartbeat, 7.b, a heartbeat, 7.c.
                socket.WhenSent(6, () =>
                {
                    var frame = JsonNode.Parse(socket.Sent[5])!;
                    if (frame["op"]!.GetValue<int>() == 4)
                    {
                        var state = new JsonObject
                        {
                            ["guild_id"] = Ids.G1,
                            ["user_id"] = Ids.Bot,
                            ["channel_id"] = frame["d"]!["channel_id"]!.GetValue<string>(),
                        };
                        socket.Push(Wire.Dispatch("VOICE_STATE_UPDATE", 2, state.ToJsonString()));
                    }
                });
            }
        };
        fixture.Typed = _ => Task.FromResult<string?>("skip");
        var transport = new ScriptedTransport(replica.Answer);

        var outcome = await fixture.RunAsync(Scenario, transport: transport);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var sent = fixture
            .Transports.Sockets.SelectMany(socket => socket.Sent)
            .Select(text => JsonNode.Parse(text)!)
            .Where(frame => frame["op"]!.GetValue<int>() is 4 or 8 && frame["d"]!.AsObject().ContainsKey("guild_id"))
            .ToList();
        var guilds = sent.Select(frame => frame["d"]!["guild_id"]!.GetValue<string>()).ToHashSet();
        Assert.Equal(new HashSet<string> { Ids.G1, Ids.G2, "1" }, guilds);

        // Every step that cites an ID sent its frame, but 3.c (no configured guild is on shard 1 of 2) and, without the join, 7.d.
        var citing = Scenario
            .Steps.Where(s => s.Exchange is not null)
            .SelectMany(s => s.Exchange!.Actions.OfType<RawAction.Send>().Where(a => a.Frame is TargetingFrame).Select(_ => s.Number))
            .ToList();
        Assert.Equal(citing.Count - (joinSeen ? 1 : 2), sent.Count);
        Assert.Equal("inconclusive", fixture.Verdicts()["3.c"]);
        Assert.Equal(joinSeen, transport.Requests.Any(r => r.Step == "9.a" && !r.IsCleanup));

        // 10.d reads no join with this server: 10.f has nothing to be silent about.
        Assert.Equal("inconclusive", fixture.Verdicts()["10.f"]);
        if (!joinSeen)
        {
            Assert.Equal("inconclusive", fixture.Verdicts()["7.d"]);
            Assert.Equal("inconclusive", fixture.Verdicts()["9.a"]);
        }
    }
}
