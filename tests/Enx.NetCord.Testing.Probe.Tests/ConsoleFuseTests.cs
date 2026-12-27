using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Every console line goes through the sweep and the fuse (MP-03E, ADR 0015 section 5).</summary>
public sealed class ConsoleFuseTests
{
    private const string Channel = "500000000000000010";

    private sealed class Inline(Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => "UR-905";

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private static ProbeRestResponse Reply(ProbeRestRequest request, string botName = "probe-bot", string guildName = "Probe Guild") =>
        request.Path switch
        {
            "/users/@me" => Replies.Json(200, $$"""{"id":"{{Ids.Bot}}","username":"{{botName}}","bot":true}"""),
            "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":0}"""),
            "/users/@me/guilds" => Replies.Json(200, $$"""[{"id":"{{Ids.G1}}"}]"""),
            var path when path == $"/guilds/{Ids.G1}" => Replies.Json(200, $$"""{"name":"{{guildName}}"}"""),
            _ => request.Method == HttpMethod.Post ? Replies.Json(201, $$"""{"id":"{{Channel}}"}""") : Replies.Json(200, "{}"),
        };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Console_TokenShapeTheRegistryDoesNotKnow_IsWithheldFromLinesAndPrompts(bool sessionOpen)
    {
        var console = new ScriptedConsole("y");
        var services = TestServices.Create(console);
        services.ActiveRedactor = sessionOpen ? new Redactor() : null;
        var token = FakeTokens.Interaction();

        services.Console.WriteLine($"one {token}");
        services.Report($"two {token}");
        _ = services.Console.ReadLine($"three {token}? ");

        Assert.All([.. console.Lines, .. console.Prompts], line => Assert.StartsWith("<line withheld:", line));
        Assert.DoesNotContain(token, console.Text);
        Assert.Throws<RedactionFailureException>(services.StopOnConsoleLeak);
    }

    [Fact]
    public async Task RunAsync_PreflightLineWithATokenShape_StopsBeforeAnyScenarioRuns()
    {
        using var directory = new TempDirectory();
        var token = FakeTokens.Interaction();
        var console = new ScriptedConsole("y");
        var transport = new ScriptedTransport(request => Reply(request, guildName: token));
        var services = TestServices.Create(
            console,
            [new Inline(s => s.Step("1", "read").Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}").Query("g", s.Guild("G1")))],
            (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            directory.Path
        );

        var code = await ProbeApp.RunAsync(["run", "UR-905"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.DoesNotContain(token, console.Text);
        Assert.Contains("<line withheld:", console.Text);
        Assert.Contains("stopped:", console.Text);
        Assert.Empty(console.Prompts);
    }

    [Fact]
    public async Task RunAsync_ProgressLineWithATokenShape_StopsTheScenarioAndStillCleansUp()
    {
        using var directory = new TempDirectory();
        var token = FakeTokens.Interaction();
        var console = new ScriptedConsole("y");
        var transport = new ScriptedTransport(request => Reply(request));
        var services = TestServices.Create(
            console,
            [
                new Inline(s =>
                {
                    var channel = s.TempTextChannel(s.Guild("G1"), "mp03e");
                    s.Step("1", $"read {token}").Rest(HttpMethod.Get, $"/channels/{channel}");
                }),
            ],
            (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            directory.Path
        );

        var code = await ProbeApp.RunAsync(["run", "UR-905"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.DoesNotContain(token, console.Text);
        Assert.Contains("stopped: A 'interaction' token shape", console.Text);
        Assert.Equal(HttpMethod.Delete, transport.Requests[^1].Method);
        Assert.DoesNotContain(transport.Requests, r => r.Path == $"/channels/{Channel}" && r.Method == HttpMethod.Get);
    }

    [Fact]
    public async Task SweepAsync_LeftoverNameWithATokenShape_StopsBeforeTheQuestion()
    {
        using var directory = new TempDirectory();
        var token = FakeTokens.Interaction();
        var console = new ScriptedConsole("y");
        var transport = new ScriptedTransport(request =>
            request.Path.EndsWith($"/guilds/{Ids.G1}/channels", StringComparison.Ordinal)
                ? Replies.Json(200, $$"""[{"id":"{{Channel}}","name":"probe-ur004-{{token}}"}]""")
            : request.Path.EndsWith("/roles", StringComparison.Ordinal) || request.Path.EndsWith("/commands", StringComparison.Ordinal)
                ? Replies.Json(200, "[]")
            : Reply(request)
        );
        var services = TestServices.Create(
            console,
            open: (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            logDirectory: directory.Path
        );

        var code = await ProbeApp.RunAsync(["sweep"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.Empty(console.Prompts);
        Assert.DoesNotContain(token, console.Text);
        Assert.DoesNotContain(transport.Requests, r => r.Method == HttpMethod.Delete);
    }

    [Fact]
    public async Task DoctorAsync_EndsWellButALineWasWithheld_ExitsAsInterrupted()
    {
        using var directory = new TempDirectory();
        var console = new ScriptedConsole();
        var transport = new ScriptedTransport(request => Reply(request, botName: FakeTokens.Interaction()));
        var services = TestServices.Create(
            console,
            open: (_, _) => Task.FromResult<IProbeSession>(new FakeSession(transport)),
            logDirectory: directory.Path
        );

        var code = await ProbeApp.RunAsync(["doctor"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.Contains("<line withheld:", console.Text);
        Assert.Contains("journal:", console.Text);
    }

    [Fact]
    public async Task RunAsync_UnexpectedExceptionThatCarriesATokenShape_DoesNotShowIt()
    {
        var token = FakeTokens.Interaction();
        var console = new ScriptedConsole();
        var services = TestServices.Create(console, open: (_, _) => throw new InvalidOperationException($"boom {token}"));

        var code = await ProbeApp.RunAsync(["doctor"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Interrupted, code);
        Assert.DoesNotContain(token, console.Text);
        Assert.Contains("<line withheld:", console.Text);
    }

    [Fact]
    public async Task RunAsync_PlanOfEveryScenario_PassesTheFuse()
    {
        foreach (var scenario in ScenarioCatalog.Default.All)
        {
            var console = new ScriptedConsole();
            var services = TestServices.Create(console);

            var code = await ProbeApp.RunAsync(["plan", scenario.Id], services, TestContext.Current.CancellationToken);

            Assert.Equal(ExitCodes.Completed, code);
            Assert.DoesNotContain("<line withheld:", console.Text);
        }
    }
}
