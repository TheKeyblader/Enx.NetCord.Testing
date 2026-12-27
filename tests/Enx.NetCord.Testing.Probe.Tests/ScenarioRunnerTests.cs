using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class ScenarioRunnerTests
{
    private static readonly (string Code, string Message)[] EmptyName =
    [
        ("BASE_TYPE_BAD_LENGTH", "Must be between 1 and 100 in length."),
        ("CHANNEL_NAME_INVALID", "Channel name cannot be \"\""),
    ];

    private const string MustBeBoolean = "Must be either true or false.";

    private static ProbeRestResponse EnumCoerce(string shown) =>
        Replies.FormError("type", "ENUM_TYPE_COERCE", $"Value \"{shown}\" is not a valid enum value.");

    private static ProbeRestResponse NotChangeable() =>
        Replies.FormError("type", "CHANNEL_TYPE_CHANGE_INVALID", "This channel's type cannot be changed");

    private static ProbeRestResponse CannotExecute() =>
        Replies.Json(400, """{"code":50024,"message":"Cannot execute action on this channel type"}""");

    private static ProbeRestResponse ChannelOfType(string id, int type) =>
        Replies.Json(200, $$"""{"id":"{{id}}","type":{{type}},"nsfw":false}""");

    private static ProbeRestResponse Nsfw(bool value) =>
        Replies.Json(200, $$"""{"id":"{{Ids.TempChannel}}","type":0,"nsfw":{{(value ? "true" : "false")}}}""");

    private const string GuildTypeList = "Value must be one of (0, 2, 4, 5, 6, 13, 14, 15, 16, 21).";

    private static ProbeRestResponse ListOfTen() => Replies.FormError("type", "BASE_TYPE_CHOICES", GuildTypeList);

    /// <summary>The steps MP-UR004E and MP-UR004D added (14 and later), which a partial rerun selects alone.</summary>
    internal static readonly string[] LaterSteps = ["14", "15", "16", "17", "18", "19", "20", "21", "22", "23", "24"];

    private static bool IsLater(string step) => LaterSteps.Contains(step.Split('.')[0]);

    /// <summary>
    /// The answers the scenario expects of UR-004: the fake's (after PAR-ERR-03H). Steps 1 to 13 are written by hand, the step
    /// number saying which question is asked; the later steps are answered by their main expectation (<see cref="PlanReplica"/>).
    /// </summary>
    internal static ProbeRestResponse Conforming(ProbeRestRequest request)
    {
        var body = request.Body ?? string.Empty;
        var path = request.Path;
        // The replica keeps one error per field, and these steps expect two on the name.
        if (request.Step is "16.a" or "16.b")
        {
            return Replies.FormErrors(("name", EmptyName), ("type", [("BASE_TYPE_CHOICES", GuildTypeList)]));
        }

        if (!request.IsCleanup && IsLater(request.Step))
        {
            return new PlanReplica(ScenarioPlans.Build(new Ur004PatchChannel()), Ids.Configuration()).Answer(request);
        }

        if (request.Method == HttpMethod.Post && path == $"/guilds/{Ids.G1}/channels")
        {
            return request.Step switch
            {
                "11.a" => Replies.Json(201, $$"""{"id":"{{Ids.VoiceChannel}}","type":2}"""),
                "12.a" or "12.f" => Replies.FormErrors(("name", EmptyName)),
                "12.b" => CannotExecute(),
                "12.g" => ListOfTen(),
                "12.d" or "12.e" => EnumCoerce("99"),
                _ => Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}","type":0}"""),
            };
        }

        if (request.Method == HttpMethod.Delete)
        {
            return Replies.Json(200, "{}");
        }

        if (request.Method == HttpMethod.Post && path == "/users/@me/channels")
        {
            return Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1,"recipients":[{"id":"{{Ids.Operator}}"}]}""");
        }

        if (path == $"/channels/{Ids.Dm}")
        {
            return Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1}""");
        }

        if (path == "/channels/1")
        {
            return Replies.Json(404, """{"code":10003,"message":"Unknown Channel"}""");
        }

        if (path == $"/channels/{Ids.CH2}")
        {
            return Replies.Json(403, """{"code":50001,"message":"Missing Access"}""");
        }

        return request.Step switch
        {
            "1.d" or "6.e" or "6.f" or "6.g" or "6.h" => Replies.FormError("nsfw", "BOOLEAN_TYPE_CONVERT", MustBeBoolean),
            "2.a" or "7.f" or "7.g" or "13.a" => Replies.FormError("type", "BASE_TYPE_CHOICES", "Value must be one of (0,)."),
            "7.d" or "7.e" => ListOfTen(),
            "2.b" => Replies.FormError("parent_id", "CHANNEL_PARENT_INVALID", "Category does not exist"),
            "5" => Replies.FormErrors(
                ("name", EmptyName),
                ("rate_limit_per_user", [("NUMBER_TYPE_MIN", "int value should be greater than or equal to 0.")])
            ),
            "6.a" or "6.i" => Nsfw(true),
            "6.b" or "6.c" or "11.c" => Replies.FormErrors(("name", EmptyName)),
            "6.d" => Nsfw(false),
            "6.j" => Replies.FormError("rate_limit_per_user", "NUMBER_TYPE_COERCE", "Value \"x\" is not int."),
            "7.a" or "7.b" => EnumCoerce("99"),
            "7.c" => Replies.FormError("type", "NUMBER_TYPE_COERCE", "Value \"x\" is not int32."),
            "7.h" or "7.i" or "7.j" or "7.k" => ChannelOfType(Ids.TempChannel, 0),
            "10" or "10.b" => Replies.FormError("with_counts", "BOOLEAN_TYPE_CONVERT", MustBeBoolean),
            "10.c" => Replies.FormError("with_localizations", "BOOLEAN_TYPE_CONVERT", MustBeBoolean),
            "11.b" or "11.e" => NotChangeable(),
            "11.d" => ChannelOfType(Ids.VoiceChannel, 2),
            "11.f" => Replies.FormError("video_quality_mode", "ENUM_TYPE_COERCE", "Value \"99\" is not a valid enum value."),
            "13.b" => ChannelOfType(Ids.TempChannel, 0),
            _ when body.Contains("-1") => Replies.FormError(
                "rate_limit_per_user",
                "NUMBER_TYPE_MIN",
                "int value should be greater than or equal to 0."
            ),
            _ when body.Contains("21601") => Replies.FormError(
                "rate_limit_per_user",
                "NUMBER_TYPE_MAX",
                "int value should be less than or equal to 21600."
            ),
            _ when body.Contains("\"rate_limit_per_user\":\"x\"") => Replies.FormError(
                "rate_limit_per_user",
                "NUMBER_TYPE_COERCE",
                "Value \"x\" is not int."
            ),
            _ => Replies.Json(400, """{"code":0}"""),
        };
    }

    private sealed record Harness(
        ScenarioRunner Runner,
        MemoryJournal Journal,
        ScriptedTransport Transport,
        TargetPolicy Policy,
        Redactor Redactor
    );

    private static Harness Create(Func<ProbeRestRequest, ProbeRestResponse> script)
    {
        var journal = new MemoryJournal();
        var transport = new ScriptedTransport(script);
        var policy = TargetPolicy.From(Ids.Configuration());
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            Ids.Configuration(),
            policy,
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );
        return new Harness(runner, journal, transport, policy, journal.Redactor);
    }

    private static RunSettings Settings(IReadOnlyList<string>? steps = null) =>
        new(
            "101500",
            steps,
            "1.0.0+test",
            "quota channels-create: 19 (no documented limit: Discord may rate-limit the creation of channels in a guild) (127 requests, about 64 s, 0 IDENTIFY)",
            new JsonObject { ["id"] = Ids.Bot, ["username"] = "probe-bot" },
            Ids.Bot
        );

    private static IEnumerable<string> Verdicts(Harness harness) =>
        harness.Journal.Of("step.end").Select(e => e["verdict"]!.GetValue<string>());

    [Fact]
    public async Task RunAsync_Ur004AgainstAConformingDiscord_EveryStepMatchesAndEverythingIsCleanedUp()
    {
        var harness = Create(Conforming);
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        var outcome = await harness.Runner.RunAsync(plan, Settings(), TestContext.Current.CancellationToken);

        Assert.True(outcome.Completed);

        // Every step matches, but 12.c, which the tool cannot perform (a bot has no group DM), and 24.h, whose media channel the
        // bot cannot create (24.g).
        string[] unperformed = ["12.c", "24.h"];
        var verdicts = harness
            .Journal.Of("step.end")
            .ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());
        Assert.All(unperformed, step => Assert.Equal("inconclusive", verdicts[step]));
        Assert.All(verdicts.Where(v => !unperformed.Contains(v.Key)), v => Assert.True(v.Value is "match", $"step {v.Key}: {v.Value}"));
        Assert.Equal(plan.Steps.Count - 2, outcome.Counts["match"]);
        Assert.Equal(2, outcome.Counts["inconclusive"]);
        Assert.Empty(outcome.CleanupFailures);

        // Reverse order of creation: the channels of steps 24 and 16, the voice channel, the DM, the temporary channel. The
        // creations that Discord refused left nothing to delete, the media channel of 24.g among them.
        var cleanups = harness.Journal.Of("cleanup");
        Assert.Equal(
            [
                "/channels/{forum}",
                "/channels/{stage}",
                "/channels/{category}",
                "/channels/{voiceOfTen}",
                "/channels/{voice}",
                "/channels/{dm}",
                "{channel}",
            ],
            cleanups.Select(c => c["resource"]!.GetValue<string>())
        );
        Assert.All(cleanups, c => Assert.Equal("deleted", c["outcome"]!.GetValue<string>()));
        Assert.Equal($"/channels/{Ids.VoiceChannel}", harness.Transport.Requests[^3].Path);
        Assert.Equal($"/channels/{Ids.Dm}", harness.Transport.Requests[^2].Path);
        Assert.Equal(HttpMethod.Delete, harness.Transport.Requests[^1].Method);
        Assert.Equal($"/channels/{Ids.TempChannel}", harness.Transport.Requests[^1].Path);
        Assert.True(harness.Transport.Requests[^1].IsCleanup);
        Assert.Equal("run.end", harness.Journal.Entries[^1]["kind"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_Ur004_TheLaterStepsRunAlone_AndCreateWhatTheyNeed()
    {
        var harness = Create(Conforming);

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(LaterSteps),
            TestContext.Current.CancellationToken
        );

        Assert.True(outcome.Completed);
        // All but 24.h, whose media channel the bot cannot create (24.g).
        Assert.Equal(harness.Journal.Of("step.start").Count() - 1, outcome.Counts["match"]);
        Assert.Equal(1, outcome.Counts["inconclusive"]);
        Assert.Empty(outcome.CleanupFailures);

        // Neither the DM of step 4 nor the voice channel of step 11 is needed, and the invalid PATCH of the guild restores nothing.
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path == "/users/@me/channels");
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Step == "cleanup" && r.Method != HttpMethod.Delete);
        Assert.Equal("""{"name":"x","verification_level":99}""", Assert.Single(harness.Transport.Requests, r => r.Step == "22.b").Body);
    }

    [Fact]
    public async Task RunAsync_Ur004_UsesTheTemporaryChannelInsteadOfCh1AndNeverTouchesCh1()
    {
        var harness = Create(Conforming);

        await harness.Runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(harness.Transport.Requests, r => r.Path.Contains(Ids.CH1, StringComparison.Ordinal));
        var setup = harness.Transport.Requests[0];
        Assert.Equal($"/guilds/{Ids.G1}/channels", setup.Path);
        Assert.Equal("""{"name":"probe-ur004-101500","type":0}""", setup.Body);
        Assert.Contains(harness.Transport.Requests, r => r.Path == $"/channels/{Ids.CH2}");
        Assert.Contains(harness.Transport.Requests, r => r.Path == "/channels/1");
    }

    [Fact]
    public async Task RunAsync_Ur004_JournalStartCarriesPlanHashAliasesAndBot_AndSecretsStayOut()
    {
        var harness = Create(Conforming);
        var plan = ScenarioPlans.Build(new Ur004PatchChannel());

        await harness.Runner.RunAsync(plan, Settings(), TestContext.Current.CancellationToken);

        var start = harness.Journal.Of("run.start").Single();
        Assert.Equal(Plan.PlanRenderer.Hash(plan), start["plan_hash"]!.GetValue<string>());
        Assert.Equal("UR-004", start["scenario"]!.GetValue<string>());
        Assert.Equal("1.0.0+test", start["tool_version"]!.GetValue<string>());
        Assert.Equal(Ids.G1, start["aliases"]!["$G1"]!.GetValue<string>());
        Assert.Equal(Ids.App, start["aliases"]!["$APP"]!.GetValue<string>());
        Assert.Equal("$CH1 -> {channel}", start["replaces"]![0]!.GetValue<string>());
        Assert.Equal("probe-bot", start["bot"]!["username"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_DifferentAnswer_IsAMismatchThatNamesTheAlternativeAndTheEvidence()
    {
        var harness = Create(request =>
            request.Path == $"/channels/{Ids.CH2}"
                ? Replies.Json(400, """{"message":"Invalid Form Body","code":50035,"errors":{}}""", seq: 42)
                : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["3"]),
            TestContext.Current.CancellationToken
        );

        var differing = harness.Journal.Of("expectation").Single(e => e["verdict"]!.GetValue<string>() == "mismatch");
        Assert.Equal("3.b", differing["step"]!.GetValue<string>());
        Assert.Equal("structure checked first", differing["alternative"]!.GetValue<string>());
        Assert.Equal(42, differing["evidence"]![0]!.GetValue<int>());
        Assert.Equal(1, outcome.Counts["mismatch"]);
        Assert.Equal(1, outcome.Counts["match"]);
    }

    [Fact]
    public async Task RunAsync_StepsSelection_RunsOnlyThoseStepsButStillSetsUpAndCleansUp()
    {
        var harness = Create(Conforming);

        await harness.Runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["2"]), TestContext.Current.CancellationToken);

        Assert.Equal(["2.a", "2.b"], harness.Journal.Of("step.start").Select(e => e["step"]!.GetValue<string>()));
        Assert.Equal(["POST", "PATCH", "PATCH", "DELETE"], harness.Transport.Requests.Select(r => r.Method.Method));
    }

    [Fact]
    public async Task RunAsync_FailedCapture_MakesTheDependentStepInconclusive_AndOthersContinue()
    {
        var harness = Create(request =>
            request.Path == "/users/@me/channels"
                ? Replies.Json(403, """{"code":50007,"message":"Cannot send messages to this user"}""")
                : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["4", "5"]),
            TestContext.Current.CancellationToken
        );

        var verdicts = harness
            .Journal.Of("step.end")
            .ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());
        Assert.Equal("mismatch", verdicts["4.a"]);
        Assert.Equal("inconclusive", verdicts["4.b"]);
        Assert.Equal("match", verdicts["5"]);
        var reason = harness.Journal.Of("step.end").Single(e => e["step"]!.GetValue<string>() == "4.b")["reason"]!.GetValue<string>();
        Assert.Contains("{dm}", reason);
        Assert.True(outcome.Completed);
    }

    [Fact]
    public async Task RunAsync_SetupFails_EveryStepThatNeedsTheChannelIsInconclusive_NothingToCleanUp()
    {
        var harness = Create(request =>
            request.Method == HttpMethod.Post
            && request.Path.EndsWith("/channels", StringComparison.Ordinal)
            && request.Path.StartsWith("/guilds", StringComparison.Ordinal)
                ? Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
                : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["1", "3"]),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(4, outcome.Counts["inconclusive"]);
        Assert.Empty(harness.Journal.Of("cleanup"));
        Assert.Equal("failed", harness.Journal.Of("setup").Single()["outcome"]!.GetValue<string>());
        Assert.DoesNotContain(harness.Transport.Requests, r => r.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task RunAsync_GuardRefusal_IsInconclusiveWithTheReason()
    {
        var harness = Create(request =>
            request.Path == $"/channels/{Ids.CH2}"
                ? ProbeRestResponse.Failed(RestFailure.Refused, "the ID at '/channels/<id>' is not allowed")
                : Conforming(request)
        );

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["3.b"]),
            TestContext.Current.CancellationToken
        );

        var step = harness.Journal.Of("step.end").Single();
        Assert.Equal("inconclusive", step["verdict"]!.GetValue<string>());
        Assert.Contains("not allowed", step["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_ServerErrorThatIsNotAnticipated_IsInconclusive_NotAMismatch()
    {
        var harness = Create(request =>
            request.Path == $"/channels/{Ids.CH2}" ? Replies.Json(502, """{"message":"bad gateway"}""") : Conforming(request)
        );

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["3.b"]),
            TestContext.Current.CancellationToken
        );

        var step = harness.Journal.Of("step.end").Single();
        Assert.Equal("inconclusive", step["verdict"]!.GetValue<string>());
        Assert.Contains("server error 502", step["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_RateLimitedStep_IsInconclusive()
    {
        var harness = Create(request =>
            request.Path == $"/channels/{Ids.CH2}"
                ? ProbeRestResponse.Failed(RestFailure.RateLimited, "still a 429 after 4 attempts", 4, 429)
                : Conforming(request)
        );

        await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["3.b"]),
            TestContext.Current.CancellationToken
        );

        Assert.Equal("inconclusive", harness.Journal.Of("step.end").Single()["verdict"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_AbortInTheMiddle_StopsTheRunButStillDeletesTheTemporaryChannel()
    {
        var harness = Create(request =>
            request.Path.EndsWith("/channels/" + Ids.TempChannel, StringComparison.Ordinal)
            && request.Method == HttpMethod.Patch
            && request.Body!.Contains("21601")
                ? throw new ProbeAbortException("a 401 on a route authenticated by the bot token")
                : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(),
            TestContext.Current.CancellationToken
        );

        Assert.False(outcome.Completed);
        Assert.Contains("401", outcome.AbortReason);
        Assert.Equal(HttpMethod.Delete, harness.Transport.Requests[^1].Method);
        Assert.Equal("deleted", harness.Journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
        var end = harness.Journal.Of("run.end").Single();
        Assert.Equal("aborted", end["outcome"]!.GetValue<string>());
        Assert.Equal(1, end["verdicts"]!["match"]!.GetValue<int>());
    }

    [Fact]
    public async Task RunAsync_Cancellation_StillRunsTheCleanup()
    {
        using var cancellation = new CancellationTokenSource();
        var harness = Create(request =>
        {
            if (request.Path == $"/channels/{Ids.TempChannel}" && request.Method == HttpMethod.Patch)
            {
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }

            return Conforming(request);
        });

        var outcome = await harness.Runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(), cancellation.Token);

        Assert.False(outcome.Completed);
        Assert.Equal("interrupted by the user", outcome.AbortReason);
        Assert.Equal(HttpMethod.Delete, harness.Transport.Requests[^1].Method);
    }

    [Fact]
    public async Task RunAsync_CleanupThatFails_IsWrittenWithTheManualGesture()
    {
        var harness = Create(request =>
            request.Method == HttpMethod.Delete
                ? Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
                : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        var gesture = Assert.Single(outcome.CleanupFailures);
        Assert.Contains("{channel}", gesture);
        Assert.Contains("probe-…-101500", gesture);
        Assert.Equal("failed", harness.Journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
        Assert.Equal(gesture, harness.Journal.Of("run.end").Single()["leftovers"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_ChannelAlreadyGoneAtCleanup_IsNotAFailure()
    {
        var harness = Create(request =>
            request.Method == HttpMethod.Delete ? Replies.Json(404, """{"code":10003,"message":"Unknown Channel"}""") : Conforming(request)
        );

        var outcome = await harness.Runner.RunAsync(
            ScenarioPlans.Build(new Ur004PatchChannel()),
            Settings(["5"]),
            TestContext.Current.CancellationToken
        );

        Assert.Empty(outcome.CleanupFailures);
        Assert.Equal("already-gone", harness.Journal.Of("cleanup").Single()["outcome"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_Capture_AllowsTheCapturedIdAsAFollowingTarget()
    {
        var harness = Create(Conforming);

        await harness.Runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["4"]), TestContext.Current.CancellationToken);

        Assert.Contains(harness.Transport.Requests, r => r.Path == $"/channels/{Ids.Dm}");
        harness.Policy.Check(HttpMethod.Get, $"/channels/{Ids.Dm}", null);
        var resource = harness.Journal.Of("resource").Single(e => e["alias"]!.GetValue<string>() == "{dm}");
        Assert.Equal(Ids.Dm, resource["id"]!.GetValue<string>());
        Assert.False(resource["created"]!.GetValue<bool>());
    }

    [Fact]
    public async Task RunAsync_ObservedValues_AreRecordedAsObservations()
    {
        var harness = Create(Conforming);

        await harness.Runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), Settings(["2"]), TestContext.Current.CancellationToken);

        var observation = harness.Journal.Of("observation").First();
        Assert.Equal("type error message", observation["name"]!.GetValue<string>());
        Assert.Equal("Value must be one of (0,).", observation["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_NotAutomatedAndWaitSteps_AreInconclusiveAndObservedRespectively()
    {
        var harness = Create(Conforming);
        var scenario = new Inline(s =>
        {
            s.Step("1", "needs a user token").NotAutomated("an OAuth2 user token is required");
            s.Step("2", "wait").Wait(TimeSpan.FromMilliseconds(10), "pause");
        });
        var time = new FakeTimeProvider();
        var runner = new ScenarioRunner(
            harness.Transport,
            harness.Journal.Writer,
            Ids.Configuration(),
            harness.Policy,
            harness.Redactor,
            new InvalidResponseBudget(),
            time,
            _ => { }
        );

        var task = runner.RunAsync(ScenarioPlans.Build(scenario), Settings(), TestContext.Current.CancellationToken);
        var outcome = await time.CompleteAsync(task);

        Assert.Equal(["inconclusive", "observed"], Verdicts(harness));
        Assert.Equal(1, outcome.Counts["inconclusive"]);
        Assert.Contains("not automated", harness.Journal.Of("step.end")[0]["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task RunAsync_MessageRequest_CarriesTheDefaultAllowedMentions()
    {
        var harness = Create(_ => Replies.Json(200, "{}"));
        var scenario = new Inline(s =>
            s.Step("1", "post").Rest(HttpMethod.Post, $"/channels/{s.Channel("CH1")}/messages").Json($$"""{"content":"hi"}""")
        );

        await harness.Runner.RunAsync(ScenarioPlans.Build(scenario), Settings(), TestContext.Current.CancellationToken);

        Assert.Equal("""{"content":"hi","allowed_mentions":{"parse":[]}}""", harness.Transport.Requests.Single().Body);
    }

    [Fact]
    public async Task RunAsync_AlteredToken_IsMaskedUnderItsOwnAliasBeforeTheRequestIsBuilt()
    {
        var token = FakeTokens.Interaction();
        var scenario = new Inline(s =>
        {
            s.Step("1", "capture").Rest(HttpMethod.Get, $"/gateway").CaptureSecret("token", "interaction-token", out var secret);
            s.Step("2", "altered followup")
                .Rest(HttpMethod.Post, $"/webhooks/{s.Application}/{secret.Altered()}", ProbeAuth.None)
                .Json($$"""{"content":"x"}""")
                .Expect(Expect.Status(401).Code(50027));
        });
        var transport = new ScriptedTransport(request =>
            request.Step == "1"
                ? Replies.Json(200, $$"""{"token":"{{token}}"}""")
                : Replies.Json(401, """{"code":50027,"message":"Invalid Webhook Token"}""")
        );
        var journal = new MemoryJournal();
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

        await runner.RunAsync(ScenarioPlans.Build(scenario), Settings(), TestContext.Current.CancellationToken);

        var sent = transport.Requests[1];
        Assert.NotEqual($"/webhooks/{Ids.App}/{token}", sent.Path);
        Assert.StartsWith($"/webhooks/{Ids.App}/aW50ZXJhY3Rpb246", sent.Path);
        Assert.DoesNotContain(token, journal.Text);
        Assert.Equal("/webhooks/$APP/{secret~altered}", sent.RouteTemplate);
        Assert.False(sent.Path.EndsWith(token[^4..], StringComparison.Ordinal));
    }

    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-901";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }
}
