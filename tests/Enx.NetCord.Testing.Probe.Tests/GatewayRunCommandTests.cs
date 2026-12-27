using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary><c>run</c> with a Gateway step: the budget of IDENTIFY, the privileged intents, the transports the session gives.</summary>
public sealed class GatewayRunCommandTests
{
    private const string BotJson = $$"""{"id":"{{Ids.Bot}}","username":"probe-bot","bot":true}""";

    private sealed class Inline(string id, Action<ScenarioBuilder> describe) : IProbeScenario
    {
        public string Id => id;

        public string Title => "inline";

        public void Describe(ScenarioBuilder scenario) => describe(scenario);
    }

    private sealed class GatewaySession(FakeSession inner, IProbeGatewayTransports? gateway) : IProbeSession
    {
        public Configuration.ProbeConfiguration Configuration => inner.Configuration;

        public IProbeRestTransport Rest => inner.Rest;

        public RestRuntime Runtime => inner.Runtime;

        public IProbeGatewayTransports? Gateway => gateway;

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static Func<ProbeRestRequest, ProbeRestResponse> Server(int remaining, long flags = 0) =>
        request =>
            request.Path switch
            {
                "/users/@me" => Replies.Json(200, BotJson),
                "/applications/@me" => Replies.Json(200, $$"""{"id":"{{Ids.App}}","flags":{{flags}} }"""),
                "/users/@me/guilds" => Replies.Json(200, $$"""[{"id":"{{Ids.G1}}"}]"""),
                "/gateway/bot" => Replies.Json(
                    200,
                    $$$"""{"url":"wss://gateway.discord.gg","shards":1,"session_start_limit":{"total":1000,"remaining":{{{remaining}}},"reset_after":1000,"max_concurrency":1}}"""
                ),
                var path when path == $"/guilds/{Ids.G1}" => Replies.Json(200, """{"name":"Probe Guild"}"""),
                _ => Replies.Json(200, "{}"),
            };

    private static (ProbeServices Services, ScriptedConsole Console, ScriptedTransport Transport, ScriptedGatewayTransports Gateway) Create(
        string directory,
        IEnumerable<IProbeScenario>? scenarios,
        int remaining = 900,
        long flags = 0,
        bool withGateway = true,
        params string[] answers
    )
    {
        var console = new ScriptedConsole(answers);
        var transport = new ScriptedTransport(Server(remaining, flags));
        var gateway = new ScriptedGatewayTransports();
        var fixture = new GatewayFixture();
        gateway.Client = fixture.ScriptedClient(null, Ids.G1);
        var session = new GatewaySession(new FakeSession(transport), withGateway ? gateway : null);
        var services = TestServices.Create(console, scenarios, (_, _) => Task.FromResult<IProbeSession>(session), directory);
        return (services, console, transport, gateway);
    }

    private static IProbeScenario ConnectOnly(GatewayIntents intents = GatewayIntents.Guilds) => new Inline("UR-903", s =>
        {
            var bot = s.Gateway("bot", intents);
            s.Step("0.connect", "connect").Connect(bot);
            s.Step("9.disconnect", "close").Disconnect(bot);
        });

    // These runs never move the virtual clock: a wait that missed its wake-up would block for ever (MP-TEST-02), so each carries a guard
    // delay (a real one, which only fails the test) instead of hanging the host. It stays under the 60 s of --blame-hang-timeout, or the
    // collector would kill the host before the test fails cleanly.
    private const int GuardMilliseconds = 30_000;

