using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Plan;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// What a run leaves to undo by hand (MP-01S): listed however the run stops, before any request of the cleanup, removed only by
/// a confirmed undoing, and rebuilt by <c>report</c> from the journal of a killed run.
/// </summary>
public sealed class ByHandTests
{
    private const string Admin = "Administrator OFF on @everyone of $G2";
    private const string Other = "something the first gesture changed";
    private const string Preparation = "a preparation of the run";
    private const string Foreign = "100000000000000999";

    private static readonly ProbePlan Gestures = GatewayFixture.Plan(s =>
    {
        _ = s.TempTextChannel(s.Guild("G1"), "byhand");
        var other = s.UndoByHand(Other);
        var admin = s.UndoByHand(Admin, first: true);
        s.UndoPreparationByHand(Preparation);
        var bot = s.Gateway("bot", GatewayIntents.Guilds);
        s.Step("0.connect", "connect").Connect(bot);
        s.Step("1", "first gesture").Human($"first gesture", HumanCompletion.Enter()).Leaves(other);
        s.Step("2", "switch on").Human($"switch Administrator on", HumanCompletion.Enter()).Leaves(admin);
        s.Step("3", "switch off").Human($"switch Administrator off", HumanCompletion.Enter()).Undoes(admin);
    });

    [Theory]
    [InlineData("skipped")]
    [InlineData("timeout")]
    [InlineData("ctrl+c")]
    [InlineData("fuse")]
    [InlineData("abort")]
    [InlineData("unexpected")]
    [InlineData("gateway")]
    [InlineData("journal")]
    public async Task Run_HoweverItStops_ListsWhatWasAskedBeforeTheCleanup(string stop)
    {
        var run = await PlayAsync(Gestures, stop);

        Assert.Equal([Admin, Other, Preparation], run.Outcome.UndosAtStop.Select(u => u.Gesture));
        Assert.Equal([Admin, Other, Preparation], run.Outcome.Undos.Select(u => u.Gesture));
        var first = run.Said.IndexOf($"  !! FIRST: {Admin}");
        Assert.True(first >= 0, string.Join('\n', run.Said));
        Assert.Equal($"  - {Other}", run.Said[first + 1]);
        Assert.Equal($"  - {Preparation}", run.Said[first + 2]);
        // Nothing on the network between the stop and the list: the cleanup request leaves after it.
        Assert.True(run.SaidAtCleanup > first + 2, $"{run.SaidAtCleanup} lines said when the cleanup was sent");
        Assert.Equal(stop is "skipped" or "timeout", run.Outcome.Completed);
    }

    // The preparation is listed even when the journal takes nothing from the very first entry.
    [Fact]
    public async Task Run_AJournalThatFailsFromTheStart_StillListsThePreparation()
    {
        var fixture = new GatewayFixture();
        var said = new List<string>();
        var runner = new ScenarioRunner(
            new ScriptedTransport(_ => Replies.Empty(204)),
            new FlakyJournal(fixture.Journal.Writer, (kind, _) => kind == "run.start"),
            fixture.Configuration,
            TargetPolicy.From(fixture.Configuration),
            fixture.Journal.Redactor,
            new InvalidResponseBudget(),
            fixture.Time,
            said.Add
        );

        var outcome = await runner.RunAsync(Gestures, GatewayFixture.Settings(), TestContext.Current.CancellationToken);

        Assert.False(outcome.Completed);
        Assert.Equal([Preparation], outcome.Undos.Select(u => u.Gesture));
        Assert.Contains($"  - {Preparation}", said);
    }

