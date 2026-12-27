using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class SummaryTests
{
    private static async Task<MemoryJournal> RunAsync(Func<ProbeRestRequest, ProbeRestResponse> script, params string[] steps)
    {
        var journal = new MemoryJournal();
        var runner = new ScenarioRunner(
            new ScriptedTransport(script),
            journal.Writer,
            Ids.Configuration(),
            TargetPolicy.From(Ids.Configuration()),
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );
        var settings = new RunSettings(
            "101500",
            steps.Length == 0 ? null : steps,
            "1.0.0+abc1234",
            "none (13 requests, about 7 s, 0 IDENTIFY)"
        );
        await runner.RunAsync(ScenarioPlans.Build(new Ur004PatchChannel()), settings, TestContext.Current.CancellationToken);
        return journal;
    }

    [Fact]
    public async Task Build_ConformingRun_HasTheHeaderTheTableAndNoRawId()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming);

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("# UR-004 — PATCH /channels/{channel_id}", summary);
        Assert.Contains("- **Tool**: 1.0.0+abc1234", summary);
        Assert.Contains("- **plan_hash**: ", summary);
        Assert.Contains("- **Substitution**: $CH1 -> {channel}", summary);
        Assert.Contains("- **Outcome**: completed", summary);
        Assert.Contains("| Step | Title | Expected | Observed | Verdict |", summary);
        Assert.Contains("| 1.a | rate_limit_per_user below the minimum |", summary);
        Assert.Contains("| match |", summary);
        Assert.Contains("- {channel}: deleted", summary);
        Assert.DoesNotMatch(@"\d{17,}", summary);
        // A conforming run cannot conclude two steps: 24.h (the bot cannot create the media channel) and 12.c (not automated),
        // which the section lists once it exists.
        Assert.DoesNotContain("— mismatch:", summary);
        var differences = summary[summary.IndexOf("## Differences", StringComparison.Ordinal)..].Split("\n## ")[0];
        Assert.Contains("- **24.h** — inconclusive:", differences);
        Assert.Contains("- **12.c** — inconclusive: not automated", differences);
        Assert.Equal(3, differences.Split("- **").Length);
    }

    [Fact]
    public async Task Build_MismatchAndInconclusive_AreListedWithTheirReasonAndEvidence()
    {
        var journal = await RunAsync(
            request =>
                request.Path == $"/channels/{Ids.CH2}"
                    ? Replies.Json(400, """{"message":"Invalid Form Body","code":50035,"errors":{}}""", seq: 42)
                    : ScenarioRunnerTests.Conforming(request),
            "3",
            "4.b"
        );

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("## Differences and inconclusive steps", summary);
        Assert.Contains("- **3.b** — mismatch: observed the anticipated alternative \"structure checked first\"", summary);
        Assert.Contains("(evidence: seq 42)", summary);
        Assert.Contains("- **4.b** — inconclusive:", summary);
        Assert.Contains("(alternative \"structure checked first\")", summary);
        Assert.Contains("403, code 50001", summary);
    }

    [Fact]
    public async Task Build_KnownIdsBecomeAliases_AndTheOthersBecomePlaceholders()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "4");

        var summary = SummaryWriter.Build([
            .. journal.Text.Split('\n'),
            """{"seq":99,"kind":"observation","step":"4.b","name":"stray","value":"seen 777777777777777777"}""",
        ]);

        Assert.Contains("{dm}", summary);
        Assert.DoesNotContain(Ids.Dm, summary);
        Assert.Contains("<id>", summary);
    }

    [Fact]
    public void Build_CaptureOfAConfiguredId_KeepsTheConfiguredAlias()
    {
        var summary = SummaryWriter.Build([
            $$$"""{"seq":1,"kind":"run.start","aliases":{"$G2":"{{{Ids.G2}}}"}}""",
            $$"""{"seq":2,"kind":"resource","step":"7.run","alias":"{invited}","id":"{{Ids.G2}}","created":false}""",
            $$"""{"seq":3,"kind":"observation","step":"7.a","name":"guild","value":"{{Ids.G2}}"}""",
        ]);

        Assert.Contains("$G2", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("{invited}", summary, StringComparison.Ordinal);
    }

    private const string OperatorName = "operator_login_zz";
    private const string OperatorGlobalName = "Operator Display Zz";
    private const string AvatarHash = "a_0123456789abcdef0123456789abcdef";
    private const string StrangerId = "900000000000000009";

    private static string FullProfile(string id, string username) =>
        new JsonObject
        {
            ["id"] = id,
            ["username"] = username,
            ["discriminator"] = "0",
            ["global_name"] = OperatorGlobalName,
            ["avatar"] = AvatarHash,
            ["banner"] = "b_ffeeddccbbaa99887766554433221100",
            ["clan"] = new JsonObject { ["tag"] = "ZZZ", ["identity_guild_id"] = Ids.G1 },
            ["primary_guild"] = new JsonObject { ["tag"] = "ZZZ" },
            ["avatar_decoration_data"] = new JsonObject { ["asset"] = "a_dec0" },
            ["collectibles"] = new JsonObject { ["nameplate"] = new JsonObject { ["label"] = "x" } },
            ["display_name_styles"] = new JsonObject { ["font_id"] = 3 },
            ["public_flags"] = 0,
        }.ToJsonString();

    private static ProbeRestResponse DmWithProfiles(ProbeRestRequest request)
    {
        if (request.Method == HttpMethod.Post && request.Path == "/users/@me/channels")
        {
            return Replies.Json(
                200,
                $$"""{"id":"{{Ids.Dm}}","type":1,"last_message_id":null,"recipients":[{{FullProfile(Ids.Operator, OperatorName)}}]}"""
            );
        }

        if (request.Path == $"/channels/{Ids.Dm}")
        {
            return Replies.Json(
                200,
                $$"""{"id":"{{Ids.Dm}}","type":1,"recipients":[{{FullProfile(Ids.Operator, OperatorName)}},{{FullProfile(StrangerId, "stranger_login_yy")}}]}"""
            );
        }

        return ScenarioRunnerTests.Conforming(request);
    }

    [Fact]
    public async Task Build_RecipientsWithAFullProfile_AreReducedToTheirAlias_AndTheJournalKeepsTheConfiguredOne()
    {
        var journal = await RunAsync(DmWithProfiles, "4");
        var aliases = JsonNode.Parse(journal.Text.Split('\n').First(l => l.Contains("\"run.start\"", StringComparison.Ordinal)))![
            "aliases"
        ]!;
        Assert.Contains(OperatorName, journal.Text);
        Assert.DoesNotContain("stranger_login_yy", journal.Text);
        Assert.DoesNotContain(StrangerId, journal.Text);

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        foreach (
            var personal in new[]
            {
                OperatorName,
                "stranger_login_yy",
                OperatorGlobalName,
                AvatarHash,
                "clan",
                "primary_guild",
                "avatar_decoration_data",
                "collectibles",
                "display_name_styles",
                "banner",
                "username",
                "global_name",
            }
        )
        {
            Assert.DoesNotContain(personal, summary);
        }

        Assert.DoesNotContain(Ids.Operator, summary);
        Assert.DoesNotContain(StrangerId, summary);
        Assert.DoesNotMatch(@"\d{17,}", summary);
        Assert.Equal(Ids.Operator, aliases["$Operator"]!.GetValue<string>());

        // The two bodies stay comparable: id, type, the recipients as aliases, no name.
        Assert.Contains("\"type\":1", summary);
        Assert.Contains("\"recipients\":[\"$Operator\"]", summary);
        Assert.Contains("\"recipients\":[\"$Operator\",{\"dropped\":\"third-party\",\"ref\":\"third-party#1\"}]", summary);
        Assert.Contains("{dm}", summary);
        Assert.DoesNotContain("\"name\"", summary);
    }

    [Fact]
    public async Task Build_AnAccountOfTheConfiguration_UsesItsAlias_AndAnUnknownOneIsNumberedByFirstAppearance()
    {
        var journal = await RunAsync(DmWithProfiles, "4");

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("$Operator", summary);
        Assert.Contains("third-party#1", summary);
        Assert.DoesNotContain("third-party#2", summary);
        Assert.DoesNotContain("{user#", summary);
    }

    [Fact]
    public async Task Build_AMismatchReasonThatQuotesAProfile_IsScrubbedToo()
    {
        var journal = await RunAsync(DmWithProfiles, "4");
        var profile = FullProfile(Ids.Operator, OperatorName).Replace("\"", "\\\"", StringComparison.Ordinal);
        var quoted =
            $$"""{"seq":99,"kind":"expectation","step":"4.b","verdict":"mismatch","reason":"body recipients: [{{profile}}] instead of absent","expected_text":"recipients = absent","observed_text":"recipients = [{{profile}}]","evidence":[7]}""";

        var summary = SummaryWriter.Build([.. journal.Text.Split('\n'), quoted]);

        Assert.Contains("## Differences and inconclusive steps", summary);
        Assert.Contains("body recipients: [\"$Operator\"] instead of absent", summary);
        Assert.DoesNotContain(OperatorName, summary);
        Assert.DoesNotContain(AvatarHash, summary);
    }

    [Fact]
    public async Task Build_SameJournalTwice_GivesTheSameSummary()
    {
        var journal = await RunAsync(DmWithProfiles, "4");

        var first = SummaryWriter.Build(journal.Text.Split('\n'));
        var second = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Report_JournalWithProfiles_WritesTheScrubbedSummary_AndLeavesTheJournalAlone()
    {
        using var directory = new TempDirectory();
        Directory.CreateDirectory(directory.Path);
        var journal = await RunAsync(DmWithProfiles, "4");
        var path = Path.Combine(directory.Path, "UR-004-20261203T101500Z.jsonl");
        await File.WriteAllTextAsync(path, journal.Text, TestContext.Current.CancellationToken);

        var code = await ProbeApp.RunAsync(
            ["report", path],
            TestServices.Create(new ScriptedConsole()),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(ExitCodes.Completed, code);
        var markdown = await File.ReadAllTextAsync(Path.ChangeExtension(path, ".md"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(OperatorName, markdown);
        Assert.Contains("$Operator", markdown);
        Assert.Equal(journal.Text, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal(SummaryWriter.Build(journal.Text.Split('\n')), markdown);
    }

    [Theory]
    [InlineData("""{"id":"111","username":"u","avatar":"h"}""", true)]
    [InlineData("""{"id":"111","name":"a channel"}""", false)]
    [InlineData("""{"id":111,"username":"u"}""", false)]
    [InlineData("""{"username":"u"}""", false)]
    public void IsUser_RecognisesTheShape(string json, bool expected)
    {
        Assert.Equal(expected, UserScrubber.IsUser((JsonObject)JsonNode.Parse(json)!));
    }

    [Fact]
    public void ScrubText_UsersAnywhere_AreReplaced_AndOtherTextIsUntouched()
    {
        var scrubber = new UserScrubber([KeyValuePair.Create("111", "$Operator")]);

        var text = scrubber.ScrubText(
            """author = {"id":"111","username":"u"}, members = [{"user":{"id":"222","username":"v"},"nick":"n"}], owner = {"id":"333","username":"w"}, note [x] {not json}"""
        );

        Assert.Equal("""author = "$Operator", members = [{"user":"{user#1}","nick":"n"}], owner = "{user#2}", note [x] {not json}""", text);
        Assert.Equal("plain {\"id\":\"1\",\"name\":\"x\"}", scrubber.ScrubText("plain {\"id\":\"1\",\"name\":\"x\"}"));
    }

    private static string ScrubJson(UserScrubber scrubber, string json) => scrubber.Scrub(JsonNode.Parse(json))!.ToJsonString();

    [Fact]
    public void Scrub_MemberWithoutUser_KeyedByIdOrNextToAnAuthor_IsReducedToAnAliasOfItsAccount()
    {
        var scrubber = new UserScrubber([KeyValuePair.Create(Ids.Operator, "$Operator")]);

        var resolved = ScrubJson(
            scrubber,
            """{"resolved":{"members":{"OPERATOR":{"nick":"secret nick","avatar":"a_h","banner":"b_h","joined_at":"2026-01-01T00:00:00+00:00","roles":["1"]}}}}""".Replace(
                "OPERATOR",
                Ids.Operator,
                StringComparison.Ordinal
            )
        );
        var message = ScrubJson(
            scrubber,
            """{"content":"hi","author":{"id":"OPERATOR","username":"op"},"member":{"nick":"secret nick","joined_at":"2026-01-01T00:00:00+00:00","roles":[]}}""".Replace(
                "OPERATOR",
                Ids.Operator,
                StringComparison.Ordinal
            )
        );

        Assert.Equal(
            """{"resolved":{"members":{"OPERATOR":"{member of $Operator}"}}}""".Replace("OPERATOR", Ids.Operator, StringComparison.Ordinal),
            resolved
        );
        Assert.Equal("""{"content":"hi","author":"$Operator","member":"{member of $Operator}"}""", message);
        Assert.DoesNotContain("secret nick", resolved + message);
    }

    [Fact]
    public void Scrub_MemberWithoutAnyLink_IsNumberedApart_AndAMemberWithItsUserLosesItsProfileFields()
    {
        var scrubber = new UserScrubber();

        var lone = ScrubJson(scrubber, """{"member":{"nick":"n","joined_at":"2026-01-01T00:00:00+00:00","roles":[]}}""");
        var other = ScrubJson(scrubber, """[{"nick":"n2","joined_at":"2026-01-01T00:00:00+00:00","roles":[]}]""");
        var withUser = ScrubJson(
            scrubber,
            """{"nick":"n3","avatar":"a_h","banner":"b_h","joined_at":"2026-01-01T00:00:00Z","roles":["1"],"user":{"id":"123","username":"u"}}"""
        );

        Assert.Equal("""{"member":"{member#1}"}""", lone);
        Assert.Equal("""["{member#2}"]""", other);
        Assert.Equal("""{"joined_at":"2026-01-01T00:00:00Z","roles":["1"],"user":"{user#1}"}""", withUser);
    }

    [Fact]
    public void Scrub_Presence_IsReducedToTheAliasOfItsUser()
    {
        var scrubber = new UserScrubber([KeyValuePair.Create(Ids.Operator, "$Operator")]);

        var presences = ScrubJson(
            scrubber,
            """{"presences":[{"user":{"id":"OPERATOR"},"status":"online","activities":[{"name":"a private game"}]},{"user":{"id":"STRANGER"},"status":"idle"}]}"""
                .Replace("OPERATOR", Ids.Operator, StringComparison.Ordinal)
                .Replace("STRANGER", StrangerId, StringComparison.Ordinal)
        );

        Assert.Equal("""{"presences":["{presence of $Operator}","{presence of {user#1}}"]}""", presences);
        Assert.DoesNotContain("private game", presences);
    }

    [Fact]
    public async Task Build_AnUnnamedAccount_KeepsItsPlaceholderWhereItsIdAppearsInPlainText()
    {
        var journal = await RunAsync(DmWithProfiles, "4");
        var lines = journal.Text.Split('\n');
        // A journal written before MP-01T still holds the profile of the stranger.
        var profile = $$"""{"seq":97,"kind":"rest","step":"4.b","response_body":{{FullProfile(StrangerId, "stranger_login_yy")}}}""";
        var note = $$"""{"seq":98,"kind":"observation","step":"4.b","name":"requested","value":"user_id {{StrangerId}} asked"}""";

        var summary = SummaryWriter.Build([.. lines, profile, note]);

        Assert.Contains("user_id {user#1} asked", summary);
        Assert.DoesNotContain(StrangerId, summary);
        Assert.DoesNotContain("<id>", summary);
    }

    [Fact]
    public void Head_OfATruncatedBody_IsCutBeforeTheNestedObjectLeftOpen()
    {
        var body = $$"""{"recipients":[{"id":"1","username":"op""" + new string('x', BodySanitizer.MaxBodyBytes);

        var node = BodySanitizer.Body(body);

        var head = node!["head"]!.GetValue<string>();
        Assert.Equal("""{"recipients":[""", head);
        Assert.DoesNotContain("username", head);
    }

    [Fact]
    public void Head_OfAFlatTruncatedBody_IsKept()
    {
        var node = BodySanitizer.Body("""{"content":"a""" + new string('x', BodySanitizer.MaxBodyBytes));

        Assert.Equal(1024, node!["head"]!.GetValue<string>().Length);
    }

    [Fact]
    public async Task Build_FailedCleanup_IsShownWithTheGestureToDoByHand()
    {
        var journal = await RunAsync(
            request =>
                request.Method == HttpMethod.Delete
                    ? Replies.Json(403, """{"code":50013,"message":"Missing Permissions"}""")
                    : ScenarioRunnerTests.Conforming(request),
            "5"
        );

        var summary = SummaryWriter.Build(journal.Text.Split('\n'));

        Assert.Contains("- {channel}: failed — to do by hand: delete the channel {channel}", summary);
        Assert.Contains("- NOT cleaned: delete the channel {channel}", summary);
    }

    [Fact]
    public async Task Build_DamagedLine_IsSkipped()
    {
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "5");

        var summary = SummaryWriter.Build(["{not json", .. journal.Text.Split('\n')]);

        Assert.Contains("# UR-004", summary);
    }

    [Fact]
    public async Task Report_RegeneratesTheSummaryNextToTheJournal_OfflineAndWithoutAnyConfiguration()
    {
        using var directory = new TempDirectory();
        Directory.CreateDirectory(directory.Path);
        var journal = await RunAsync(ScenarioRunnerTests.Conforming, "5");
        var path = Path.Combine(directory.Path, "UR-004-20261203T101500Z.jsonl");
        await File.WriteAllTextAsync(path, journal.Text, TestContext.Current.CancellationToken);
        var console = new ScriptedConsole();

        var code = await ProbeApp.RunAsync(["report", path], TestServices.Create(console), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains("# UR-004", await File.ReadAllTextAsync(Path.ChangeExtension(path, ".md"), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("missing.jsonl")]
    [InlineData("notes.txt")]
    public async Task Report_FileThatIsNotAnExistingJournal_IsRefused(string name)
    {
        var console = new ScriptedConsole();

        var code = await ProbeApp.RunAsync(
            ["report", Path.Combine(Path.GetTempPath(), "probe-no-such-" + name)],
            TestServices.Create(console),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(ExitCodes.Refused, code);
    }
}
