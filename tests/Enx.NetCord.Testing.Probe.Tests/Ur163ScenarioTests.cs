using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>UR-163: the messages that mention the two accounts of the user, their exceptions and what each step expects.</summary>
public sealed class Ur163ScenarioTests
{
    private static ProbePlan Plan => ScenarioPlans.Build(ScenarioCatalog.Default.Find("UR-163")!);

    private static async Task<ScenarioHarness> RunAsync(Action<PlanReplica>? configure = null, IReadOnlyList<string>? steps = null)
    {
        var configuration = Ids.Configuration();
        var replica = new PlanReplica(Plan, configuration);
        configure?.Invoke(replica);
        var harness = ScenarioHarness.Create(replica.Answer, configuration);
        await harness.Runner.RunAsync(Plan, ScenarioHarness.Settings(steps), TestContext.Current.CancellationToken);
        return harness;
    }

    private static ProbeRestResponse Mentions(params string[] ids) =>
        Replies.Json(200, $$"""{"id":"700000000000000001","mentions":[{{string.Join(",", ids.Select(id => $$"""{"id":"{{id}}"}"""))}}]}""");

    [Fact]
    public async Task Run_EveryStepMatches_AndOnlyTheFourStepsOfTheListGoUnderTheException()
    {
        var harness = await RunAsync();

        Assert.All(harness.Verdicts(), pair => Assert.True(pair.Value == "match", $"{pair.Key}: {pair.Value}"));
        Assert.Equal(["1", "2", "3.a", "3.b"], harness.Transport.Requests.Where(r => r.Exemption is not null).Select(r => r.Step));
        Assert.All(harness.Transport.Requests.Where(r => r.Exemption is not null), r =>
            Assert.Equal(GuardExceptionKind.RealMentions, r.Exemption!.Kind)
        );
    }

    [Fact]
    public async Task Run_TheMessagesAreTheOnesOfThePoint_WithoutANotification()
    {
        var harness = await RunAsync();

        foreach (var step in new[] { "1", "2", "3.a" })
        {
            var body = JsonNode.Parse(harness.Request(step).Body!)!;
            Assert.Equal(32768 | 4096, body["flags"]!.GetValue<int>());
        }

        var first = JsonNode.Parse(harness.Request("1").Body!)!;
        Assert.Null(first["allowed_mentions"]);
        Assert.Equal($"<@{Ids.Operator}>", first["components"]![0]!["content"]!.GetValue<string>());
        Assert.Equal($"<@{Ids.Second}>", first["components"]![1]!["accessory"]!["label"]!.GetValue<string>());
        var second = JsonNode.Parse(harness.Request("2").Body!)!;
        Assert.Null(second["allowed_mentions"]);
        Assert.DoesNotContain(Ids.Operator, harness.Request("2").Body!, StringComparison.Ordinal);
        Assert.Equal($"<@{Ids.Second}>", second["components"]![1]!["components"]![0]!["placeholder"]!.GetValue<string>());
        Assert.Empty(JsonNode.Parse(harness.Request("3.a").Body!)!["allowed_mentions"]!["parse"]!.AsArray());
        Assert.Equal("""{"content":null}""", harness.Request("3.b").Body);
        Assert.Equal(HttpMethod.Patch, harness.Request("3.b").Method);
    }

    [Fact]
    public void Plan_ShowsTheMentionsTheExceptionsAndTheCost()
    {
        var text = PlanRenderer.Render(Plan);

        Assert.Contains("<@$Operator>", text);
        Assert.Contains("<@$Second>", text);
        // 3.a and 3.b.
        Assert.Equal(2, text.Split("exception: real-mentions ($Operator)").Length - 1);
        Assert.Contains("exception: real-mentions ($Operator, $Second)", text);
        Assert.Contains("exception: real-mentions ($Second)", text);
        Assert.Contains("real mentions: 3 messages, $Operator, $Second", CostAnalyzer.Analyze(Plan).Describe());
    }

    [Fact]
    public void Plan_TheMentionedAccounts_AreRequiredKeys() =>
        Assert.Equal(["Guilds:G1", "Users:Operator", "Users:Second"], Plan.Requires.Order(StringComparer.Ordinal));

    [Fact]
    public async Task Run_Step1MentionsNobody_TheStepsAfterTheControlAreNotSent()
    {
        var harness = await RunAsync(replica =>
        {
            replica.Overrides["1"] = Mentions();
            replica.Overrides["2.0"] = Mentions();
        });

        Assert.Equal("mismatch", harness.Verdicts()["1"]);
        Assert.Equal("only content is read: nobody is mentioned (the fake before PAR-REST-MENTIONS-V2)", harness.AlternativeOf("1"));
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "2" or "3.a" or "3.b");
    }

    [Fact]
    public async Task Run_Step2Alone_IsNotSent_SinceNothingWouldControlIt()
    {
        var harness = await RunAsync(steps: ["2"]);

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step is "2");
    }

    [Theory]
    [InlineData("1", "the label of the button mentions too", true, true)]
    [InlineData("2", "one of these texts mentions", false, true)]
    [InlineData("3.a", "mentioned in spite of parse []", true, false)]
    [InlineData("3.b", "the stored components are not read again (the fake before PAR-REST-MENTIONS-V2)", false, false)]
    public async Task Run_TheOtherAnswers_AreNamed(string step, string label, bool mentionsA, bool mentionsB)
    {
        string[] ids = [.. mentionsA ? [Ids.Operator] : Array.Empty<string>(), .. mentionsB ? [Ids.Second] : Array.Empty<string>()];
        var harness = await RunAsync(replica => replica.Overrides[step] = Mentions(ids));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(label, harness.AlternativeOf(step));
    }
}
