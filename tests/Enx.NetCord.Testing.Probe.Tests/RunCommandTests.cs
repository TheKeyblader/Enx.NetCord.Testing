using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

public sealed class RunCommandTests
{
    private const string BotJson = $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}""";

    private static ProbeRestResponse Preflight(
        ProbeRestRequest request,
        string guilds = $$"""[{"id":"{{Ids.G1}}"}]""",
        string bot = BotJson
    ) =>
        request.Path switch
        {
            "/users/@me" => Replies.Json(200, bot),
            "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
            "/users/@me/guilds" => Replies.Json(200, guilds),
            var path when path == $"/guilds/{Ids.G1}" => Replies.Json(200, """{"name":"Probe Guild"}"""),
            _ => ScenarioRunnerTests.Conforming(request),
        };

    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static (ProbeServices Services, ScriptedConsole Console, ScriptedTransport Transport, FakeSession Session) Create(
        string directory,
        Func<ProbeRestRequest, ProbeRestResponse>? script = null,
        ProbeConfiguration? configuration = null,
        IEnumerable<IProbeScenario>? scenarios = null,
        params string[] answers
    )
    {
        var console = new ScriptedConsole(answers);
        var transport = new ScriptedTransport(script ?? (request => Preflight(request)));
        var session = new FakeSession(transport, configuration);
        var services = TestServices.Create(console, scenarios, (_, _) => Task.FromResult<IProbeSession>(session), directory);
        return (services, console, transport, session);
    }

    [Fact]
    public async Task RunAsync_Confirmed_WritesTheJournalAndTheSummaryAndCleansUp()
    {
        using var directory = new TempDirectory();
        var (services, console, transport, session) = Create(directory.Path, answers: "UR-004");

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.True(session.Disposed);
        Assert.Contains("bot: probe-bot", console.Text);
        Assert.Contains("guild $G1: Probe Guild", console.Text);
        Assert.Equal("Type \"UR-004\" to confirm: ", Assert.Single(console.Prompts));
        var journalPath = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
        Assert.StartsWith("UR-004-20261203T101500Z", Path.GetFileName(journalPath));
        var summary = File.ReadAllText(Path.ChangeExtension(journalPath, ".md"));
        Assert.Contains("# UR-004", summary);
        Assert.Contains("| 1.a |", summary);
        Assert.Contains("{dm}", summary);
        Assert.DoesNotMatch(@"\d{17,}", summary);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        Assert.Contains("journal:", console.Text);
    }

    [Fact]
    public async Task RunAsync_MismatchReasonThatQuotesAProfile_ShowsTheAliasOnTheConsoleAndInTheSummary()
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-902", s =>
        {
            var operatorUser = s.User("Operator");
            s.Step("1", "open a DM")
                .Rest(HttpMethod.Post, $"/users/@me/channels")
                .Json($$"""{"recipient_id": {{operatorUser}} }""")
                .Expect(Expect.Status(200).WithBody("recipients", Json.Absent));
        });
        const string profile =
            $$"""{"id":"{{Ids.Operator}}","username":"operator_login_zz","global_name":"Operator Display Zz","avatar":"a_0123456789abcdef"}""";
        var (services, console, _, _) = Create(
            directory.Path,
            request =>
                request.Path == "/users/@me/channels"
                    ? Replies.Json(200, $$"""{"id":"{{Ids.Dm}}","type":1,"recipients":[{{profile}}]}""")
                    : Preflight(request),
            scenarios: [scenario],
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-902"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains("-> mismatch: body recipients: [\"$Operator\"] instead of", console.Text);
        Assert.DoesNotContain("operator_login_zz", console.Text);
        Assert.DoesNotContain("a_0123456789abcdef", console.Text);
        var journalPath = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
        Assert.Contains("operator_login_zz", File.ReadAllText(journalPath));
        var summary = File.ReadAllText(Path.ChangeExtension(journalPath, ".md"));
        Assert.DoesNotContain("operator_login_zz", summary);
        Assert.Contains("$Operator", summary);
    }

    [Fact]
    public async Task RunAsync_ProfileScalarsReadByPath_AreMaskedInTheSummaryAndTheConsoleButNotInTheJournal()
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-903", s =>
            s.Step("1", "read the current user")
                .Rest(HttpMethod.Get, $"/users/@me/profile-probe")
                .Expect(
                    Expect
                        .Status(200)
                        .WithBody("avatar", Json.AbsentOrNull)
                        .WithBody("discriminator", Json.Is("0"))
                        .WithBody("global_name", Json.Null)
                        .Or("renamed", Expect.Status(200).WithBody("user.username", Json.Is("someone")))
                )
                .Observe("email", "email")
                .Observe("display name", "global_name")
                .Observe("verified", "verified")
        );
        // A configured account: the journal keeps it (a third party's would not be written at all).
        var body =
            """{"avatar":"a_0123456789abcdef","discriminator":"4821","global_name":"Zz Display","email":"zz@example.org","verified":true,"user":{"id":"OPERATOR","username":"zz_login"}}""".Replace(
                "OPERATOR",
                Ids.Operator,
                StringComparison.Ordinal
            );
        var (services, console, _, _) = Create(
            directory.Path,
            request => request.Path == "/users/@me/profile-probe" ? Replies.Json(200, body) : Preflight(request),
            scenarios: [scenario],
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-903"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        var journalPath = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
        var journal = File.ReadAllText(journalPath);
        var summary = File.ReadAllText(Path.ChangeExtension(journalPath, ".md"));
        foreach (var value in new[] { "a_0123456789abcdef", "4821", "Zz Display", "zz@example.org", "zz_login" })
        {
            Assert.Contains(value, journal);
            Assert.DoesNotContain(value, summary);
            Assert.DoesNotContain(value, console.Text);
        }

        Assert.Contains("body avatar: <profile avatar> instead of", console.Text);
        Assert.Contains("discriminator = <profile discriminator>", summary);
        Assert.Contains("email: `\"<profile email>\"`", summary.Replace("\\u003C", "<").Replace("\\u003E", ">"));
        Assert.Contains("verified: `true`", summary);
    }

    [Theory]
    [InlineData("discriminator = \"0\", global_name = null, avatar = absent")]
    [InlineData("400, code 50035, errors.nick: BASE_TYPE_BAD_TYPE \"Could not interpret \\\"123\\\" as string.\"")]
    [InlineData("name = \"probe-channel\", type = 0")]
    public void ScrubText_ValuesThatIdentifyNobody_AreKept(string line)
    {
        Assert.Equal(line, new Journal.UserScrubber().ScrubText(line));
    }

    [Theory]
    [InlineData("body avatar: \"C:\\d\" instead of absent", "body avatar: <profile avatar> instead of absent")]
    [InlineData("200, username = \"two\nlines\"", "200, username = <profile username>")]
    [InlineData("200, accent_color = 007", "200, accent_color = <profile accent_color>")]
    public void ScrubText_ProfileValueThatIsNotJson_IsMasked(string line, string expected)
    {
        Assert.Equal(expected, new Journal.UserScrubber().ScrubText(line));
    }

    [Fact]
    public async Task RunAsync_Declined_IsRefusedBeforeAnyScenarioRequest()
    {
        using var directory = new TempDirectory();
        var (services, console, transport, _) = Create(directory.Path, answers: "n");

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("was not confirmed", console.Text);
        Assert.All(transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.False(Directory.Exists(directory.Path) && Directory.GetFiles(directory.Path).Length > 0);
    }

    [Theory]
    [InlineData("y", ExitCodes.Completed)]
    [InlineData("n", ExitCodes.Refused)]
    public async Task RunAsync_ScenarioWithoutCosts_AsksYesOrNo(string answer, int expected)
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-904", s => s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}"));
        var (services, console, transport, _) = Create(directory.Path, scenarios: [scenario], answers: answer);

        var code = await ProbeApp.RunAsync(["run", "UR-904"], services, TestContext.Current.CancellationToken);

        Assert.Equal(expected, code);
        Assert.Equal("Run UR-904? [y/N] ", Assert.Single(console.Prompts));
        Assert.Equal(expected == ExitCodes.Completed, transport.Requests.Any(r => r.Path == $"/channels/{Ids.CH1}"));
    }

    [Fact]
    public async Task RunAsync_ScenarioWithDeclaredCosts_NeedsTheTypedScenarioId()
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-901", s =>
        {
            s.Costs(Cost.Destructive("removes the bot from a guild"));
            s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}");
        });
        var (services, console, _, _) = Create(directory.Path, scenarios: [scenario], answers: ["y", "UR-901"]);

        var refused = await ProbeApp.RunAsync(["run", "UR-901"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, refused);
        Assert.Equal("Type \"UR-901\" to confirm: ", console.Prompts[0]);
        Assert.Contains("destructive: removes the bot from a guild", console.Text);

        var (second, _, transport, _) = Create(directory.Path, scenarios: [scenario], answers: "UR-901");
        var accepted = await ProbeApp.RunAsync(["run", "UR-901"], second, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, accepted);
        Assert.Contains(transport.Requests, r => r.Path == $"/channels/{Ids.CH1}");
    }

    [Fact]
    public async Task RunAsync_BotInAGuildOutsideTheWhitelist_IsRefusedAndNoScenarioRequestIsSent()
    {
        using var directory = new TempDirectory();
        var (services, console, transport, _) = Create(
            directory.Path,
            request => Preflight(request, guilds: $$"""[{"id":"{{Ids.G1}}"},{"id":"999999999999999999"}]"""),
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("outside the whitelist", console.Text);
        Assert.DoesNotContain("999999999999999999", console.Text);
        Assert.All(transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task RunAsync_TokenOfAUser_IsRefused()
    {
        using var directory = new TempDirectory();
        var (services, console, _, _) = Create(
            directory.Path,
            request => Preflight(request, bot: $$"""{"id":"{{Ids.Bot}}","username":"human"}"""),
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("not a bot token", console.Text);
    }

    [Fact]
    public async Task RunAsync_BotFlagThatIsNotABoolean_IsRefusedNotACrash()
    {
        using var directory = new TempDirectory();
        var (services, console, _, _) = Create(
            directory.Path,
            request => Preflight(request, bot: $$"""{"id":"{{Ids.Bot}}","username":"x","bot":"yes"}"""),
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("not a bot token", console.Text);
    }

    [Theory]
    [InlineData("IOException")]
    [InlineData("InvalidOperationException")]
    public async Task RunAsync_AnyUnexpectedException_EndsAsAnInterruptionNotACrash(string kind)
    {
        var console = new ScriptedConsole("y");
        var services = TestServices.Create(console, open: (_, _) =>
            throw (kind == "IOException" ? new IOException("disk") : new InvalidOperationException("odd"))
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.Contains($"unexpected {kind}", console.Text);
    }

    [Fact]
    public async Task RunAsync_UnexpectedExceptionWhoseTextCarriesTheToken_IsMaskedOnTheConsole()
    {
        var token = FakeTokens.Bot();
        using var directory = new TempDirectory();
        var (services, console, _, _) = Create(
            directory.Path,
            _ => throw new InvalidOperationException($"the server echoed {token}"),
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.DoesNotContain(token, console.Text);
        Assert.Contains("unexpected InvalidOperationException: the server echoed <redacted:bot-token#1>", console.Text);
    }

    [Fact]
    public async Task RunAsync_MissingConfiguration_IsRefusedWithTheKeysToProvide()
    {
        using var directory = new TempDirectory();
        var thin = ProbeConfiguration.FromPairs([new("ApplicationId", Ids.App), new("Guilds:G1", Ids.G1)]);
        var (services, console, transport, _) = Create(directory.Path, configuration: thin, answers: "y");

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("Channels:CH2", console.Text);
        Assert.Contains("Users:Operator", console.Text);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task RunAsync_DryRun_PrintsThePlanAndNeverOpensASession()
    {
        var console = new ScriptedConsole();
        var services = TestServices.Create(console, open: (_, _) =>
            throw new InvalidOperationException("a dry run must not open a session")
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004", "--dry-run"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains("1.a  PATCH /channels/{channel}", console.Text);
    }

    [Fact]
    public async Task RunAsync_UnknownScenarioOrStep_IsRefusedBeforeAnySession()
    {
        var console = new ScriptedConsole();
        var services = TestServices.Create(console, open: (_, _) => throw new InvalidOperationException("must not open"));

        Assert.Equal(ExitCodes.Refused, await ProbeApp.RunAsync(["run", "UR-999"], services, TestContext.Current.CancellationToken));
        Assert.Equal(
            ExitCodes.Refused,
            await ProbeApp.RunAsync(["run", "UR-004", "--steps", "99"], services, TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task RunAsync_AbortDuringTheRun_ExitsWithCode1AfterTheCleanup()
    {
        using var directory = new TempDirectory();
        var (services, console, transport, _) = Create(
            directory.Path,
            request =>
                request.Method == HttpMethod.Patch && request.Path == $"/channels/{Ids.TempChannel}"
                    ? throw new ProbeAbortException("The budget of invalid responses (401, 403, 429) is spent: the run stops.")
                    : Preflight(request),
            answers: "UR-004"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-004"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.Contains("stopped:", console.Text);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        var journal = File.ReadAllText(Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl")));
        Assert.Contains("\"outcome\":\"aborted\"", journal);
    }

    [Fact]
    public async Task RunAsync_StepsSelection_RunsOnlyThoseSteps()
    {
        using var directory = new TempDirectory();
        var (services, _, transport, _) = Create(directory.Path, answers: "UR-004");

        var code = await ProbeApp.RunAsync(
            ["run", "UR-004", "--steps", "5", "--out", directory.Path],
            services,
            TestContext.Current.CancellationToken
        );

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(["GET", "GET", "GET", "GET", "POST", "PATCH", "DELETE"], transport.Requests.Select(r => r.Method.Method));
    }

    [Fact]
    public async Task RunAsync_NoLiveSession_IsRefused()
    {
        var console = new ScriptedConsole("y");

        var code = await ProbeApp.RunAsync(["doctor"], TestServices.Create(console), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
    }

    [Fact]
    public async Task RunAsync_Sweep_DeletesTheProbeEmojisAndStickersAndKeepsTheOthers()
    {
        using var directory = new TempDirectory();
        static string Item(string id, string name) => $$"""{"id":"{{id}}","name":"{{name}}"}""";
        // The user's own names: none of them carries the number of a point.
        static string Others(int first) =>
            string.Join(
                ',',
                new[] { "probe_x", "probe", "probably_mine", "probe-x", "my_probe_ur077", "probe_ur07" }.Select(
                    (name, i) => Item($"6000000000000001{first + i:00}", name)
                )
            );
        ProbeRestResponse Script(ProbeRestRequest request) =>
            request.Method != HttpMethod.Get ? Replies.Empty(204)
            : request.Path == $"/guilds/{Ids.G1}/emojis"
                ? Replies.Json(200, $"[{Item("600000000000000001", "probe_ur077_1")},{Others(10)}]")
            : request.Path == $"/guilds/{Ids.G1}/stickers"
                ? Replies.Json(200, $"[{Item("600000000000000003", "probe-ur081")},{Others(20)}]")
            : request.Path == $"/applications/{Ids.App}/emojis"
                ? Replies.Json(200, $$"""{"items":[{{Item("600000000000000005", "probe_UR079_1")}},{{Others(30)}}]}""")
            : request.Path.EndsWith("/channels", StringComparison.Ordinal)
            || request.Path.EndsWith("/roles", StringComparison.Ordinal)
            || request.Path.EndsWith("/commands", StringComparison.Ordinal)
                ? Replies.Json(200, "[]")
            : Preflight(request);

        var (services, console, transport, _) = Create(directory.Path, Script, answers: "y");

        var code = await ProbeApp.RunAsync(["sweep"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(
            [
                $"/guilds/{Ids.G1}/emojis/600000000000000001",
                $"/guilds/{Ids.G1}/stickers/600000000000000003",
                $"/applications/{Ids.App}/emojis/600000000000000005",
            ],
            transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
        Assert.DoesNotContain("probably_mine", console.Text);
        Assert.DoesNotContain("probe_x", console.Text);
    }

    // A deletion cannot be taken back: a name that only starts like the probe's can be the user's own.
    [Fact]
    public async Task Sweep_NamesWithoutThePointNumber_AreKept()
    {
        using var directory = new TempDirectory();
        static string Named(int first, params string[] names) =>
            "[" + string.Join(",", names.Select((name, i) => $$"""{"id":"6000000000000000{{first + i}}","name":"{{name}}"}""")) + "]";
        ProbeRestResponse Script(ProbeRestRequest request) =>
            request.Path switch
            {
                var p when p == $"/applications/{Ids.App}/commands" => Replies.Json(
                    200,
                    Named(10, "probe", "probe_x", "probe-x", "probe-ur033dm-1")
                ),
                var p when p == $"/applications/{Ids.App}/guilds/{Ids.G1}/commands" => Replies.Json(
                    200,
                    Named(20, "probe", "probe_x", "probe-x", "probe-ur005-1")
                ),
                var p when p == $"/guilds/{Ids.G1}/channels" => Replies.Json(200, Named(30, "probe-results")),
                var p when p == $"/guilds/{Ids.G1}/roles" => Replies.Json(200, Named(40, "probe-team")),
                var p when p == $"/applications/{Ids.App}/emojis" => Replies.Json(200, """{"items":[]}"""),
                var p when p.EndsWith("/emojis", StringComparison.Ordinal) || p.EndsWith("/stickers", StringComparison.Ordinal) =>
                    Replies.Json(200, "[]"),
                _ => Preflight(request),
            };
        var (services, console, transport, _) = Create(directory.Path, Script, answers: "y");

        var code = await ProbeApp.RunAsync(["sweep"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(
            [
                $"/applications/{Ids.App}/guilds/{Ids.G1}/commands/600000000000000023",
                $"/applications/{Ids.App}/commands/600000000000000013",
            ],
            transport.Requests.Where(r => r.Method == HttpMethod.Delete).Select(r => r.Path)
        );
        Assert.Contains("Delete these 2 item(s)?", Assert.Single(console.Prompts));
    }

    [Fact]
    public async Task SweepAndDoctor_WithAScriptedSession_ListTheLeftoversAndTheChecks()
    {
        using var directory = new TempDirectory();
        ProbeRestResponse Script(ProbeRestRequest request) =>
            request.Path switch
            {
                var p when p == $"/guilds/{Ids.G1}/channels" => Replies.Json(
                    200,
                    $$"""[{"id":"{{Ids.TempChannel}}","name":"probe-ur004-1"},{"id":"{{Ids.CH1}}","name":"general"}]"""
                ),
                var p when p == $"/guilds/{Ids.G1}/roles" => Replies.Json(200, "[]"),
                var p when p == $"/guilds/{Ids.G1}/emojis" => Replies.Json(200, "[]"),
                var p when p == $"/guilds/{Ids.G1}/stickers" => Replies.Json(200, "[]"),
                var p when p == $"/applications/{Ids.App}/emojis" => Replies.Json(200, """{"items":[]}"""),
                var p when p == $"/applications/{Ids.App}/guilds/{Ids.G1}/commands" => Replies.Json(200, "[]"),
                var p when p == $"/applications/{Ids.App}/commands" => Replies.Json(
                    200,
                    """[{"id":"600000000000000050","name":"probe-ur033dm-1"},{"id":"600000000000000051","name":"mine"}]"""
                ),
                var p when p == $"/channels/{Ids.TempChannel}" => Replies.Json(200, "{}"),
                var p when p == $"/channels/{Ids.CH1}" => Replies.Json(200, $$"""{"guild_id":"{{Ids.G1}}"}"""),
                var p when p == $"/guilds/{Ids.G1}/members/{Ids.Operator}" => Replies.Json(200, "{}"),
                "/gateway/bot" => Replies.Json(200, """{"session_start_limit":{"total":1000,"remaining":990,"max_concurrency":1}}"""),
                _ => Preflight(request),
            };

        var (sweepServices, sweepConsole, sweepTransport, _) = Create(directory.Path, Script, answers: "y");
        var sweepCode = await ProbeApp.RunAsync(["sweep"], sweepServices, TestContext.Current.CancellationToken);
        var (doctorServices, doctorConsole, _, _) = Create(directory.Path, Script);
        var doctorCode = await ProbeApp.RunAsync(["doctor"], doctorServices, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, sweepCode);
        Assert.Contains("found channel probe-ur004-1", sweepConsole.Text);
        Assert.DoesNotContain("general", sweepConsole.Text);
        Assert.Contains(sweepTransport.Requests, r => r.Method == HttpMethod.Delete && r.Path == $"/channels/{Ids.TempChannel}");
        Assert.Contains("found global command probe-ur033dm-1", sweepConsole.Text);
        Assert.Equal(
            [$"/applications/{Ids.App}/commands/600000000000000050"],
            sweepTransport
                .Requests.Where(r => r.Method == HttpMethod.Delete && r.Path.StartsWith("/applications/", StringComparison.Ordinal))
                .Select(r => r.Path)
        );
        Assert.Equal(ExitCodes.Completed, doctorCode);
        Assert.Contains("ok    $CH1 belongs to $G1", doctorConsole.Text);
        Assert.Contains("ok    the operator is a member of $G1", doctorConsole.Text);
        Assert.Contains("IDENTIFY remaining: 990 of 1000", doctorConsole.Text);
        Assert.Contains("ok    UR-004 can run", doctorConsole.Text);
        Assert.DoesNotMatch(@"\d{17,}", doctorConsole.Text);
    }
}
