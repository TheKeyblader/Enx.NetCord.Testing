using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The two additions of MP-UR004B to the scenario model (a body that is not JSON, a capture that only exists if the request
/// created something) and what they do to UR-004.
/// </summary>
public sealed class RawBodyAndOptionalCaptureTests
{
    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-902";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static (ScenarioRunner Runner, MemoryJournal Journal, ScriptedTransport Transport) Create(
        Func<ProbeRestRequest, ProbeRestResponse> script
    )
    {
        var journal = new MemoryJournal();
        var transport = new ScriptedTransport(script);
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            Ids.Configuration(),
            TargetPolicy.From(Ids.Configuration()),
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );
        return (runner, journal, transport);
    }

    private static RunSettings Settings(IReadOnlyList<string>? steps = null) =>
        new("101500", steps, "1.0.0+test", "none", new JsonObject { ["id"] = Ids.Bot }, Ids.Bot);

    // --- RawBody -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task RawBody_IsSentAsWritten_WithNothingAddedAndNoJsonParsing()
    {
        var (runner, journal, transport) = Create(_ =>
            Replies.Json(400, """{"code":50109,"message":"The request body contains invalid JSON."}""")
        );
        var scenario = new Inline(s =>
            s.Step("1", "malformed").Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages").RawBody("{")
        );

        await runner.RunAsync(ScenarioPlans.Build(scenario), Settings(), TestContext.Current.CancellationToken);

        // A message creation would get allowed_mentions on a JSON body: a raw body is left alone.
        Assert.Equal("{", transport.Requests.Single().Body);
        Assert.Equal("completed", journal.Of("run.end").Single()["outcome"]!.GetValue<string>());
    }

    [Fact]
    public void RawBody_IsShownByThePlanAsAJsonString_AndChangesTheHash()
    {
        var plain = ScenarioPlans.Build(new Inline(s => s.Step("1", "x").Rest(HttpMethod.Patch, $"/channels/{s.Unknown}").RawBody("{")));
        var other = ScenarioPlans.Build(new Inline(s => s.Step("1", "x").Rest(HttpMethod.Patch, $"/channels/{s.Unknown}").RawBody("[")));

        Assert.Contains("1    PATCH /channels/1  raw \"{\"", PlanRenderer.Render(plain));
        Assert.NotEqual(PlanRenderer.Hash(plain), PlanRenderer.Hash(other));
    }

    [Fact]
    public void RawBody_WithAJsonBody_OnANonRestStep_OrWithALiteralId_IsAPlanError()
    {
        var both = Assert.Throws<ScenarioException>(() =>
            ScenarioPlans.Build(
                new Inline(s => s.Step("1", "x").Rest(HttpMethod.Post, $"/users/@me/channels").Json($$"""{"a": 1}""").RawBody("{"))
            )
        );
        var wait = Assert.Throws<ScenarioException>(() =>
            ScenarioPlans.Build(new Inline(s => s.Step("1", "x").Wait(TimeSpan.FromSeconds(1), "pause").RawBody("{")))
        );
        var id = Assert.Throws<ScenarioException>(() =>
            ScenarioPlans.Build(
                new Inline(s =>
                    s.Step("1", "x").Rest(HttpMethod.Post, $"/users/@me/channels").RawBody("{\"recipient_id\":123456789012345678")
                )
            )
        );

        Assert.Contains("JSON body or a raw body", both.Message);
        Assert.Contains("only a Rest step", wait.Message);
        Assert.Contains("literal ID", id.Message);
    }

    // --- CaptureIfCreated --------------------------------------------------------------------------------------------

    private static Inline Creation() =>
        new(s =>
        {
            s.Step("1", "create with an empty name")
                .Rest(HttpMethod.Post, $"/guilds/{s.Guild("G1")}/channels")
                .Json($$"""{"name": ""}""")
                .CaptureIfCreated("id", out var created)
                .Cleanup(HttpMethod.Delete, $"/channels/{created}")
                .Expect(Expect.Status(400).Code(50035).Or("created", Expect.Status(201)));
        });

    [Fact]
    public async Task CaptureIfCreated_RefusalIsTheExpectedResult_NoFailedCaptureNoCleanup()
    {
        var (runner, journal, transport) = Create(_ =>
            Replies.FormError("name", "BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.")
        );

        await runner.RunAsync(ScenarioPlans.Build(Creation()), Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("match", journal.Of("step.end").Single()["verdict"]!.GetValue<string>());
        Assert.Empty(journal.Of("cleanup"));
        Assert.DoesNotContain(transport.Requests, r => r.Method == HttpMethod.Delete);
        Assert.DoesNotContain(journal.Of("observation"), o => o["name"]!.GetValue<string>() == "capture failed");
    }

    [Fact]
    public async Task CaptureIfCreated_WhenDiscordCreatesTheChannelAfterAll_ItIsReportedAndDeleted()
    {
        var (runner, journal, transport) = Create(request =>
            request.Method == HttpMethod.Delete ? Replies.Json(200, "{}") : Replies.Json(201, $$"""{"id":"{{Ids.Dm}}","type":0}""")
        );

        await runner.RunAsync(ScenarioPlans.Build(Creation()), Settings(), TestContext.Current.CancellationToken);

        var expectation = journal.Of("expectation").Single();
        Assert.Equal("mismatch", expectation["verdict"]!.GetValue<string>());
        Assert.Equal("created", expectation["alternative"]!.GetValue<string>());
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        Assert.Equal($"/channels/{Ids.Dm}", transport.Requests[^1].Path);
        Assert.Equal("deleted", journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task CaptureIfCreated_ACreationWithoutAnId_IsAFailedCapture_AndNothingIsDeleted()
    {
        var (runner, journal, transport) = Create(_ => Replies.Json(201, "{}"));

        await runner.RunAsync(ScenarioPlans.Build(Creation()), Settings(), TestContext.Current.CancellationToken);

        // The creation is the anticipated alternative (a mismatch, the worst verdict); the lost ID is written next to it.
        Assert.Equal("mismatch", journal.Of("step.end").Single()["verdict"]!.GetValue<string>());
        Assert.Contains(journal.Of("observation"), o => o["name"]!.GetValue<string>() == "capture failed");
        Assert.DoesNotContain(transport.Requests, r => r.Method == HttpMethod.Delete);
    }

    // --- UR-004 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Ur004_Step8_SendsTheBodyThatIsNotJson()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["8"]), TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests, r => r.Step == "8");
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("/channels/1", request.Path);
        Assert.Equal("{", request.Body);
    }

    [Fact]
    public async Task Ur004_Step11_CreatesTheVoiceChannelTheNameOfTheRun_AndDeletesItAtTheEnd()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["11"]), TestContext.Current.CancellationToken);

        var create = Assert.Single(transport.Requests, r => r.Step == "11.a");
        Assert.Equal("""{"name":"probe-ur004-voice-101500","type":2}""", create.Body);
        var patch = Assert.Single(transport.Requests, r => r.Step == "11.b");
        Assert.Equal($"/channels/{Ids.VoiceChannel}", patch.Path);
        Assert.Equal(
            [$"/channels/{Ids.VoiceChannel}", $"/channels/{Ids.TempChannel}"],
            transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
    }

    [Fact]
    public async Task Ur004_Step11_WhenTheVoiceChannelCannotBeCreated_TheTurnIntoTextIsInconclusive()
    {
        var (runner, journal, _) = Create(request =>
            request.Step == "11.a"
                ? Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
                : ScenarioRunnerTests.Conforming(request)
        );

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["11"]), TestContext.Current.CancellationToken);

        var verdicts = journal.Of("step.end").ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());
        Assert.Equal("mismatch", verdicts["11.a"]);
        Assert.Equal("inconclusive", verdicts["11.b"]);
    }

    /// <summary>Runs one step of UR-004 against a Discord that answers it with <paramref name="reply"/> and returns its only expectation.</summary>
    private static async Task<System.Text.Json.Nodes.JsonObject> ExpectationOfAsync(string step, ProbeRestResponse reply)
    {
        var (runner, journal, _) = Create(request => request.Step == step ? reply : ScenarioRunnerTests.Conforming(request));

        // The whole number is selected: 11.c needs the voice channel that 11.a creates.
        await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings([Number(step)]),
            TestContext.Current.CancellationToken
        );

        return journal.Of("expectation").Single(e => e["step"]!.GetValue<string>() == step);
    }

    private static string Number(string step) => step.Split('.')[0];

    private static async Task AssertNamedAlternativeAsync(string step, ProbeRestResponse reply, string label)
    {
        var expectation = await ExpectationOfAsync(step, reply);

        Assert.Equal("mismatch", expectation["verdict"]!.GetValue<string>());
        Assert.Equal(label, expectation["alternative"]!.GetValue<string>());
    }

    private static async Task AssertMatchAsync(string step, ProbeRestResponse reply)
    {
        var expectation = await ExpectationOfAsync(step, reply);

        Assert.Equal("match", expectation["verdict"]!.GetValue<string>());
    }

    private static ProbeRestResponse Form(string field, string code, string message) => Replies.FormError(field, code, message);

    [Fact]
    public async Task Ur004_Step2a_TheObservedListWithoutNews_IsTheExpectedAnswer_AndTheListWithNewsIsANamedAlternative()
    {
        await AssertMatchAsync("2.a", Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0,)."));
        await AssertNamedAlternativeAsync("2.a", Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 5)."), "guild with NEWS");
    }

    [Fact]
    public async Task Ur004_Step13a_TheRefusalOfAGuildWithoutNews_IsTheExpectedAnswer_AndTheConversionIsANamedAlternative()
    {
        await AssertMatchAsync("13.a", Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0,)."));
        await AssertNamedAlternativeAsync("13.a", Replies.Json(200, $$"""{"id":"{{Ids.TempChannel}}","type":5}"""), "guild with NEWS");
    }

    [Fact]
    public async Task Ur004_Step7a_TheValueOutsideTheEnumeration_IsEnumTypeCoerce_AndTheFormerAnswersAreNamedAlternatives()
    {
        await AssertMatchAsync("7.a", Form("type", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value."));
        await AssertNamedAlternativeAsync(
            "7.a",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 14, 15)."),
            "the list of the spec (the fake before PAR-ERR-03G)"
        );
        await AssertNamedAlternativeAsync(
            "7.a",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0,)."),
            "the list of what this channel may be"
        );
        await AssertNamedAlternativeAsync(
            "7.a",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 5)."),
            "the list of what this channel may be, with NEWS"
        );
    }

    [Fact]
    public async Task Ur004_Step7b_TheTypeAloneIsTheExpectedAnswer_TheFormAndTheTypeGatheredIsANamedAlternative()
    {
        const string coerce = "Value \"99\" is not a valid enum value.";
        (string Code, string Message)[] name =
        [
            ("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."),
            ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\""),
        ];

        await AssertMatchAsync("7.b", Form("type", "ENUM_TYPE_COERCE", coerce));
        await AssertNamedAlternativeAsync(
            "7.b",
            Replies.FormErrors(("name", name), ("type", [("ENUM_TYPE_COERCE", coerce)])),
            "name and type gathered"
        );
        await AssertNamedAlternativeAsync("7.b", Replies.FormErrors(("name", [name[0]])), "type judged after the form");
    }

    [Fact]
    public async Task Ur004_Step11b_TheChangeInvalidIsTheExpectedAnswer_TheListOfTheChannelIsANamedAlternative()
    {
        await AssertMatchAsync("11.b", Form("type", "CHANNEL_TYPE_CHANGE_INVALID", "This channel's type cannot be changed"));
        await AssertNamedAlternativeAsync(
            "11.b",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (2,)."),
            "the list of what this channel may be (the fake before PAR-ERR-03G)"
        );
    }

    [Fact]
    public async Task Ur004_Step12b_The50024IsTheExpectedAnswer_AndTheFormerListIsANamedAlternative()
    {
        await AssertMatchAsync("12.b", Replies.Json(400, """{"code":50024,"message":"Cannot execute action on this channel type"}"""));
        await AssertNamedAlternativeAsync(
            "12.b",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (0, 2, 4, 5, 13, 15, 16)."),
            "the list of the types the fake creates (the fake before PAR-ERR-03G)"
        );
    }

    [Fact]
    public async Task Ur004_Step10_TheConvertCodeIsTheExpectedAnswer_TheCoerceMessageIsANamedAlternative()
    {
        await AssertMatchAsync("10", Form("with_counts", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."));
        await AssertNamedAlternativeAsync(
            "10",
            Form("with_counts", "BOOLEAN_TYPE_COERCE", "Value \"maybe\" is not boolean."),
            "a coercion message (the fake before PAR-ERR-03F)"
        );
    }

    [Theory]
    [InlineData("6.a", "a number is refused (the guess before the 2nd run)")]
    [InlineData("6.d", "0 is refused")]
    public async Task Ur004_NsfwNumbersThatAreAccepted_TheRefusalIsANamedAlternative(string step, string label)
    {
        await AssertNamedAlternativeAsync(step, Form("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."), label);
    }

    [Theory]
    [InlineData("6.e", "any non-zero number is true")]
    [InlineData("6.f", "any non-zero number is true")]
    [InlineData("6.g", "1.0 is the number 1")]
    [InlineData("6.h", "any non-zero number is true")]
    public async Task Ur004_NsfwValuesThatAreRefused_AcceptanceIsANamedAlternative(string step, string label)
    {
        await AssertMatchAsync(step, Form("nsfw", "BOOLEAN_TYPE_CONVERT", "Must be either true or false."));
        await AssertNamedAlternativeAsync(step, Replies.Json(200, $$"""{"id":"{{Ids.TempChannel}}","type":0,"nsfw":true}"""), label);
    }

    [Theory]
    [InlineData("6.g", """{"nsfw":1.0}""")]
    [InlineData("6.h", """{"nsfw":1.5}""")]
    [InlineData("6.i", """{"nsfw":"true"}""")]
    [InlineData("6.f", """{"nsfw":-1}""")]
    [InlineData("7.i", """{"type":"00"}""")]
    [InlineData("7.j", """{"type":"+0"}""")]
    [InlineData("7.k", """{"type":" 0"}""")]
    [InlineData("11.c", """{"name":"","type":0}""")]
    [InlineData("11.f", """{"video_quality_mode":99}""")]
    [InlineData("14.a", """{"nsfw":"x","rate_limit_per_user":"x"}""")]
    [InlineData("14.b", """{"name":"","nsfw":"x"}""")]
    [InlineData("15.b", """{"nsfw":"false"}""")]
    [InlineData("15.c", """{"nsfw":false}""")]
    [InlineData("15.d", """{"nsfw":"True"}""")]
    [InlineData("15.e", """{"nsfw":false}""")]
    [InlineData("15.f", """{"nsfw":"1"}""")]
    [InlineData("15.g", """{"nsfw":false}""")]
    [InlineData("15.h", """{"nsfw":"yes"}""")]
    [InlineData("24.i", """{"default_sort_order":99}""")]
    [InlineData("24.j", """{"default_forum_layout":99}""")]
    [InlineData("16.a", """{"name":"","type":1}""")]
    [InlineData("16.b", """{"name":"","type":1}""")]
    [InlineData("16.d", """{"type":1}""")]
    [InlineData("16.e", """{"video_quality_mode":"x"}""")]
    [InlineData("17.a", """{"type":3}""")]
    [InlineData("17.i", """{"type":-1}""")]
    [InlineData("18.a", """{"type":true}""")]
    [InlineData("18.b", """{"type":[]}""")]
    [InlineData("18.c", """{"type":{}}""")]
    [InlineData("18.d", """{"type":99.0}""")]
    [InlineData("18.e", """{"type":1e3}""")]
    [InlineData("18.f", """{"type":4294967296}""")]
    [InlineData("18.g", """{"type":""}""")]
    [InlineData("19.a", """{"type":"-0"}""")]
    [InlineData("19.b", """{"type":" 0 "}""")]
    [InlineData("19.c", """{"type":"0_0"}""")]
    [InlineData("19.d", """{"type":"0.0"}""")]
    [InlineData("20.a", """{"name":"probe-ur004-type-3-101500","type":3}""")]
    [InlineData("20.d", """{"name":"probe-ur004-type-21-101500","type":21}""")]
    [InlineData("21.a", """{"default_auto_archive_duration":99}""")]
    [InlineData("21.b", """{"default_sort_order":99}""")]
    [InlineData("21.c", """{"default_forum_layout":99}""")]
    [InlineData("23", """{"name":"","rate_limit_per_user":"x"}""")]
    [InlineData("24.b", """{"type":0}""")]
    public async Task Ur004_TheNewSteps_SendTheBodyExactlyAsWritten(string step, string body)
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings([Number(step)]),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(body, Assert.Single(transport.Requests, r => r.Step == step).Body);
    }

    [Fact]
    public async Task Ur004_Step6j_TheConversionAloneIsExpected_TheGatheredAnswerIsANamedAlternative()
    {
        const string coerce = "Value \"x\" is not int.";

        await AssertMatchAsync("6.j", Replies.FormErrors(("rate_limit_per_user", [("NUMBER_TYPE_COERCE", coerce)])));
        await AssertNamedAlternativeAsync(
            "6.j",
            Replies.FormErrors(
                ("name", [("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length.")]),
                ("rate_limit_per_user", [("NUMBER_TYPE_COERCE", coerce)])
            ),
            "name and conversion gathered (the fake before PAR-ERR-03H)"
        );
    }

    [Theory]
    [InlineData(
        "6.i",
        "nsfw",
        "BOOLEAN_TYPE_CONVERT",
        "Must be either true or false.",
        "the text is refused (the fake before PAR-ERR-03H)"
    )]
    [InlineData(
        "7.c",
        "type",
        "ENUM_TYPE_COERCE",
        "Value \"x\" is not a valid enum value.",
        "not an enum value (the fake before PAR-ERR-03H)"
    )]
    [InlineData(
        "7.d",
        "type",
        "BASE_TYPE_CHOICES",
        "Value must be one of (0,).",
        "the list of what this channel may be (the fake before PAR-ERR-03H)"
    )]
    [InlineData("7.e", "type", "ENUM_TYPE_COERCE", "Value \"11\" is not a valid enum value.", "outside the enumeration")]
    [InlineData(
        "7.f",
        "type",
        "ENUM_TYPE_COERCE",
        "Value \"21\" is not a valid enum value.",
        "outside the enumeration (the fake before PAR-ERR-03H)"
    )]
    [InlineData("7.g", "type", "BASE_TYPE_CHOICES", "Value must be one of (0, 5).", "guild with NEWS")]
    [InlineData(
        "7.j",
        "type",
        "ENUM_TYPE_COERCE",
        "Value \"+0\" is not a valid enum value.",
        "a sign is refused (the fake before PAR-ERR-03H)"
    )]
    [InlineData(
        "7.k",
        "type",
        "ENUM_TYPE_COERCE",
        "Value \" 0\" is not a valid enum value.",
        "a space is refused (the fake before PAR-ERR-03H)"
    )]
    [InlineData(
        "11.f",
        "video_quality_mode",
        "BASE_TYPE_CHOICES",
        "Value must be one of (1, 2).",
        "the restricted list (the fake before PAR-ERR-03H)"
    )]
    [InlineData(
        "16.d",
        "type",
        "CHANNEL_TYPE_CHANGE_INVALID",
        "This channel's type cannot be changed",
        "the type cannot be changed (the fake before PAR-ERR-03H)"
    )]
    [InlineData("18.d", "type", "NUMBER_TYPE_COERCE", "Value \"99\" is not int32.", "the value is quoted differently")]
    [InlineData(
        "21.a",
        "default_auto_archive_duration",
        "ENUM_TYPE_COERCE",
        "Value \"99\" is not a valid enum value.",
        "an enumeration like type"
    )]
    [InlineData("24.b", "type", "BASE_TYPE_CHOICES", "Value must be one of (4,).", "the list of what this channel may be")]
    [InlineData(
        "17.b",
        "type",
        "BASE_TYPE_CHOICES",
        "Value must be one of (0, 5).",
        "in the enumeration, refused for this channel, guild with NEWS"
    )]
    [InlineData("17.e", "type", "ENUM_TYPE_COERCE", "Value \"16\" is not a valid enum value.", "outside the enumeration")]
    public async Task Ur004_AFormerOrOtherAnswerOfAField_IsANamedAlternative(
        string step,
        string field,
        string code,
        string message,
        string label
    )
    {
        await AssertNamedAlternativeAsync(step, Form(field, code, message), label);
    }

    [Fact]
    public async Task Ur004_Step22b_TheCutAndTheGatheredAnswersOfAnEnumCoerceAreNamedAlternatives()
    {
        var level = ("verification_level", new[] { ("ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value.") });
        var name = ("name", new[] { ("BASE_TYPE_BAD_LENGTH", "Must be between 2 and 100 in length.") });

        await AssertNamedAlternativeAsync(
            "22.b",
            Replies.FormErrors(level),
            "an enumeration like type: the conversion error cuts the validation"
        );
        await AssertNamedAlternativeAsync("22.b", Replies.FormErrors(level, name), "an enumeration like type, gathered with the name");
    }

    [Fact]
    public async Task Ur004_Step22b_AnAcceptedPatchOfTheGuild_IsNamedForTheHandRestoration()
    {
        await AssertNamedAlternativeAsync("22.b", Replies.Json(200, "{}"), "the guild was changed: put it back by hand");
    }

    [Fact]
    public async Task Ur004_Step24g_TheObservedRefusalOfAMediaChannelIsExpected_AndItsCreationIsANamedAlternative()
    {
        await AssertMatchAsync("24.g", Replies.Json(400, """{"message":"Cannot execute action on this channel type","code":50024}"""));
        await AssertNamedAlternativeAsync(
            "24.g",
            Replies.Json(201, $$"""{"id":"{{Ids.Dm}}","type":16}"""),
            "the media channel is created (the fake creates it in any guild)"
        );
    }

    [Theory]
    [InlineData("20.b")]
    [InlineData("23")]
    [InlineData("24.c")]
    public async Task Ur004_ACreationOfTheLaterSteps_ThatDiscordAccepts_IsDeletedAtTheEnd(string step)
    {
        var (runner, _, transport) = Create(request =>
            request.Step == step ? Replies.Json(201, $$"""{"id":"{{Ids.Dm}}","type":13}""") : ScenarioRunnerTests.Conforming(request)
        );

        await runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings([Number(step)]),
            TestContext.Current.CancellationToken
        );

        Assert.Contains(transport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/channels/{Ids.Dm}");
    }

    [Theory]
    [InlineData("7.c", "NUMBER_TYPE_COERCE", "Value \"x\" is not int.", "another error on type")]
    [InlineData(
        "7.f",
        "ENUM_TYPE_COERCE",
        "Value \"21\" is not a valid enum value.",
        "outside the enumeration (the fake before PAR-ERR-03H)"
    )]
    public async Task Ur004_TheTypesOfTheErratum_TheOtherReadingOfTheEnumerationIsANamedAlternative(
        string step,
        string code,
        string message,
        string label
    )
    {
        await AssertNamedAlternativeAsync(step, Form("type", code, message), label);
    }

    [Theory]
    [InlineData("7.h", "a string is refused", "0")]
    [InlineData("7.i", "leading zeros are refused", "00")]
    public async Task Ur004_TheDigitStringsOfTheType_TheRefusalIsANamedAlternative(string step, string label, string shown)
    {
        await AssertMatchAsync(step, Replies.Json(200, $$"""{"id":"{{Ids.TempChannel}}","type":0}"""));
        await AssertNamedAlternativeAsync(step, Form("type", "ENUM_TYPE_COERCE", $"Value \"{shown}\" is not a valid enum value."), label);
    }

    [Theory]
    [InlineData("7.j")]
    [InlineData("7.k")]
    [InlineData("19.a")]
    [InlineData("19.b")]
    public async Task Ur004_TheSignedOrSpacedStringsOfTheType_AreExpectedToBeRead(string step)
    {
        await AssertMatchAsync(step, Replies.Json(200, $$"""{"id":"{{Ids.TempChannel}}","type":0}"""));
    }

    [Fact]
    public async Task Ur004_Step11_TheQuestionsOnTheVoiceChannel_OtherReadingsAreNamedAlternatives()
    {
        (string Code, string Message)[] name =
        [
            ("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."),
            ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\""),
        ];
        const string changeInvalid = "This channel's type cannot be changed";

        await AssertNamedAlternativeAsync(
            "11.c",
            Replies.FormErrors(("name", [name[0]]), ("type", [("CHANNEL_TYPE_CHANGE_INVALID", changeInvalid)])),
            "type refused with the form"
        );
        await AssertNamedAlternativeAsync("11.c", Form("type", "CHANNEL_TYPE_CHANGE_INVALID", changeInvalid), "type refused alone");
        await AssertNamedAlternativeAsync(
            "11.d",
            Form("type", "CHANNEL_TYPE_CHANGE_INVALID", changeInvalid),
            "even its own type is refused"
        );
        await AssertNamedAlternativeAsync(
            "11.e",
            Form("type", "BASE_TYPE_CHOICES", "Value must be one of (2,)."),
            "the list of what this channel may be"
        );
    }

    [Fact]
    public async Task Ur004_Step12_TheOrderOfTheCreationErrors_OtherReadingsAreNamedAlternatives()
    {
        (string Code, string Message)[] name =
        [
            ("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."),
            ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\""),
        ];
        const string coerce = "Value \"99\" is not a valid enum value.";
        var cannotExecute = Replies.Json(400, """{"code":50024,"message":"Cannot execute action on this channel type"}""");

        await AssertNamedAlternativeAsync("12.d", cannotExecute, "the channel cannot be created");
        await AssertNamedAlternativeAsync(
            "12.e",
            Replies.FormErrors(("name", name), ("type", [("ENUM_TYPE_COERCE", coerce)])),
            "name and type gathered"
        );
        await AssertNamedAlternativeAsync("12.f", cannotExecute, "the type is refused before the form");
        await AssertNamedAlternativeAsync(
            "12.g",
            Form("type", "ENUM_TYPE_COERCE", "Value \"1\" is not a valid enum value."),
            "type 1 is outside the enumeration"
        );
    }

    [Fact]
    public async Task Ur004_Step10_TheOtherRoutesWithABooleanQuery_AreAskedWithTheSameValue()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["10"]), TestContext.Current.CancellationToken);

        var guilds = Assert.Single(transport.Requests, r => r.Step == "10.b");
        Assert.Equal(HttpMethod.Get, guilds.Method);
        Assert.Equal("/users/@me/guilds", guilds.Path);
        Assert.Equal([new KeyValuePair<string, string>("with_counts", "maybe")], guilds.Query);
        var commands = Assert.Single(transport.Requests, r => r.Step == "10.c");
        Assert.Equal(HttpMethod.Get, commands.Method);
        Assert.Equal($"/applications/{Ids.App}/commands", commands.Path);
        Assert.Equal([new KeyValuePair<string, string>("with_localizations", "maybe")], commands.Query);
    }

    [Fact]
    public async Task Ur004_Step5_ATypeErrorGatheredWithTheForm_IsANamedAlternative_NotAMatch()
    {
        var (runner, journal, _) = Create(request =>
            request.Step == "5"
                ? Replies.FormErrors(
                    (
                        "name",
                        [
                            ("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."),
                            ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\""),
                        ]
                    ),
                    ("rate_limit_per_user", [("NUMBER_TYPE_MIN", "m")]),
                    ("type", [("BASE_TYPE_CHOICES", "Value must be one of (0, 5).")])
                )
                : ScenarioRunnerTests.Conforming(request)
        );

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["5"]), TestContext.Current.CancellationToken);

        var expectation = journal.Of("expectation").Single();
        Assert.Equal("mismatch", expectation["verdict"]!.GetValue<string>());
        Assert.Equal("type gathered with the form", expectation["alternative"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ur004_Step12_ACreationThatSucceeds_IsDeletedAtTheEnd_AndTheRefusalsLeaveNothing()
    {
        var (okRunner, _, okTransport) = Create(request =>
            request.Step == "12.b" ? Replies.Json(201, $$"""{"id":"{{Ids.Dm}}","type":14}""") : ScenarioRunnerTests.Conforming(request)
        );
        var (refusedRunner, _, refusedTransport) = Create(ScenarioRunnerTests.Conforming);
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        await okRunner.RunAsync(plan, Settings(["12"]), TestContext.Current.CancellationToken);
        await refusedRunner.RunAsync(plan, Settings(["12"]), TestContext.Current.CancellationToken);

        Assert.Contains(okTransport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/channels/{Ids.Dm}");
        Assert.Equal(
            [$"/channels/{Ids.TempChannel}"],
            refusedTransport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
    }

    [Theory]
    [InlineData("12.d")]
    [InlineData("12.e")]
    [InlineData("12.f")]
    [InlineData("12.g")]
    public async Task Ur004_Step12_AnUnexpected201OfTheCreationSteps_IsDeletedAtTheEnd(string step)
    {
        var (runner, journal, transport) = Create(request =>
            request.Step == step ? Replies.Json(201, $$"""{"id":"{{Ids.Dm}}","type":0}""") : ScenarioRunnerTests.Conforming(request)
        );

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["12"]), TestContext.Current.CancellationToken);

        // The created channel is deleted, then the temporary channel; the other creations were refused and leave nothing.
        Assert.Equal(
            [$"/channels/{Ids.Dm}", $"/channels/{Ids.TempChannel}"],
            transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
        var expectation = journal.Of("expectation").Single(e => e["step"]!.GetValue<string>() == step);
        Assert.Equal("mismatch", expectation["verdict"]!.GetValue<string>());
        Assert.Equal("deleted", journal.Of("cleanup").First()["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ur004_Step12c_IsNotAutomated_AndSendsNothing()
    {
        var (runner, journal, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["12.c"]), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(transport.Requests, r => r.Step == "12.c");
        var end = journal.Of("step.end").Single();
        Assert.Equal("inconclusive", end["verdict"]!.GetValue<string>());
        Assert.Contains("group DM", end["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ur004_Step10_SendsTheInvalidBooleanInTheQuery()
    {
        var (runner, _, transport) = Create(ScenarioRunnerTests.Conforming);

        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["10"]), TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests, r => r.Step == "10");
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/guilds/{Ids.G1}", request.Path);
        Assert.Equal([new KeyValuePair<string, string>("with_counts", "maybe")], request.Query);
    }
}
