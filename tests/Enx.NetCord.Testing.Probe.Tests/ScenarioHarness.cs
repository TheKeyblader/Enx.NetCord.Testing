using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Runs a plan against a scripted transport: the replica of a Discord that answers what a scenario expects.</summary>
internal sealed record ScenarioHarness(ScenarioRunner Runner, MemoryJournal Journal, ScriptedTransport Transport)
{
    /// <summary>Creates a harness over <paramref name="script"/>, with the offline configuration of <see cref="Ids"/>.</summary>
    public static ScenarioHarness Create(Func<ProbeRestRequest, ProbeRestResponse> script, ProbeConfiguration? configuration = null)
    {
        var journal = new MemoryJournal();
        var transport = new ScriptedTransport(script);
        configuration ??= Ids.Configuration();
        var runner = new ScenarioRunner(
            transport,
            journal.Writer,
            configuration,
            TargetPolicy.From(configuration),
            journal.Redactor,
            new InvalidResponseBudget(),
            new FakeTimeProvider(),
            _ => { }
        );
        return new ScenarioHarness(runner, journal, transport);
    }

    /// <summary>The settings of a run for <paramref name="steps"/>, or every step.</summary>
    public static RunSettings Settings(IReadOnlyList<string>? steps = null) =>
        new(
            "101500",
            steps,
            "1.0.0+test",
            "none (0 requests, about 0 s, 0 IDENTIFY)",
            new JsonObject { ["id"] = Ids.Bot, ["username"] = "probe-bot" },
            Ids.Bot
        );

    /// <summary>The verdict of every step, by step number.</summary>
    public IReadOnlyDictionary<string, string> Verdicts() =>
        Journal.Of("step.end").ToDictionary(e => e["step"]!.GetValue<string>(), e => e["verdict"]!.GetValue<string>());

    /// <summary>The alternative the expectation of a step recognised, if any.</summary>
    public string? AlternativeOf(string step) =>
        Journal.Of("expectation").FirstOrDefault(e => e["step"]!.GetValue<string>() == step)?["alternative"]?.GetValue<string>();

    /// <summary>The request the transport saw for a step.</summary>
    public ProbeRestRequest Request(string step) => Transport.Requests.Single(r => r.Step == step);
}