    [Fact]
    public async Task Run_TheUndoingConfirmed_RemovesItsLineAlone()
    {
        var run = await PlayAsync(Gestures, "none");

        Assert.True(run.Outcome.Completed, run.Outcome.AbortReason);
        Assert.Equal([Other, Preparation], run.Outcome.Undos.Select(u => u.Gesture));
        Assert.DoesNotContain(run.Said, line => line.Contains(Admin, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_AStepNeverAsked_IsNotListed()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var admin = s.UndoByHand(Admin);
            s.Step("1", "guard").Rest(HttpMethod.Get, $"/users/@me").Expect(Expect.Status(200)).Precondition();
            s.Step("2", "switch on").Human($"switch Administrator on", HumanCompletion.Enter()).Leaves(admin);
        });

        var run = await PlayAsync(plan, "none", rest: _ => Replies.Json(404, "{}"));

        Assert.Empty(run.Outcome.Undos);
        Assert.DoesNotContain(run.Said, line => line.Contains(UndoList.Title, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(204, false)]
    [InlineData(403, true)]
    public async Task Run_ARequestThatUndoes_RemovesTheLineOnlyWhenItMatches(int status, bool listed)
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var admin = s.UndoByHand(Admin);
            s.Step("1", "switch on").Human($"switch Administrator on", HumanCompletion.Enter()).Leaves(admin);
            s.Step("2", "leave").Rest(HttpMethod.Delete, $"/users/@me/guilds/{s.Guild("G1")}").Expect(Expect.Status(204)).Undoes(admin);
        });

        var run = await PlayAsync(plan, "none", rest: _ => status == 204 ? Replies.Empty(204) : Replies.Json(status, "{}"));

