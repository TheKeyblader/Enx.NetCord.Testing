using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class PlanTests
{
    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static ProbePlan Build(Action<ScenarioBuilder> describe) => ScenarioPlans.Build(new Inline("UR-900", describe));

    [Fact]
    public void Render_Ur004_ShowsAliasesStepsAndCleanupWithoutAnyId()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        var text = PlanRenderer.Render(plan);

        Assert.StartsWith("UR-004  PATCH /channels/{channel_id}: messages and order of errors    plan ", text);
        Assert.Contains("requires  ApplicationId  Channels:CH2  Guilds:G1  Users:Operator", text);
        Assert.Contains("replaces  $CH1 -> {channel}", text);
        Assert.Contains("setup     POST /guilds/$G1/channels  {\"name\":\"probe-ur004-<run>\",\"type\":0}  -> {channel}", text);
        Assert.Contains("1.a  PATCH /channels/{channel}  {\"rate_limit_per_user\":-1}", text);
        Assert.Contains("2.b  PATCH /channels/{channel}  {\"parent_id\":\"1\"}", text);
        Assert.Contains("3.b  PATCH /channels/$CH2  {\"rate_limit_per_user\":-1}", text);
        Assert.Contains("or     \"structure checked first\": 400, code 50035", text);
        Assert.Contains("8    PATCH /channels/1  raw \"{\"", text);
        Assert.Contains("10   GET /guilds/$G1?with_counts=maybe", text);
        Assert.Contains("10.b GET /users/@me/guilds?with_counts=maybe", text);
        Assert.Contains("10.c GET /applications/$APP/commands?with_localizations=maybe", text);
        Assert.Contains("6.g  PATCH /channels/{channel}  {\"nsfw\":1.0}", text);
        Assert.Contains("7.k  PATCH /channels/{channel}  {\"type\":\" 0\"}", text);
        Assert.Contains("11.a POST /guilds/$G1/channels  {\"name\":\"probe-ur004-voice-<run>\",\"type\":2}", text);
        Assert.Contains("capture id -> {emptyName} (only if created)", text);
        Assert.Contains("cleanup   DELETE /channels/{voice}  (once 11.a succeeded)", text);
        Assert.Contains("12.c NOT AUTOMATED:", text);
        Assert.Contains("4.a  POST /users/@me/channels  {\"recipient_id\":\"$Operator\"}", text);
        Assert.Contains("capture id -> {dm}", text);
        Assert.Contains("cleanup   DELETE /channels/{channel}", text);
        Assert.Contains("cleanup   DELETE /channels/{dm}  (once 4.a succeeded)", text);
        Assert.Contains("observe dm channel on creation <- $", text);
        Assert.True(
            text.IndexOf("cleanup   DELETE /channels/{dm}", StringComparison.Ordinal)
                < text.IndexOf("cleanup   DELETE /channels/{channel}", StringComparison.Ordinal),
            "the DM is closed before the channel is deleted (reverse order of creation)"
        );
        Assert.DoesNotContain("$CH1  ", text);
        Assert.DoesNotMatch(@"\d{15,}", text);
    }

    [Fact]
    public void Plan_Ur004_HasOneStepPerNumberOfTheProcedureAndNoLiteralId()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        Assert.Equal(
            [
                "1.a",
                "1.b",
                "1.c",
                "1.d",
                "2.a",
                "2.b",
                "3.a",
                "3.b",
                "4.a",
                "4.b",
                "5",
                "6.a",
                "6.b",
                "6.c",
                "6.d",
                "6.e",
                "6.f",
                "6.g",
                "6.h",
                "6.i",
                "6.j",
                "7.a",
                "7.b",
                "7.c",
                "7.d",
                "7.e",
                "7.f",
                "7.g",
                "7.h",
                "7.i",
                "7.j",
                "7.k",
                "8",
                "9",
                "10",
                "10.b",
                "10.c",
                "11.a",
                "11.b",
                "11.c",
                "11.d",
                "11.e",
                "11.f",
                "12.a",
                "12.b",
                "12.c",
                "12.d",
                "12.e",
                "12.f",
                "12.g",
                "13.a",
                "13.b",
                "14.a",
                "14.b",
                "15.a",
                "15.b",
                "15.c",
                "15.d",
                "15.e",
                "15.f",
                "15.g",
                "15.h",
                "16.a",
                "16.b",
                "16.c",
                "16.d",
                "16.e",
                "17.a",
                "17.b",
                "17.c",
                "17.d",
                "17.e",
                "17.f",
                "17.g",
                "17.h",
                "17.i",
                "18.a",
                "18.b",
                "18.c",
                "18.d",
                "18.e",
                "18.f",
                "18.g",
                "19.a",
                "19.b",
                "19.c",
                "19.d",
                "20.a",
                "20.b",
                "20.c",
                "20.d",
                "21.a",
                "21.b",
                "21.c",
                "22.a",
                "22.b",
                "23",
                "24.a",
                "24.b",
                "24.c",
                "24.d",
                "24.e",
                "24.f",
                "24.g",
                "24.h",
                "24.i",
                "24.j",
            ],
            plan.Steps.Select(s => s.Number)
        );
        Assert.All(plan.Steps.Where(s => s.Request is not null), s => Assert.DoesNotMatch(@"\d{3,}", s.Request!.Route.Render()));
    }

    [Fact]
    public void Hash_SamePlanTwice_IsStableAndEightHexDigits()
    {
        var first = PlanRenderer.Hash(ScenarioPlans.Build(new Ur004PatchChannel()));
        var second = PlanRenderer.Hash(ScenarioPlans.Build(new Ur004PatchChannel()));

        Assert.Equal(first, second);
        Assert.Matches("^[0-9a-f]{8}$", first);
    }

    [Fact]
    public void Hash_ChangedExpectation_ChangesTheHash()
    {
        var before = PlanRenderer.Hash(Build(s => s.Step("1", "a").Rest(HttpMethod.Get, $"/users/@me").Expect(Expect.Status(200))));
        var after = PlanRenderer.Hash(Build(s => s.Step("1", "a").Rest(HttpMethod.Get, $"/users/@me").Expect(Expect.Status(201))));

        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Render_StepSelection_ShowsOnlyTheSelectedStepsAndKeepsTheFullHash()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        var text = PlanRenderer.Render(plan, ["1"]);

        Assert.Contains("1.a ", text);
        Assert.Contains("1.d ", text);
        Assert.DoesNotContain("2.a ", text);
        Assert.Contains(PlanRenderer.Hash(plan), text);
    }

    [Fact]
    public void Select_NumberSelectsItsSubSteps_AndUnknownTokensAreReported()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        Assert.Equal(["4.a", "4.b"], plan.Select(["4"]).Select(s => s.Number));
        Assert.Empty(plan.UnknownSteps(["1", "5"]));
        Assert.Equal(["99"], plan.UnknownSteps(["1", "99"]));
    }

    [Fact]
    public void Costs_Ur004_DeclareTheChannelCreations()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());
        var summary = CostAnalyzer.Analyze(plan);

        // 2 for the temporary channel, 106 requests of steps (12.c sends none), 19 cleanups of steps: the DM and the channels of
        // 11.a, 12, 16, 20, 23 and 24, which only run if Discord created the channel (an upper bound).
        Assert.Equal(127, summary.Requests);
        Assert.Equal(0, summary.Identify);
        Assert.True(summary.RequiresTypedConfirmation);
        Assert.Contains("quota channels-create: 19 (", summary.Describe(), StringComparison.Ordinal);

        // The declared quota is the number of requests that create a channel, the setup included.
        var creations = plan.Steps.Count(s =>
            s.Request is { } request
            && request.Method == HttpMethod.Post
            && request.Route.Template.StartsWith("/guilds/", StringComparison.Ordinal)
            && request.Route.Template.EndsWith("/channels", StringComparison.Ordinal)
        );
        Assert.Equal(19, plan.Setup.Count + creations);
    }

    [Fact]
    public void Costs_DeclaredQuotaAndDestructiveEffects_AreListedAndRequireTheTypedId()
    {
        var plan = Build(s =>
        {
            s.Costs(
                Cost.Quota("application-commands-create", 201, "200 per day per scope"),
                Cost.Destructive("bans $Second from $G1, then unbans")
            );
            s.Step("1", "x").Rest(HttpMethod.Post, $"/applications/{s.Application}/commands").Json($$"""{"name":"probe"}""");
        });

        var summary = CostAnalyzer.Analyze(plan);

        Assert.True(summary.RequiresTypedConfirmation);
        Assert.Contains("quota application-commands-create: 201", summary.Describe());
        Assert.Contains("destructive: bans $Second", summary.Describe());
        Assert.Contains("application effect: step 1: POST /applications/{}/commands", summary.Describe());
    }

    [Fact]
    public void Costs_NoteAlone_IsListedAndDoesNotRequireTheTypedId()
    {
        var plan = Build(s =>
        {
            s.Costs(Cost.Note("a partial rerun takes step 1"));
            s.Step("1", "x").Rest(HttpMethod.Get, $"/users/@me");
        });

        var summary = CostAnalyzer.Analyze(plan);

        Assert.False(summary.RequiresTypedConfirmation);
        Assert.StartsWith("note: a partial rerun takes step 1 (", summary.Describe(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UR-005")]
    [InlineData("UR-041")]
    public void Costs_InteractionScenarios_WarnOfTheRerunWithoutClaimingADestruction(string id)
    {
        var plan = GatewayFixture.Plan(ScenarioCatalog.Default.Find(id)!.Describe);

        Assert.Contains(plan.DeclaredCosts, c => c is NoteCost);
        Assert.DoesNotContain(plan.DeclaredCosts, c => c is DestructiveCost);
        Assert.True(CostAnalyzer.Analyze(plan).RequiresTypedConfirmation);
    }

    [Fact]
    public void Costs_WaitOverTwoMinutes_RequiresTheTypedId()
    {
        var plan = Build(s => s.Step("1", "x").Wait(TimeSpan.FromMinutes(15), "15 min token"));

        Assert.True(CostAnalyzer.Analyze(plan).RequiresTypedConfirmation);
    }

    [Fact]
    public void Build_LiteralNumericSegment_IsAPlanError()
    {
        var error = Assert.Throws<ScenarioException>(() =>
            Build(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/channels/123456789012345678"))
        );

        Assert.Contains("literal numeric segment", error.Message);
    }

    [Fact]
    public void Build_LiteralDigitOne_IsAlsoRefused_UseScenarioUnknown()
    {
        Assert.Throws<ScenarioException>(() => Build(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/channels/1")));
    }

    [Fact]
    public void Build_QueryValueThatLooksLikeAnId_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            Build(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/users/@me").Query("after", "123456789012345678"))
        );
    }

    [Fact]
    public void Build_HeaderOutsideTheInclusionList_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            Build(s => s.Step("1", "x").Rest(HttpMethod.Get, $"/users/@me").Header("Authorization", "Bot x"))
        );
    }

    [Fact]
    public void Build_InvalidJsonBody_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() => Build(s => s.Step("1", "x").Rest(HttpMethod.Post, $"/users/@me").Json($$"""{"a": """)));
    }

    [Fact]
    public void Build_ReferenceCapturedByALaterStep_IsAPlanError()
    {
        var error = Assert.Throws<ScenarioException>(() =>
            Build(s =>
            {
                var first = s.Step("1", "uses the capture too early");
                var second = s.Step("2", "captures").Rest(HttpMethod.Post, $"/users/@me/channels").Capture("id", out var dm);
                first.Rest(HttpMethod.Get, $"/channels/{dm}");
            })
        );

        Assert.Contains("before the step that captures it", error.Message);
    }

    [Fact]
    public void Build_TwoTriggersOnOneStep_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            Build(s => s.Step("1", "x").Wait(TimeSpan.FromSeconds(1), "w").Rest(HttpMethod.Get, $"/users/@me"))
        );
    }

    [Fact]
    public void Build_StepWithoutTrigger_AndDuplicateStepNumber_AreRefused()
    {
        Assert.Throws<ScenarioException>(() => Build(s => s.Step("1", "empty")));
        Assert.Throws<ScenarioException>(() =>
            Build(s =>
            {
                s.Step("1", "a").NotAutomated("x");
                s.Step("1", "b").NotAutomated("y");
            })
        );
    }

    [Fact]
    public void Build_SecretInABody_DoesNotCompile_SoTheOnlyWayIsTheRoute()
    {
        // ProbeJson has no AppendFormatted(SecretRef): the check is by reflection on the handler type.
        var overloads = typeof(ProbeJson)
            .GetMethods()
            .Where(m => m.Name == "AppendFormatted")
            .Select(m => m.GetParameters().Single().ParameterType);

        // A reference, the mention of one or an emoji named by one: all are snowflakes of the run. A date, a captured array and a
        // permission mask are no secret either.
        Assert.Equal(
            [typeof(Ref), typeof(FromNow), typeof(CapturedArray), typeof(UserMention), typeof(EmojiText), typeof(PermissionMask)],
            overloads
        );
        Assert.Contains(
            typeof(SecretRef),
            typeof(ProbeRoute).GetMethods().Where(m => m.Name == "AppendFormatted").Select(m => m.GetParameters().Single().ParameterType)
        );
    }

    [Fact]
    public void Render_NotAutomatedStep_ShowsItsReason()
    {
        var text = PlanRenderer.Render(Build(s => s.Step("7", "oauth").NotAutomated("needs a user access token")));

        Assert.Contains("7    NOT AUTOMATED: needs a user access token", text);
    }

    [Fact]
    public void Render_MessageRoute_ShowsTheDefaultAllowedMentionsAndTheOptOut()
    {
        var defaulted = PlanRenderer.Render(
            Build(s => s.Step("1", "x").Rest(HttpMethod.Post, $"/channels/{s.Unknown}/messages").Json($$"""{"content":"hi"}"""))
        );
        var kept = PlanRenderer.Render(
            Build(s =>
                s.Step("1", "x")
                    .Rest(HttpMethod.Post, $"/channels/{s.Unknown}/messages")
                    .Json($$"""{"content":"hi"}""")
                    .KeepAllowedMentions()
            )
        );

        Assert.Contains("\"allowed_mentions\":{\"parse\":[]}", defaulted);
        Assert.DoesNotContain("allowed_mentions", kept);
    }

    [Theory]
    [InlineData("""{"parent_id": "123456789012345678"}""")]
    [InlineData("""{"parent_id": 123456789012345678}""")]
    [InlineData("""{"permission_overwrites": [{"id": "123456789012345", "type": 0}]}""")]
    [InlineData("""{"a": {"b": {"c": "999999999999999999999"}}}""")]
    public void Build_LiteralIdInABody_IsAPlanError(string json)
    {
        var body = ProbeJson.FromLiteral(json);

        var error = Assert.Throws<ScenarioException>(() => Build(s => s.Step("1", "x").Rest(HttpMethod.Patch, $"/users/@me").Json(body)));

        Assert.Contains("literal ID", error.Message);
    }

    [Fact]
    public void Build_BodyWithShortNumbersAndReferences_IsAccepted()
    {
        var plan = Build(s =>
            s.Step("1", "x")
                .Rest(HttpMethod.Patch, $"/users/@me")
                .Json($$"""{"rate_limit_per_user": 21601, "nsfw": true, "name": "12345678901234", "parent_id": {{s.Unknown}} }""")
        );

        Assert.Single(plan.Steps);
    }

    [Fact]
    public void Build_CleanupOnAStepThatIsNotRest_OrBeforeItsCapture_IsAPlanError()
    {
        Assert.Throws<ScenarioException>(() =>
            Build(s => s.Step("1", "x").Wait(TimeSpan.FromSeconds(1), "w").Cleanup(HttpMethod.Delete, $"/users/@me"))
        );
        Assert.Throws<ScenarioException>(() =>
            Build(s =>
            {
                var early = s.Step("1", "early").Rest(HttpMethod.Get, $"/users/@me");
                s.Step("2", "captures").Rest(HttpMethod.Post, $"/users/@me/channels").Capture("id", out var dm);
                early.Cleanup(HttpMethod.Delete, $"/channels/{dm}");
            })
        );
    }

    [Fact]
    public void Build_CleanupMayUseTheReferenceItsOwnStepCaptures()
    {
        var plan = Build(s =>
            s.Step("1", "open")
                .Rest(HttpMethod.Post, $"/users/@me/channels")
                .Capture("id", out var dm)
                .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
        );

        Assert.NotNull(plan.Steps.Single().Cleanup);
        Assert.Contains("cleanup   DELETE /channels/{dm}  (once 1 succeeded)", PlanRenderer.Render(plan));
    }

    [Fact]
    public void Render_StepSelection_ShowsTheCleanupOfSelectedStepsOnly()
    {
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        Assert.DoesNotContain("{dm}  (once", PlanRenderer.Render(plan, ["5"]));
        Assert.Contains("{dm}  (once 4.a succeeded)", PlanRenderer.Render(plan, ["4"]));
    }

    [Fact]
    public void Catalog_Find_IsCaseSensitive()
    {
        var catalog = ScenarioCatalog.Default;

        Assert.NotNull(catalog.Find("UR-004"));
        Assert.Null(catalog.Find("ur-004"));
    }

    [Fact]
    public void List_PrintsTheScenarioWithItsRequirementsAndCosts()
    {
        var console = new ScriptedConsole();

        var code = Commands.OfflineCommands.List(TestServices.Create(console));

        Assert.Equal(0, code);
        Assert.Contains("UR-004", console.Text);
        Assert.Contains("requires  Channels:CH2  Guilds:G1  Users:Operator", console.Text);
        Assert.Contains("quota channels-create: 19 (", console.Text);
        Assert.Contains("(127 requests", console.Text);
    }

    [Fact]
    public void Plan_UnknownScenarioOrStep_IsRefused()
    {
        var services = TestServices.Create(new ScriptedConsole());

        Assert.Throws<Cli.ProbeRefusalException>(() => Commands.OfflineCommands.RenderPlan("UR-999", null, services));
        Assert.Throws<Cli.ProbeRefusalException>(() => Commands.OfflineCommands.RenderPlan("UR-004", ["99"], services));
    }
}
