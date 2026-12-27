using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class Ur153ScenarioTests
{
    private static readonly ProbePlan Scenario = ScenarioPlans.Build(new Ur153Replies());

    private const string JoinChannel = "200000000000000007";

    private static ProbeStep Step(string number) => Scenario.Steps.Single(s => s.Number == number);

    private static ProbeConfiguration WithJoinChannel() =>
        ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Channels:Join", JoinChannel),
        ]);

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
    public void Plan_EveryReplyWithoutTheExceptionCarriesAnInertAllowedMentions()
    {
        var replies = Scenario.Steps.Where(s => s.Request?.Body?.RenderForPlan().Contains("message_reference") == true).ToList();

        Assert.Equal(["1.a", "1.b", "1.c", "2.c", "2.d", "3.b"], replies.Select(s => s.Number));
        Assert.All(replies.Where(s => s.Request!.Exemption is null), s =>
        {
            var body = s.Request!.Body!.RenderForPlan().Replace(" ", string.Empty, StringComparison.Ordinal);
            Assert.Contains("\"allowed_mentions\":{\"parse\":[]}", body);
            Assert.False(s.Request.KeepAllowedMentions);
        });
    }

    // 1.b is the reply of the point: nothing is added to it. 1.c asks for the ping.
    [Fact]
    public void Plan_TheSelfRepliesGoOutAsThePointWritesThem()
    {
        Assert.Equal(
            ["1.b", "1.c"],
            Scenario.Steps.Where(s => s.Request?.Exemption?.Kind == GuardExceptionKind.SelfReply).Select(s => s.Number)
        );
        Assert.DoesNotContain("allowed_mentions", Step("1.b").Request!.Body!.RenderForPlan());
        Assert.True(Step("1.b").Request!.KeepAllowedMentions);
        Assert.Contains("\"replied_user\": true", Step("1.c").Request!.Body!.RenderForPlan());
    }

    [Fact]
    public void Plan_TheReplyToTheSystemMessageHasAPrecondition() => Assert.True(Step("2.b").Precondition);

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_Ur153AgainstAReplicaOfTheFake_EveryRestStepMatches()
    {
        var harness = ScenarioHarness.Create(new PlanReplica(Scenario, Ids.Configuration()).Answer);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.All(new[] { "1.a", "1.b", "1.c", "2.a", "2.b", "2.c", "2.d" }, step => Assert.Equal("match", verdicts[step]));
        Assert.All(new[] { "3.0", "3.a", "3.b" }, step => Assert.Equal("inconclusive", verdicts[step]));
    }

    [Fact(Timeout = 30_000)]
    public async Task RunAsync_WithAJoinChannelOfAnotherGuild_ReadsNoMessageAndSendsNothing()
    {
        var configuration = WithJoinChannel();
        var replica = new PlanReplica(Scenario, configuration);
        replica.Overrides["3.0"] = Replies.Json(200, $$"""{"id":"{{JoinChannel}}","guild_id":"100000000000000009"}""");
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.Equal(("mismatch", "inconclusive", "inconclusive"), (verdicts["3.0"], verdicts["3.a"], verdicts["3.b"]));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "3.a" or "3.b");
    }

    [Theory(Timeout = 30_000)]
    [InlineData(7, "match", "match")]
    [InlineData(0, "mismatch", "inconclusive")]
    public async Task RunAsync_WithAJoinChannel_RepliesOnlyToAJoinMessage(int type, string read, string reply)
    {
        var configuration = WithJoinChannel();
        var replica = new PlanReplica(Scenario, configuration);
        replica.Overrides["3.a"] = Replies.Json(200, $$"""[{"id":"600000000000000008","type":{{type}}}]""");
        var harness = ScenarioHarness.Create(replica.Answer, configuration);

        var outcome = await harness.Runner.RunAsync(Scenario, ScenarioHarness.Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed, outcome.AbortReason);
        var verdicts = harness.Verdicts();
        Assert.Equal((read, reply), (verdicts["3.a"], verdicts["3.b"]));
        Assert.Equal(reply == "match" ? 1 : 0, harness.Transport.Requests.Count(r => r.Step == "3.b"));
    }

    [Theory(Timeout = 30_000)]
    [InlineData(
        "1.a",
        200,
        """{"type":19,"message_reference":{"message_id":"{reply}"},"mentions":[{"id":"400000000000000002"}]}""",
        "the author is listed in mentions without a ping"
    )]
    [InlineData(
        "1.b",
        200,
        """{"type":19,"message_reference":{"message_id":"{reply}"},"mentions":[]}""",
        "the author who cites itself is not listed"
    )]
    [InlineData("1.c", 400, """{"code":50035}""", "the reply is refused")]
    [InlineData(
        "2.c",
        400,
        """{"code":50035,"errors":{"message_reference":{"_errors":[{"code":"ANOTHER","message":"x"}]}}}""",
        "another error on message_reference"
    )]
    [InlineData("2.c", 200, """{"type":19,"message_reference":{"message_id":"{reply}"}}""", "accepted (the fake before PAR-REST-14)")]
    [InlineData("2.d", 200, """{"type":0}""", "sent as a plain message, the reference dropped")]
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