    [Fact(Timeout = GuardMilliseconds)]
    public async Task RunAsync_AGatewayScenario_ReadsTheBudgetConnectsAndWritesTheGatewayEntries()
    {
        using var directory = new TempDirectory();
        var (services, console, transport, gateway) = Create(directory.Path, [ConnectOnly()], answers: "y");

        var code = await ProbeApp.RunAsync(["run", "UR-903"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Contains(transport.Requests, r => r.Path == "/gateway/bot");
        Assert.Single(gateway.Specs);
        var journalPath = Assert.Single(Directory.GetFiles(directory.Path, "*.jsonl"));
        var journal = File.ReadAllText(journalPath);
        Assert.Contains("\"kind\":\"gateway.frame\"", journal, StringComparison.Ordinal);
        Assert.Contains("\"identify\":1", journal, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeTokens.Bot(), journal, StringComparison.Ordinal);
        var summary = File.ReadAllText(Path.ChangeExtension(journalPath, ".md"));
        Assert.Contains("IDENTIFY consumed: 1", summary, StringComparison.Ordinal);
        Assert.Contains("compress=uncompressed accepted (UR-060)", summary, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d{17,}", summary);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task RunAsync_NotEnoughIdentifyLeft_IsRefusedBeforeAnyConnection()
    {
        using var directory = new TempDirectory();
        var (services, console, _, gateway) = Create(directory.Path, null, remaining: 60, answers: "UR-039");

        var code = await ProbeApp.RunAsync(["run", "UR-039"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("60 IDENTIFY left today and the plan sends 28", console.Text, StringComparison.Ordinal);
        Assert.Empty(gateway.Sockets);
        Assert.Empty(gateway.Specs);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task RunAsync_APrivilegedIntentTheApplicationDidNotActivate_IsRefusedWithWhatToTurnOn()
    {
        using var directory = new TempDirectory();
        var (services, console, _, gateway) = Create(
            directory.Path,
            [ConnectOnly(GatewayIntents.Guilds | GatewayIntents.GuildUsers)],
            flags: 0,
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-903"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("Server Members Intent (GUILD_MEMBERS)", console.Text, StringComparison.Ordinal);
        Assert.Contains("4014", console.Text, StringComparison.Ordinal);
        Assert.Empty(gateway.Specs);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task RunAsync_APrivilegedIntentThatIsActivated_Runs()
    {
        using var directory = new TempDirectory();
        const long membersIntent = 1L << 14;
        var (services, _, _, gateway) = Create(
            directory.Path,
            [ConnectOnly(GatewayIntents.Guilds | GatewayIntents.GuildUsers)],
            flags: membersIntent,
            answers: "y"
        );

        var code = await ProbeApp.RunAsync(["run", "UR-903"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Completed, code);
        Assert.Equal(GatewayIntents.Guilds | GatewayIntents.GuildUsers, gateway.Specs.Single().Intents);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task RunAsync_ASessionWithoutGatewayTransport_RefusesAGatewayScenario()
    {
        using var directory = new TempDirectory();
        var (services, console, _, _) = Create(directory.Path, [ConnectOnly()], withGateway: false, answers: "y");

        var code = await ProbeApp.RunAsync(["run", "UR-903"], services, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.Refused, code);
        Assert.Contains("no Gateway transport", console.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingIntents_OnlyThePrivilegedOnesAreChecked_AndEitherFlagOfAnIntentEnablesIt()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            s.Gateway("a", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
            s.Gateway("b", GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent);
        });

        Assert.Equal(3, Commands.GatewayPreflight.MissingIntents(0, [plan]).Count);
        Assert.Empty(Commands.GatewayPreflight.MissingIntents((1L << 15) | (1L << 13) | (1L << 19), [plan]));
        Assert.Equal(["Presence Intent (GUILD_PRESENCES)"], Commands.GatewayPreflight.MissingIntents((1L << 14) | (1L << 18), [plan]));
        Assert.Empty(
            Commands.GatewayPreflight.MissingIntents(
                0,
                [GatewayFixture.Plan(s => s.Gateway("c", GatewayIntents.Guilds | GatewayIntents.GuildMessages))]
            )
        );
    }

    [Fact]
    public void MissingIntents_TheIntentsOfARawIdentifyCountToo()
    {
        var plan = GatewayFixture.Plan(s =>
        {
            var text = s.RawGateway("text");
            var binary = s.RawGateway("binary");
            s.Step("1", "members").Raw(text, e => e.Open().Send(Frames.Identify(TokenKind.Bot, 1 | (1L << 1))));
            s.Step("2", "presences").Raw(binary, e => e.Open().Send(Frames.Binary(Frames.Identify(TokenKind.Bot, 1 | (1L << 8)))));
        });

        Assert.Equal(
            ["Server Members Intent (GUILD_MEMBERS)", "Presence Intent (GUILD_PRESENCES)"],
            Commands.GatewayPreflight.MissingIntents(0, [plan])
        );
        Assert.Empty(Commands.GatewayPreflight.MissingIntents((1L << 15) | (1L << 13), [plan]));
    }
}
