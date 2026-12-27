using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>What UR-011 and UR-014 added to the scenario language: a body that is an array, an identifier in the query, long bodies in the plan.</summary>
public sealed class ScenarioPrimitivesTests
{
    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-901";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static ProbePlan Build(Action<ScenarioBuilder> describe) => ScenarioPlans.Build(new Inline(describe));

    [Fact]
    public void JsonPath_ALeadingIndex_ReadsIntoARootThatIsAnArray()
    {
        var node = JsonNode.Parse("""[{"id":"a","author":{"id":"u"}},{"id":"b"}]""");

        Assert.True(JsonPath.TryGet(node, "[0].id", out var first));
        Assert.Equal("a", first!.GetValue<string>());
        Assert.True(JsonPath.TryGet(node, "[0].author.id", out var author));
        Assert.Equal("u", author!.GetValue<string>());
        Assert.True(JsonPath.TryGet(node, "[1]", out var second));
        Assert.Equal("b", second!["id"]!.GetValue<string>());
        Assert.False(JsonPath.TryGet(node, "[2]", out _));
        Assert.False(JsonPath.TryGet(node, "[2].id", out _));
    }

    [Fact]
    public void JsonPath_ALeadingIndexOnAnEmptyArrayOrAnObject_IsAbsent()
    {
        Assert.False(JsonPath.TryGet(JsonNode.Parse("[]"), "[0]", out _));
        Assert.False(JsonPath.TryGet(JsonNode.Parse("""{"id":"a"}"""), "[0]", out _));
        Assert.False(JsonPath.TryGet(JsonNode.Parse("""{"a":[1]}"""), "a.[0]", out _));
    }

    [Fact]
    public void Query_AReference_IsShownByItsLabelAndResolvedAtRunTime()
    {
        var plan = Build(s =>
        {
            s.Step("1", "send").Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages").Capture("id", out var message);
            s.Step("2", "read around it")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}/messages")
                .Query("limit", "5")
                .Query("around", message);
        });

        var text = PlanRenderer.Render(plan);
        Assert.Contains("GET /channels/$CH1/messages?limit=5&around={message}", text);

        var state = new RunState(Ids.Configuration(), "1");
        var spec = plan.Steps[1].Request!;
        Assert.Throws<UnresolvedException>(() =>
            RequestFactory.Build(spec, "2", state, new Enx.NetCord.Testing.Probe.Journal.Redactor(), null)
        );
        state.Define(plan.Steps[0].Captures[0].Reference!, "600000000000000009");
        var request = RequestFactory.Build(spec, "2", state, new Enx.NetCord.Testing.Probe.Journal.Redactor(), null);
        Assert.Equal(
            [new KeyValuePair<string, string>("limit", "5"), new KeyValuePair<string, string>("around", "600000000000000009")],
            request.Query
        );
    }

    [Fact]
    public void Query_AReferenceCapturedByALaterStep_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            Build(s =>
            {
                s.Step("1", "read around it")
                    .Rest(HttpMethod.Get, $"/users/@me")
                    .Query("around", new Ref(RefKind.Captured, "{later}", definedAt: 5));
            })
        );
    }

    [Fact]
    public void Query_AReferenceOfTheConfiguration_IsRequiredByThePlan()
    {
        var plan = Build(s => s.Step("1", "read").Rest(HttpMethod.Get, $"/users/@me/guilds").Query("after", s.Guild("G2")));

        Assert.Equal(["Guilds:G2"], plan.Requires);
    }

    [Fact]
    public void Render_ALongRunOfOneCharacter_IsShortenedButTheHashStillFollowsItsLength()
    {
        ProbePlan WithLength(int length) =>
            Build(s =>
                s.Step("1", "send")
                    .Rest(HttpMethod.Post, $"/users/@me/channels")
                    .Json(ProbeJson.FromLiteral($$"""{"name":"{{new string('d', length)}}"}"""))
            );

        var shorter = WithLength(4096);
        var longer = WithLength(4097);

        var text = PlanRenderer.Render(shorter);
        Assert.Contains("""{"name":"<'d' x 4096>"}""", text);
        Assert.DoesNotContain(new string('d', 64), text, StringComparison.Ordinal);
        Assert.NotEqual(PlanRenderer.Hash(shorter), PlanRenderer.Hash(longer));
    }

    [Theory]
    [InlineData("""{"a":"short run dddd"}""", """{"a":"short run dddd"}""")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000", "<'0' x 64>")]
    [InlineData(
        "000000000000000000000000000000000000000000000000000000000000000",
        "000000000000000000000000000000000000000000000000000000000000000"
    )]
    public void Abbreviate_OnlyRunsOfSixtyFourOrMore(string text, string expected) => Assert.Equal(expected, PlanRenderer.Abbreviate(text));
}
