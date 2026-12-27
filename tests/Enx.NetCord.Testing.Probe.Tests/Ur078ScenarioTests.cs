using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur078ScenarioTests
{
    private const string OtherGuild = "100000000000000005";
    private const string Foreign = "600000000000000009";

    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur078GuildEmojis());

    private static async Task<ScenarioHarness> RunAsync(Action<PlanReplica>? arrange = null)
    {
        var configuration = Configuration.ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Guilds:G5", OtherGuild),
        ]);
        var replica = new PlanReplica(Scenario, configuration);
        replica.Overrides["6.a"] = Replies.Json(200, $$"""[{"id":"{{Foreign}}"}]""");
        arrange?.Invoke(replica);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);
        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);
        Assert.True(outcome.Completed, outcome.AbortReason);
        return harness;
    }

    private static List<string> CleanedEmojis(ScenarioHarness harness) =>
        [.. harness.Transport.Requests.Where(r => r.IsCleanup).Select(r => r.Path)];

    [Fact]
    public async Task RunAsync_Ur078AgainstTheHypothesis_MatchesAndDeletesWhatItCreatedOnly()
    {
        var harness = await RunAsync();

        Assert.All(harness.Verdicts().Where(v => v.Key != "10"), v => Assert.True(v.Value == "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal($"/guilds/{Ids.G1}/emojis/{Foreign}", harness.Request("6.b").Path);
        // 1.a, 1.b, 3, 4 and 5 created an emoji; the refusals created none.
        Assert.Equal(5, CleanedEmojis(harness).Count);
        Assert.All(CleanedEmojis(harness), path => Assert.StartsWith($"/guilds/{Ids.G1}/emojis/", path, StringComparison.Ordinal));
        Assert.DoesNotContain(CleanedEmojis(harness), path => path.EndsWith(Foreign, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RunAsync_Ur078_AnAcceptedRefusalIsAMismatchWhoseEmojiIsDeleted()
    {
        var harness = await RunAsync(replica => replica.Overrides["2.a"] = Replies.Json(201, """{"id":"600000000000000010"}"""));

        Assert.Equal("accepted", harness.AlternativeOf("2.a"));
        Assert.Contains($"/guilds/{Ids.G1}/emojis/600000000000000010", CleanedEmojis(harness));
    }

    [Theory]
    [InlineData("1.a", 201, """{"id":"600000000000000011","animated":false,"available":true,"user":{"id":"{bot}"}}""", "user is sent")]
    [InlineData("3", 404, """{"code":10011,"message":"Unknown Role"}""", "unknown role")]
    [InlineData("5", 201, """{"id":"600000000000000012","animated":false}""", "not recognised as animated")]
    public async Task RunAsync_Ur078_WhatThePointSupposedIsAMismatchThatNamesIt(string step, int status, string body, string label)
    {
        var harness = await RunAsync(replica =>
            replica.Overrides[step] = Replies.Json(status, body.Replace("{bot}", Ids.Bot, StringComparison.Ordinal))
        );

        Assert.Equal($"{label} (the hypothesis before the run of 2026-12-27)", harness.AlternativeOf(step));
    }

    [Fact]
    public void Plan_Ur078_DoesNotRequireG5_AndAbbreviatesTheLargeImage()
    {
        var text = PlanRenderer.Render(Scenario);

        Assert.Equal(["Guilds:G1"], Scenario.Requires);
        Assert.DoesNotMatch(@"\d{15,}", text);
        Assert.Matches(@"data:image/png;base64,<\d+ chars, sha256 [0-9a-f]{8}>", text);
        Assert.True(text.Length < 30_000, $"{text.Length} characters");
        Assert.Equal(["10"], Scenario.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));
    }

    [Fact]
    public async Task RunAsync_Ur078WithoutG5_LeavesOnlyStep6aAnd6bInconclusive()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.Equal(["10", "6.a", "6.b"], harness.Verdicts().Where(v => v.Value == "inconclusive").Select(v => v.Key).Order());
    }
}
