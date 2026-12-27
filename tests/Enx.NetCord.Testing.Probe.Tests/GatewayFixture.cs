using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>A Gateway runtime over scripted transports, with its journal, its virtual clock and its session.</summary>
internal sealed class GatewayFixture
{
    public GatewayFixture(
        int plannedIdentify = 20,
        TimeSpan? spacing = null,
        int slack = 10,
        IdentifyPacer? pacer = null,
        ObservedTimeProvider? time = null,
        ProbeConfiguration? configuration = null
    )
    {
        Configuration = configuration ?? Ids.Configuration();
        Time = time ?? new ObservedTimeProvider(new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero));
        Journal = new MemoryJournal(time: Time);
        Credentials = new ProbeCredentials(Journal.Redactor, FakeTokens.Bot());
        Transports = new ScriptedGatewayTransports();
        Runtime = new GatewayRuntime(
            Transports,
            Journal.Writer,
            Configuration,
            Credentials,
            Time,
            new GatewaySettings(plannedIdentify, 1, spacing ?? TimeSpan.FromSeconds(5.5), slack),
            pacer
        );
        Runtime.Privacy.BotId = Ids.Bot;
        Session = new GatewaySession(Runtime, Journal.Writer, Journal.Redactor);
    }

    /// <summary>The configuration of the runtime and of the runner.</summary>
    public ProbeConfiguration Configuration { get; }

    public ObservedTimeProvider Time { get; }

    public MemoryJournal Journal { get; }

    public ProbeCredentials Credentials { get; }

    public ScriptedGatewayTransports Transports { get; }

    public GatewayRuntime Runtime { get; }

    public GatewaySession Session { get; }

    /// <summary>What the runner says to the user: a test plays the gesture when it reads the instruction.</summary>
    public Action<string> Say { get; set; } = _ => { };

    /// <summary>What the user types while a human step waits; <see langword="null"/>: nothing.</summary>
    public Func<CancellationToken, Task<string?>>? Typed { get; set; }

    /// <summary>Drops the lines typed before a human step shows its instruction.</summary>
    public Action? DiscardTyped { get; set; }

    /// <summary>The NetCord REST client of the <c>NetCord</c> steps; <see langword="null"/>: the session has none.</summary>
    public IProbeNetCordRest? NetCordRest { get; set; }

    /// <summary>Puts the guard of a real run between the runner and the scripted transport, with the bot known.</summary>
    public bool Guarded { get; set; }

    /// <summary>What the guard stopped, when <see cref="Guarded"/>.</summary>
    public List<string> Refusals { get; } = [];

    /// <summary>A scenario runner over this runtime and a scripted REST transport.</summary>
    public ScenarioRunner Runner(Func<ProbeRestRequest, ProbeRestResponse>? rest = null, ScriptedTransport? transport = null)
    {
        var scripted = transport ?? new ScriptedTransport(rest ?? (_ => Replies.Json(200, "{}")));
        var policy = TargetPolicy.From(Configuration);
        IProbeRestTransport sent = scripted;
        if (Guarded)
        {
            policy.KnowBot(Ids.Bot);
            sent = new GuardedTransport(scripted, policy, Refusals);
        }

        return new ScenarioRunner(
            sent,
            Journal.Writer,
            Configuration,
            policy,
            Journal.Redactor,
            new InvalidResponseBudget(),
            Time,
            text => Say(text),
            Session,
            Typed is null ? null : new TypedInput(Typed, DiscardTyped),
            NetCordRest
        );
    }

    /// <summary>The server of a handle that answers <c>IDENTIFY</c> with <c>READY</c> and a <c>GUILD_CREATE</c> per guild.</summary>
    public Func<GatewayClientSpec, HandleCapture, IGatewayClientHandle> ScriptedClient(
        Action<ScriptedWebSocketConnection, int>? afterReady = null,
        params string[] guilds
    ) =>
        Client(
            (server, shard) =>
            {
                server.Push(Wire.Hello());
                server.WhenSent(1, () =>
                {
                    server.Push(Wire.Ready("session-" + (shard + 1), 1, guilds));
                    var sequence = 2;
                    foreach (var guild in guilds)
                    {
                        server.Push(Wire.GuildCreate(guild, sequence++));
                    }

                    afterReady?.Invoke(server, shard);
                });
            }
        );

    /// <summary>A client whose server is the script of the test.</summary>
    public Func<GatewayClientSpec, HandleCapture, IGatewayClientHandle> Client(Action<ScriptedWebSocketConnection, int> server) =>
        (spec, capture) => new ScriptedGatewayClient(capture, spec, server, Transports.World);

    /// <summary>Builds a plan from a declaration.</summary>
    public static ProbePlan Plan(Action<ScenarioBuilder> describe)
    {
        var builder = new ScenarioBuilder();
        describe(builder);
        return builder.Build("UR-TEST", "test scenario");
    }

    /// <summary>Runs a plan, letting the virtual clock go while it waits.</summary>
    public async Task<RunOutcome> RunAsync(
        ProbePlan plan,
        Func<ProbeRestRequest, ProbeRestResponse>? rest = null,
        IReadOnlyList<string>? steps = null,
        ScriptedTransport? transport = null
    )
    {
        var task = Runner(rest, transport).RunAsync(plan, Settings(steps), CancellationToken.None);
        return await Time.CompleteRealAsync(task, Transports.World);
    }

    /// <summary>The kinds of the journal entries, in order.</summary>
    public IReadOnlyList<string> Kinds => [.. Journal.Entries.Select(e => e["kind"]!.GetValue<string>())];

    /// <summary>The expectation entries of a step.</summary>
    public IReadOnlyList<JsonObject> Expectations(string step) =>
        [.. Journal.Of("expectation").Where(e => e["step"]!.GetValue<string>() == step)];

    /// <summary>The verdict of every step, by number.</summary>
    public IReadOnlyDictionary<string, string> Verdicts() =>
        Journal.Of("step.end").ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());

    /// <summary>Settings of a run for the scripted runner.</summary>
    public static RunSettings Settings(IReadOnlyList<string>? steps = null) => ScenarioHarness.Settings(steps);
}