        Assert.Equal(listed, run.Outcome.Undos.Count == 1);
    }

    [Theory]
    [InlineData(204, false)]
    [InlineData(404, false)]
    [InlineData(500, true)]
    public async Task Run_ACleanupThatUndoes_RemovesTheLineOnceItSucceeds(int cleanup, bool listed)
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var guild = s.Guild("G1");
            var invited = s.UndoByHand("kick the bot");
            s.Step("1", "invite").Human($"invite the bot", HumanCompletion.Enter()).Leaves(invited);
            s.Step("2", "read")
                .Rest(HttpMethod.Get, $"/guilds/{guild}")
                .Cleanup(HttpMethod.Delete, $"/users/@me/guilds/{guild}")
                .CleanupUndoes(invited)
                .Expect(Expect.Status(200));
        });

        var run = await PlayAsync(plan, "none", rest: request =>
            !request.IsCleanup ? Replies.Json(200, "{}")
            : cleanup == 204 ? Replies.Empty(204)
            : Replies.Json(cleanup, "{}")
        );

        Assert.Equal(["kick the bot"], run.Outcome.UndosAtStop.Select(u => u.Gesture));
        Assert.Equal(listed, run.Outcome.Undos.Count == 1);
    }

    [Fact]
    public async Task Report_OfAKilledRun_RebuildsTheListFromTheEntries()
    {
        var run = await PlayAsync(Gestures, "none");
        // The process is killed while the last gesture is waited for: what follows never reached the file.
        var lines = run.Journal.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        var asked = lines.FindIndex(line => line.Contains("\"state\":\"undone\"", StringComparison.Ordinal));
        using var directory = new TempDirectory();
        Directory.CreateDirectory(directory.Path);
        var path = Path.Combine(directory.Path, "UR-TEST-killed.jsonl");
        await File.WriteAllLinesAsync(path, [.. lines.Take(asked), "{\"kind\":\"cut"], TestContext.Current.CancellationToken);
        var console = new ScriptedConsole();

        var code = await ProbeApp.RunAsync(["report", path], TestServices.Create(console), TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains($"  !! FIRST: {Admin}", console.Lines);
        Assert.Contains($"  - {Other}", console.Lines);
        var summary = await File.ReadAllTextAsync(Path.ChangeExtension(path, ".md"), TestContext.Current.CancellationToken);
        var section = summary.IndexOf("## TO UNDO BY HAND", StringComparison.Ordinal);
        Assert.InRange(section, 0, summary.IndexOf("## Steps", StringComparison.Ordinal));
        Assert.Contains($"- [ ] **FIRST: {Admin}**", summary, StringComparison.Ordinal);
        Assert.True(summary.IndexOf(Admin, section, StringComparison.Ordinal) < summary.IndexOf(Other, section, StringComparison.Ordinal));

        // The whole journal: the confirmed line is gone.
        var whole = SummaryWriter.Build(run.Journal.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain($"**FIRST: {Admin}**", whole, StringComparison.Ordinal);
        Assert.Contains($"- [ ] {Other}", whole, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("401")]
    [InlineData("fuse")]
    public async Task RunCommand_RunCut_ShowsTheListBeforeTheCleanupAndLast(string stop)
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-950", s =>
        {
            _ = s.TempTextChannel(s.Guild("G1"), "byhand");
            s.UndoPreparationByHand(Admin, first: true);
            s.Step("1", "read").Rest(HttpMethod.Get, $"/users/@me/probe").Expect(Expect.Status(200).WithBody("name", Json.Is("x")));
        });
        var console = new ScriptedConsole("y", "UR-950");
        var saidAtCleanup = 0;
        var transport = new ScriptedTransport(request =>
        {
            if (request.IsCleanup)
            {
                saidAtCleanup = console.Lines.Count;
            }

            return request.Path switch
            {
                "/users/@me/probe" when stop == "401" => throw new ProbeAbortException("401 Unauthorized"),
                // An unregistered token shape: the fuse withholds the entry and stops the run.
                "/users/@me/probe" => Replies.Json(
                    200,
                    $$"""{"name":"{{FakeTokens.Bot(tail: "Zz9yXw8vUt7sRq6pOn5mLk4jIh3gFe2dCb1a")}}"}"""
                ),
                "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}"""),
                "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
                "/users/@me/guilds" => Replies.Json(200, $$"""[{"id":"{{Ids.G1}}"}]"""),
                var path when path == $"/guilds/{Ids.G1}" => Replies.Json(200, """{"name":"Probe Guild"}"""),
                _ => ScenarioRunnerTests.Conforming(request),
            };
        });
        var services = TestServices.Create(
            console,
            [scenario],
            (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            directory.Path
        );

        var code = await ProbeApp.RunAsync(["run", "UR-950"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        var line = $"  !! FIRST: {Admin}";
        Assert.Equal(2, console.Lines.Count(l => l == line));
        Assert.True(console.Lines.IndexOf(line) < saidAtCleanup);
        Assert.Equal(line, console.Lines[^1]);
    }

    [Fact]
    public async Task RunCommand_ASummaryThatCannotBeWritten_StillShowsTheListLast()
    {
        using var directory = new TempDirectory();
        var scenario = new Inline("UR-951", s =>
        {
            s.UndoPreparationByHand(Admin, first: true);
            s.Step("1", "read").Rest(HttpMethod.Get, $"/users/@me/probe").Expect(Expect.Status(200));
        });
        var console = new ScriptedConsole("y", "UR-951");
        var transport = new ScriptedTransport(request =>
        {
            if (request.Path == "/users/@me/probe")
            {
                // A directory takes the place of the summary.
                var journal = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
                Directory.CreateDirectory(Path.ChangeExtension(journal, ".md"));
            }

            return request.Path switch
            {
                "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}"""),
                "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
                "/users/@me/guilds" => Replies.Json(200, "[]"),
                _ => Replies.Json(200, "{}"),
            };
        });
        var services = TestServices.Create(
            console,
            [scenario],
            (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            directory.Path
        );

        var code = await ProbeApp.RunAsync(["run", "UR-951"], services, TestContext.Current.CancellationToken);

        Assert.True(code == ExitCodes.Completed, console.Text);
        Assert.Contains("the summary could not be written", console.Text, StringComparison.Ordinal);
        Assert.Equal($"  !! FIRST: {Admin}", console.Lines[^1]);
    }

    [Fact]
    public void Plan_ShowsWhatIsToBeUndoneAndTheStepsThatDoIt()
    {
        var text = PlanRenderer.Render(Gestures);

        Assert.Contains($"undo      [2] FIRST {Admin}", text, StringComparison.Ordinal);
        Assert.Contains($"undo      [3] (preparation) {Preparation}", text, StringComparison.Ordinal);
        Assert.Contains("leaves to undo by hand [2] (once asked)", text, StringComparison.Ordinal);
        Assert.Contains("undoes [2] (once the gesture is made)", text, StringComparison.Ordinal);
        Assert.Contains($"TO UNDO BY HAND, listed again when the run stops: (1) {Admin}", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("never left", "No step leaves")]
    [InlineData("leaves on a request", "only a Human step leaves")]
    [InlineData("no cleanup", "CleanupUndoes needs a Cleanup")]
    [InlineData("an ID", "without any literal ID")]
    public void Builder_AWrongDeclaration_IsAPlanError(string wrong, string message)
    {
        var error = Assert.Throws<ScenarioException>(() =>
            GatewayFixture.Plan(s =>
            {
                var undo = s.UndoByHand(wrong == "an ID" ? $"delete {Ids.G1}" : "something");
                var step = s.Step("1", "read").Rest(HttpMethod.Get, $"/users/@me");
                _ = wrong switch
                {
                    "leaves on a request" => step.Leaves(undo),
                    "no cleanup" => step.CleanupUndoes(undo),
                    _ => step,
                };
            })
        );

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // The user presses Enter at every gesture; "stop" is what happens at the second one ("none": nothing).
    private static async Task<Played> PlayAsync(ProbePlan plan, string stop, Func<ProbeRestRequest, ProbeRestResponse>? rest = null)
    {
        var fixture = new GatewayFixture();
        using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ScriptedWebSocketConnection? connection = null;
        fixture.Transports.Client = fixture.ScriptedClient((server, _) => connection = server, Ids.G1);
        var lines = Channel.CreateUnbounded<string?>();
        fixture.Typed = async token => await lines.Reader.ReadAsync(token);
        var said = new List<string>();
        fixture.Say = text =>
        {
            said.Add(text);
            if (!text.StartsWith("ACTION", StringComparison.Ordinal))
            {
                return;
            }

            var second = text.Contains("switch Administrator on", StringComparison.Ordinal);
            var after = second || text.Contains("switch Administrator off", StringComparison.Ordinal);
            switch (stop)
            {
                case "skipped" when after:
                    lines.Writer.TryWrite("skip");
                    break;
                case "timeout" when after:
                    break;
                case "ctrl+c" when second:
                    interrupted.Cancel();
                    break;
                case "fuse" when second:
                    throw new RedactionFailureException("a token shape was left");
                case "abort" when second:
                    throw new ProbeAbortException("401 Unauthorized");
                case "unexpected" when second:
                    throw new InvalidOperationException("a bug");
                case "gateway" when second:
                    // A guild outside the whitelist stops the run; nothing is typed, so the frame is in when the gesture runs out.
                    connection!.Push(Wire.GuildCreate(Foreign, 50));
                    break;
                default:
                    lines.Writer.TryWrite(string.Empty);
                    break;
            }
        };
        var saidAtCleanup = 0;
        var transport = new ScriptedTransport(request =>
        {
            if (request.IsCleanup)
            {
                saidAtCleanup = said.Count;
            }

            return rest is not null && request.Step != "setup" && !(request.IsCleanup && plan.Setup.Count > 0) ? rest(request)
                : request.Step == "setup" ? Replies.Json(201, $$"""{"id":"{{Ids.TempChannel}}"}""")
                : Replies.Empty(204);
        });
        var runner =
            stop == "journal"
                ? new ScenarioRunner(
                    transport,
                    new FlakyJournal(fixture.Journal.Writer, (kind, step) => kind == "human" && step == "2"),
                    fixture.Configuration,
                    TargetPolicy.From(fixture.Configuration),
                    fixture.Journal.Redactor,
                    new InvalidResponseBudget(),
                    fixture.Time,
                    text => fixture.Say(text),
                    fixture.Session,
                    new TypedInput(fixture.Typed, null)
                )
                : fixture.Runner(transport: transport);

        var running = runner.RunAsync(plan, GatewayFixture.Settings(), interrupted.Token);
        var outcome = await fixture.Time.CompleteRealAsync(running, fixture.Transports.World);
        return new Played(outcome, said, saidAtCleanup, fixture.Journal.Text);
    }

    private sealed record Played(RunOutcome Outcome, List<string> Said, int SaidAtCleanup, string Journal);

    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }
}
