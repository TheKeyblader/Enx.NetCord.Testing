using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur092ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur092GuildUpdate());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static async Task<ScenarioHarness> RunAsync(
        CancellationToken cancellationToken,
        string[]? steps = null,
        Action<PlanReplica>? arrange = null
    )
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        arrange?.Invoke(replica);
        var harness = ScenarioHarness.Create(replica.Answer);
        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(steps), cancellationToken);
        Assert.True(outcome.Completed, outcome.AbortReason);
        return harness;
    }

    private static string?[] RestoredDescriptions(ScenarioHarness harness) =>
        [.. harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => JsonNode.Parse(r.Body!)!["description"]?.GetValue<string>())];

    [Fact]
    public void Catalog_HoldsUr092()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-092"));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_GuildWithADescription_EmptiesItThenGivesTheTextBack()
    {
        var harness = await RunAsync(TestContext.Current.CancellationToken, arrange: replica =>
            replica.Overrides["0.a"] = Replies.Json(200, $$"""{"id":"{{Ids.G1}}","description":"the former text"}""")
        );

        Assert.Equal("match", harness.Verdicts()["0.a"]);
        Assert.Equal("""{"description":"probe ur092 101500"}""", harness.Request("1").Body);
        Assert.Equal([null, "the former text"], RestoredDescriptions(harness));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_GuildWithoutADescription_StillSendsStep1AndEmptiesItAgain()
    {
        var harness = await RunAsync(TestContext.Current.CancellationToken, arrange: replica =>
            replica.Overrides["0.a"] = Replies.Json(200, $$"""{"id":"{{Ids.G1}}","description":null}""")
        );

        Assert.Equal("inconclusive", harness.Verdicts()["0.a"]);
        Assert.Equal($"/guilds/{Ids.G1}", harness.Request("1").Path);
        Assert.Null(Assert.Single(RestoredDescriptions(harness)));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(500, """{"message":"Internal Server Error"}""")]
    [InlineData(403, """{"code":50001,"message":"Missing Access"}""")]
    public async Task RunAsync_GuildNotRead_ChangesNothing(int status, string body)
    {
        var harness = await RunAsync(TestContext.Current.CancellationToken, arrange: replica =>
            replica.Overrides["0.a"] = Replies.Json(status, body)
        );

        Assert.Equal("inconclusive", harness.Verdicts()["1"]);
        Assert.Equal("0.a", Assert.Single(harness.Transport.Requests).Step);
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Step1Alone_SendsNothing()
    {
        var harness = await RunAsync(TestContext.Current.CancellationToken, ["1"]);

        Assert.Equal("inconclusive", harness.Verdicts()["1"]);
        Assert.Empty(harness.Transport.Requests);
    }

    [Theory]
    [InlineData(""","guild_id":"10" """, "Match", null)]
    [InlineData("", "Mismatch", "GUILD_UPDATE without guild_id")]
    [InlineData(""","guild_id":"11" """, "Mismatch", "guild_id differs from id")]
    public void Evaluate_GuildUpdate_TellsWhetherGuildIdIsThere(string guildId, string verdict, string? alternative)
    {
        var evaluation = Evaluate($$"""{"id":"10"{{guildId}}}""");

        Assert.Equal((verdict, alternative), (evaluation.Verdict.ToString(), evaluation.Alternative));
    }

    [Fact]
    public void Evaluate_NoGuildUpdate_NamesTheSilence()
    {
        Assert.Equal("no GUILD_UPDATE", Evaluate().Alternative);
    }

    private static GatewayEvaluation Evaluate(params string[] updates)
    {
        var expectation = Step("1").Dispatches!.Expectation;
        var frames = updates
            .Select(
                (data, i) => new CapturedFrame(0, 0, GatewayFrame.Parse(Wire.Dispatch("GUILD_UPDATE", i + 1, data)), i + 1, Dropped: false)
            )
            .ToList();
        return DispatchEvaluator.Evaluate(expectation, frames, DispatchEvaluator.ScopeIds(expectation, _ => "10"), _ => "10");
    }
}
