using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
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

    private const string OtherGuild = "100000000000000005";
    private const string ForeignEmoji = "600000000000000009";

    // Without Guilds:G5, the two steps that read and use its emoji are inconclusive too.
    private static readonly string[] NotAutomated = ["9.l0", "9.l", "10.f"];

    private static ProbeConfiguration WithOtherGuild() =>
        ProbeConfiguration.FromPairs([
            .. Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Guilds:G5", OtherGuild),
        ]);

    private static ProbeRestResponse Error(int status, int code, string message) =>
        Replies.Json(status, new JsonObject { ["code"] = code, ["message"] = message }.ToJsonString());

    private static ProbeRestResponse Types(string bound, string message) =>
        Ur011ScenarioTests.Form(("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 1)."), ("type", bound, message));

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
            "2" => Replies.Json(200, "[]"),
            "3" or "6.a" or "9.i" or "9.j" or "9.k" => Error(400, 10014, "Unknown Emoji"),
            "4.u" => Error(403, 30010, "Maximum number of reactions reached (20)"),
            "5" => Types("NUMBER_TYPE_MAX", "int32 value should be less than or equal to 1."),
            "6.d" => Replies.Json(200, """{"reactions":[{"count":1},{"count":1}]}"""),
            "7" => Error(404, 10003, "Unknown Channel"),
            "8.a" or "9.e" or "9.f" or "9.g" or "9.h" => Error(404, 10008, "Unknown Message"),
            "8.b" => Ur011ScenarioTests.Form(("message_id", "NUMBER_TYPE_COERCE", "Value \"abc\" is not snowflake.")),
            "9.a" or "9.b" or "9.c" or "9.d" or "10.c" => Error(400, 10014, "Unknown Emoji"),
            "9.m" => Ur011ScenarioTests.Form(("type", "ENUM_TYPE_COERCE", "Value \"-1\" is not a valid enum value.")),
            "11.a" or "11.b" => Ur011ScenarioTests.Form(("message_id", "NUMBER_TYPE_COERCE", "Value \"abc\" is not snowflake.")),
            _ => Replies.Empty(204),
        };
    }

    private static async Task<ScenarioHarness> RunAsync(Func<ProbeRestRequest, ProbeRestResponse> script, params string[] steps)
    {
        var harness = ScenarioHarness.Create(script);
        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur014Reactions()),
            ScenarioHarness.Settings(steps.Length == 0 ? null : steps),
            TestContext.Current.CancellationToken
        );
        Assert.True(outcome.Completed, outcome.AbortReason);
        return harness;
    }

    [Fact]
    public async Task RunAsync_Ur014AgainstAConformingDiscord_EveryStepMatchesAndOnlyTheChannelIsDeleted()
    {
        var harness = await RunAsync(Conforming);

        var verdicts = harness.Verdicts();
        Assert.Equal(ScenarioPlans.Build(new Ur014Reactions()).Steps.Count, verdicts.Count);
        Assert.All(NotAutomated, step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(verdicts.Where(v => !NotAutomated.Contains(v.Key)), v => Assert.True(v.Value is "match", $"step {v.Key}: {v.Value}"));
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
        Assert.Equal((403, 30010), (twentyFirst.Status, twentyFirst.ErrorCode));
    }

    [Fact]
    public async Task RunAsync_Ur014_SendsTheEmojiPercentEncodedAndTheCustomEmojiWithTheUnknownId()
    {
        var harness = await RunAsync(Conforming);

        var messages = $"/channels/{Ids.TempChannel}/messages";
        Assert.Equal($"{messages}/{Message}/reactions/%F0%9F%91%8D/@me", harness.Request("1.a").Path);
        Assert.Equal($"{messages}/{Message}/reactions/%F0%9F%91%8D/{Ids.Operator}", harness.Request("1.b").Path);
        Assert.Equal($"{messages}/{Message}/reactions/wave:1/@me", harness.Request("3").Path);
        Assert.Equal($"{messages}/{Crowded}/reactions/%F0%9F%8E%B5/@me", harness.Request("4.u").Path);
        Assert.Equal([new KeyValuePair<string, string>("type", "2")], harness.Request("5").Query);
        Assert.Equal($"{messages}/{Message}/reactions/%C3%A9/@me", harness.Request("6.a").Path);
        Assert.EndsWith("/reactions/%E2%9D%A4/@me", harness.Request("6.b").Path, StringComparison.Ordinal);
        Assert.EndsWith("/reactions/%E2%9D%A4%EF%B8%8F/@me", harness.Request("6.c").Path, StringComparison.Ordinal);
        Assert.Equal($"/channels/1/messages/{Message}/reactions/x/@me", harness.Request("7").Path);
        Assert.Equal($"{messages}/1/reactions/x/@me", harness.Request("8.a").Path);
        Assert.Equal("/channels/1/messages/abc/reactions/%F0%9F%91%8D/@me", harness.Request("8.b").Path);
    }

    [Fact]
    public async Task RunAsync_Ur014Steps9To11_SendTheRequestsOfTheOpenQuestionsAndOfThePoints()
    {
        var harness = await RunAsync(Conforming, "0", "9", "10", "11");

        var message = $"/channels/{Ids.TempChannel}/messages/{Message}/reactions";
        var missing = $"/channels/{Ids.TempChannel}/messages/1/reactions";
        (string Step, HttpMethod Method, string Path)[] expected =
        [
            ("9.a", HttpMethod.Get, $"{message}/x"),
            ("9.b", HttpMethod.Delete, $"{message}/x/@me"),
            ("9.c", HttpMethod.Delete, $"{message}/x/{Ids.Operator}"),
            ("9.d", HttpMethod.Delete, $"{message}/x"),
            ("9.e", HttpMethod.Get, $"{missing}/x"),
            ("9.f", HttpMethod.Delete, $"{missing}/x/@me"),
            ("9.g", HttpMethod.Delete, $"{missing}/x/{Ids.Operator}"),
            ("9.h", HttpMethod.Delete, $"{missing}/x"),
            ("9.i", HttpMethod.Put, $"{message}/%E6%97%A5%E6%9C%AC/@me"),
            ("9.j", HttpMethod.Put, $"{message}/1/@me"),
            ("9.k", HttpMethod.Put, $"{message}/a/@me"),
            ("10.a", HttpMethod.Put, $"{message}/%E2%84%B9%EF%B8%8F/@me"),
            ("10.b", HttpMethod.Put, $"{message}/%E2%84%B9/@me"),
            ("10.c", HttpMethod.Put, $"{message}/%E2%82%AC/@me"),
            ("10.d", HttpMethod.Put, $"{message}/%F0%9F%91%8D/@me"),
            ("10.e", HttpMethod.Delete, $"{message}/%F0%9F%91%8D/1"),
            ("11.a", HttpMethod.Get, $"/channels/{Ids.TempChannel}/messages/abc/reactions/%F0%9F%91%8D"),
            ("11.b", HttpMethod.Get, $"/channels/{Ids.TempChannel}/messages/abc/reactions/%F0%9F%91%8D"),
        ];
        Assert.All(expected, e => Assert.Equal((e.Method, e.Path), (harness.Request(e.Step).Method, harness.Request(e.Step).Path)));
        Assert.Equal([new KeyValuePair<string, string>("type", "-1")], harness.Request("9.m").Query);
        Assert.Equal([new KeyValuePair<string, string>("limit", "abc")], harness.Request("11.a").Query);
        Assert.Equal([new KeyValuePair<string, string>("limit", "0")], harness.Request("11.b").Query);
    }

    [Fact]
    public async Task RunAsync_Ur014WithASecondGuild_ReactsWithItsFirstEmoji()
    {
        var harness = ScenarioHarness.Create(
            request => request.Step == "9.l0" ? Replies.Json(200, $$"""[{"id":"{{ForeignEmoji}}","name":"kept"}]""") : Conforming(request),
            WithOtherGuild()
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur014Reactions()),
            ScenarioHarness.Settings(["0", "9"]),
            TestContext.Current.CancellationToken
        );

        Assert.True(outcome.Completed, outcome.AbortReason);
        Assert.Equal($"/guilds/{OtherGuild}/emojis", harness.Request("9.l0").Path);
        Assert.Equal($"/channels/{Ids.TempChannel}/messages/{Message}/reactions/x:{ForeignEmoji}/@me", harness.Request("9.l").Path);
        Assert.Equal("match", harness.Verdicts()["9.l"]);
    }

    [Fact]
    public void Configuration_TheSecondGuildEqualToG1_IsRefused()
    {
        var pairs = Ids.Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value));

        var refusal = Assert.Throws<ProbeConfigurationException>(() => ProbeConfiguration.FromPairs([.. pairs, new("Guilds:G5", Ids.G1)]));

        Assert.Contains("Guilds:G5", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.a", "unknown emoji (the fake before PAR-ERR-05A)")]
    [InlineData("7", "emoji checked first (the fake before PAR-ERR-03C)")]
    [InlineData("8.a", "emoji checked first (the fake before PAR-ERR-03C)")]
    [InlineData("9.a", "status 404 (the fake before PAR-ERR-05B)")]
    [InlineData("9.b", "status 404 (the fake before PAR-ERR-05B)")]
    [InlineData("9.e", "emoji checked first")]
    [InlineData("9.m", "the choices and the bound (the fake before PAR-ERR-05B)")]
    [InlineData("10.c", "accepted (the fake before PAR-ERR-05B)")]
    [InlineData("11.a", "the path and the query are both reported (the fake before PAR-ERR-03J)")]
    [InlineData("11.b", "the conversion and the bound are both reported (the fake before PAR-ERR-03J)")]
    public async Task RunAsync_Ur014_AnotherAnswerIsAMismatchThatNamesIt(string step, string alternative)
    {
        var other = step switch
        {
            "9.m" => Types("NUMBER_TYPE_MIN", "int32 value should be greater than or equal to 0."),
            "10.c" => Replies.Empty(204),
            "11.a" or "11.b" => Ur011ScenarioTests.Form(
                ("message_id", "NUMBER_TYPE_COERCE", "Value \"abc\" is not snowflake."),
                ("limit", "NUMBER_TYPE_COERCE", "Value \"abc\" is not int.")
            ),
            _ => Error(404, 10014, "Unknown Emoji"),
        };

        var harness = await RunAsync(request => request.Step == step ? other : Conforming(request));

        Assert.Equal("mismatch", harness.Verdicts()[step]);
        Assert.Equal(alternative, harness.AlternativeOf(step));
    }

    [Fact]
    public async Task RunAsync_Ur014_WhenTheVariationSelectorIsIgnored_6dIsAMismatchThatNamesTheAlternative()
    {
        var harness = await RunAsync(request =>
            request.Step == "6.d" ? Replies.Json(200, """{"reactions":[{"count":2}]}""") : Conforming(request)
        );

        Assert.Equal("mismatch", harness.Verdicts()["6.d"]);
        Assert.Equal("one reaction: the variation selector is ignored", harness.AlternativeOf("6.d"));
    }

    [Fact]
    public void Plan_Ur014_AsksForNothingBeyondG1AndTheOperator_CostsNothingNotable_AndHasNoLiteralId()
    {
        var plan = ScenarioPlans.Build(new Ur014Reactions());

        Assert.Equal(["Guilds:G1", "Users:Operator"], plan.Requires);
        Assert.Empty(plan.DeclaredCosts);
        Assert.Equal(["10.f"], plan.Steps.Where(s => s.Trigger == StepTrigger.NotAutomated).Select(s => s.Number));
        Assert.DoesNotMatch(@"\d{15,}", PlanRenderer.Render(plan));
        Assert.Equal(62, CostAnalyzer.Analyze(plan).Requests);
        Assert.Contains(plan.Deviations, d => d.Contains("--steps 0,9", StringComparison.Ordinal));
    }
}
