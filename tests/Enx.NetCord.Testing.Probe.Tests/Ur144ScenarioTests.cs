using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur144ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur144GatewayCommands());

    // A server that only opens and resumes sessions: what the commands answer is Discord's to say. Every frame that cites an ID must
    // still leave, with the values of the run.
    [Fact]
    public async Task RunAsync_Ur144_EveryFrameThatCitesAnIdPassesTheGuard()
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

        // Every step that cites an ID sent its frame, but 3.c: no configured guild is on shard 1 of 2.
        var citing = Scenario
            .Steps.Where(s => s.Exchange is not null)
            .SelectMany(s => s.Exchange!.Actions.OfType<RawAction.Send>().Where(a => a.Frame is TargetingFrame).Select(_ => s.Number))
            .ToList();
        Assert.Equal(citing.Count - 1, sent.Count);
        Assert.Equal("inconclusive", fixture.Verdicts()["3.c"]);
    }
}
