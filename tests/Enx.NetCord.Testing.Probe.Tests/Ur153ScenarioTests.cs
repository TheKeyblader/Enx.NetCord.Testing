using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur153ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur153Replies());

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    [Fact]
    public void Catalog_HoldsUr153()
    {
        Assert.NotNull(ScenarioCatalog.Default.Find("UR-153"));
    }

    [Fact]
    public void Plan_NeedsNoGestureAndNoConnection()
    {
        Assert.Empty(Scenario.Gateways);
        Assert.DoesNotContain(Scenario.Steps, s => s.Trigger is StepTrigger.Human or StepTrigger.Connect);
        Assert.Equal(["Guilds:G1"], Scenario.Requires);
    }

    [Fact]
    public void Plan_EveryReplyCarriesAnInertAllowedMentions()
    {
        var replies = Scenario.Steps.Where(s => s.Request?.Body?.RenderForPlan().Contains("message_reference") == true).ToList();

        Assert.Equal(["1.a", "2.c"], replies.Select(s => s.Number));
        Assert.All(replies, s =>
        {
            var body = s.Request!.Body!.RenderForPlan().Replace(" ", string.Empty, StringComparison.Ordinal);
            Assert.Contains("\"allowed_mentions\":{\"parse\":[]}", body);
            Assert.False(s.Request.KeepAllowedMentions);
        });
    }

    [Fact]
    public void Plan_TheReplyToTheSystemMessageHasAPrecondition()
    {
        Assert.True(Step("2.b").Precondition);
        Assert.Equal(StepTrigger.NotAutomated, Step("1.b").Trigger);
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur153AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.All(new[] { "1.a", "2.a", "2.b", "2.c" }, step => Assert.Equal("match", verdicts[step]));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(
        "1.a",
        200,
        """{"type":19,"message_reference":{"message_id":"{reply}"},"mentions":[{"id":"400000000000000002"}]}""",
        "the author is listed in mentions without a ping"
    )]
    [InlineData(
        "2.c",
        400,
        """{"code":50035,"errors":{"message_reference":{"_errors":[{"code":"REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE","message":"x"}]}}}""",
        "refused on message_reference"
    )]
    public async Task RunAsync_AnotherAnswer_NamesTheAlternative(string step, int status, string body, string alternative)
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        var harness = ScenarioHarness.Create(request =>
        {
            if (request.Step == step && !request.IsCleanup)
            {
                var reference = (string?)JsonNode.Parse(request.Body!)!["message_reference"]!["message_id"];
                return Replies.Json(status, body.Replace("{reply}", reference, StringComparison.Ordinal));
            }

            return replica.Answer(request);
        });

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_NoSystemMessage_TheReplyIsNotSent()
    {
        var replica = new PlanReplica(Scenario, Ids.Configuration());
        replica.Overrides["2.b"] = Replies.Json(200, """[{"id":"600000000000000009","type":0}]""");
        var harness = ScenarioHarness.Create(replica.Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal("inconclusive", harness.Verdicts()["2.c"]);
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "2.c");
    }
}
