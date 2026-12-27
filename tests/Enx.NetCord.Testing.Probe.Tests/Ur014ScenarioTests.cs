using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur014ScenarioTests
{
    private const string Message = "600000000000000001";
    private const string Crowded = "600000000000000002";
    private const string Hearts = "600000000000000003";

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    private static ProbeRestResponse Conforming(ProbeRestRequest request)
    {
        if (request.Method == HttpMethod.Delete && request.IsCleanup)
        {
            return Replies.Json(200, "{}");
        }

        return request.Step switch
        {
            "setup" => Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}","type":0}"""),
            "0.a" => Replies.Json(200, $$"""{"id":"{{Message}}"}"""),
            "0.b" => Replies.Json(200, $$"""{"id":"{{Crowded}}"}"""),
            "0.c" => Replies.Json(200, $$"""{"id":"{{Hearts}}"}"""),
            "1.a" or "1.b" or "1.c" => Error(404, 10014, "Unknown Emoji"),
            "2" => Replies.Json(200, "[]"),
            "4.u" => Error(400, 30010, "Maximum number of reactions reached (20)"),
            "5" => Replies.Json(
                400,
                """{"code":50035,"message":"Invalid Form Body","errors":{"type":{"_errors":[{"code":"BASE_TYPE_CHOICES","message":"Value must be one of (0, 1)."}]}}}"""
            ),
            "6.d" => Replies.Json(200, """{"reactions":[{"count":1},{"count":1}]}"""),
            "7" or "8.b" => Error(404, 10003, "Unknown Channel"),
            "8.a" => Error(404, 10014, "Unknown Emoji"),
            _ => Replies.Empty(204),
        };
    }

    [Fact]
    public async Task RunAsync_Ur014AgainstAConformingDiscord_EveryStepMatchesAndOnlyTheChannelIsDeleted()
    {
        var harness = ScenarioHarness.Create(Conforming);
        var plan = ScenarioPlans.Build(new Ur014Reactions());

        var outcome = await harness.Runner.RunAsync(plan, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.Equal(plan.Steps.Count, verdicts.Count);
        Assert.All(verdicts, v => Assert.True(v.Value is "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal(["{channel}"], harness.Journal.Of("cleanup").Select(c => c["resource"]!.GetValue<string>()));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains(Ids.CH1, StringComparison.Ordinal));
    }

    [Fact]
    public void Plan_Ur014_PutsTwentyOneDistinctEmojiThenTheFirstAgain()
    {
        var plan = ScenarioPlans.Build(new Ur014Reactions());

        var paths = plan
            .Steps.Where(s => s.Number.StartsWith("4.", StringComparison.Ordinal) && s.Number != "4.v")
            .Select(s => s.Request!.Route.Render())
            .ToList();
        var repeat = plan.Steps.Single(s => s.Number == "4.v").Request!.Route.Render();

        Assert.Equal(21, paths.Count);
        Assert.Equal(21, paths.Distinct().Count());
        Assert.Equal(paths[0], repeat);
        Assert.Equal(204, plan.Steps.Single(s => s.Number == "4.t").Expectation!.Status);
        var twentyFirst = plan.Steps.Single(s => s.Number == "4.u").Expectation!;
        Assert.Equal((400, 30010), (twentyFirst.Status, twentyFirst.ErrorCode));
    }

    [Fact]
    public async Task RunAsync_Ur014_SendsTheEmojiPercentEncodedAndTheCustomEmojiWithTheUnknownId()
    {
        var harness = ScenarioHarness.Create(Conforming);

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur014Reactions()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Message}/reactions/%F0%9F%91%8D/@me", harness.Request("1.a").Path);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Message}/reactions/%F0%9F%91%8D/{Ids.Operator}", harness.Request("1.b").Path);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Message}/reactions/wave:1/@me", harness.Request("3").Path);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Crowded}/reactions/%F0%9F%8E%B5/@me", harness.Request("4.u").Path);
        Assert.Equal([new KeyValuePair<string, string>("type", "2")], harness.Request("5").Query);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Message}/reactions/%C3%A9/@me", harness.Request("6.a").Path);
        Assert.EndsWith("/reactions/%E2%9D%A4/@me", harness.Request("6.b").Path, StringComparison.Ordinal);
        Assert.EndsWith("/reactions/%E2%9D%A4%EF%B8%8F/@me", harness.Request("6.c").Path, StringComparison.Ordinal);
        Assert.Equal("/channels/1/messages/" + Message + "/reactions/x/@me", harness.Request("7").Path);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/1/reactions/x/@me", harness.Request("8.a").Path);
        Assert.Equal("/channels/1/messages/abc/reactions/%F0%9F%91%8D/@me", harness.Request("8.b").Path);
    }

    [Fact]
    public async Task RunAsync_Ur014_WhenTheVariationSelectorIsIgnored_6dIsAMismatchThatNamesTheAlternative()
    {
        var harness = ScenarioHarness.Create(request =>
            request.Step == "6.d" ? Replies.Json(200, """{"reactions":[{"count":2}]}""") : Conforming(request)
        );

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur014Reactions()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("mismatch", harness.Verdicts()["6.d"]);
        Assert.Equal("one reaction: the variation selector is ignored", harness.AlternativeOf("6.d"));
    }

    [Fact]
    public async Task RunAsync_Ur014_WhenDiscordAnswers204ToTheRemovalOfAMissingReaction_ThePointNamesFauxcord()
    {
        var harness = ScenarioHarness.Create(request => request.Step == "1.a" ? Replies.Empty(204) : Conforming(request));

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur014Reactions()),
            ScenarioHarness.Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("mismatch", harness.Verdicts()["1.a"]);
        Assert.Equal("fauxcord: 204", harness.AlternativeOf("1.a"));
    }

    [Fact]
    public void Plan_Ur014_OrdersTheChecksOfAmendment05C_AndKeepsTheOldWordingOfThePointAsAlternative()
    {
        var plan = ScenarioPlans.Build(new Ur014Reactions());

        RestExpectation Of(string step) => plan.Steps.Single(s => s.Number == step).Expectation!;

        // E1: the channel before the emoji; E3: the emoji before the message; E7: a malformed message ID under an unknown channel.
        Assert.Equal((404, 10003), (Of("7").Status, Of("7").ErrorCode));
        Assert.Equal((404, 10014), (Of("8.a").Status, Of("8.a").ErrorCode));
        Assert.Equal((404, 10003), (Of("8.b").Status, Of("8.b").ErrorCode));
        // The routes have no route scope yet: the alternative is what the fake answers today (PAR-ERR-03C/D).
        Assert.Contains(Of("7").Alternatives, a =>
            a.Label == "emoji checked first (current fake, before PAR-ERR-03C)" && a.Expectation is { Status: 404, ErrorCode: 10014 }
        );
        Assert.Contains(Of("8.b").Alternatives, a =>
            a.Label == "form of the path first (current fake, before PAR-ERR-03C)" && a.Expectation is { Status: 400, ErrorCode: 50035 }
        );
        Assert.Contains(plan.Deviations, d => d.Contains("--steps 0,3", StringComparison.Ordinal));
        Assert.Contains(Of("8.a").Alternatives, a => a.Expectation.Status == 400 && a.Expectation.ErrorCode == 10014);
        Assert.Contains(Of("8.a").Alternatives, a => a.Expectation.Status == 404 && a.Expectation.ErrorCode == 10008);
    }

    [Fact]
    public void Plan_Ur014_AsksForNothingBeyondG1AndTheOperator_CostsNothingNotable_AndHasNoLiteralId()
    {
        var plan = ScenarioPlans.Build(new Ur014Reactions());

        Assert.Equal(["Guilds:G1", "Users:Operator"], plan.Requires);
        Assert.Empty(plan.DeclaredCosts);
        Assert.DoesNotContain(plan.Steps, s => s.Trigger == StepTrigger.NotAutomated);
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(plan));
        Assert.True(CostAnalyzer.Analyze(plan).Requests < 60);
    }
}
