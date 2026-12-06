using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Enx.NetCord.Testing.Probe.Scenarios;

namespace Enx.NetCord.Testing.Probe.Cli;

/// <summary>The console as the commands see it: lines out, a prompt in. Tests script it.</summary>
internal interface IProbeConsole
{
    /// <summary>Writes a line.</summary>
    void WriteLine(string text);

    /// <summary>Shows a prompt and reads a line; <see langword="null"/> at the end of the input.</summary>
    string? ReadLine(string prompt);
}

/// <summary>The IDs file: read and written by the single live-session file; tests give a memory one.</summary>
internal interface IConfigurationStore
{
    /// <summary>Reads the configuration (user-secrets and <c>ENX_PROBE_*</c> variables); throws when a token key is present.</summary>
    ProbeConfiguration Load();

    /// <summary>Writes the given IDs to the user-secrets file, keeping the other keys.</summary>
    void Save(IReadOnlyDictionary<string, string> values);
}

/// <summary>What <c>run</c>, <c>doctor</c> and <c>sweep</c> need from a live session. The live one prompts for the token.</summary>
internal interface IProbeSession : IAsyncDisposable
{
    /// <summary>The IDs of the test guilds and accounts.</summary>
    ProbeConfiguration Configuration { get; }

    /// <summary>The REST transport.</summary>
    IProbeRestTransport Rest { get; }

    /// <summary>Credentials, guards, budget and the journal the transport writes to.</summary>
    RestRuntime Runtime { get; }

    /// <summary>The Gateway transports (NetCord clients behind the capturing provider, raw sockets); <see langword="null"/> when the session has none.</summary>
    IProbeGatewayTransports? Gateway => null;
}

/// <summary>What a launch asks of the session factory.</summary>
/// <param name="NeedsSecondBot">True when a chosen scenario authenticates as the second bot.</param>
internal sealed record SessionRequest(bool NeedsSecondBot);

/// <summary>Everything the commands depend on; <c>Program</c> wires the real ones, the tests wire fakes.</summary>
internal sealed class ProbeServices
{
    /// <summary>Where the commands write.</summary>
    public required IProbeConsole Console { get; init; }

    /// <summary>The clock.</summary>
    public required TimeProvider Time { get; init; }

    /// <summary>The known scenarios.</summary>
    public required ScenarioCatalog Catalog { get; init; }

    /// <summary>The version of the tool, with its commit.</summary>
    public required string ToolVersion { get; init; }

    /// <summary>The default log directory, resolved lazily so that <c>plan</c> does not need it.</summary>
    public required Func<string> LogDirectory { get; init; }

    /// <summary>Opens a live session (guards, configuration, token). Absent offline.</summary>
    public Func<SessionRequest, CancellationToken, Task<IProbeSession>>? OpenSession { get; init; }

    /// <summary>The IDs store of <c>configure</c>. Absent offline.</summary>
    public IConfigurationStore? ConfigurationStore { get; init; }

    /// <summary>
    /// The masking registry of the open session, set by the commands that open one, so that a message written after an
    /// unexpected failure (an exception text can carry anything) is swept like every other line.
    /// </summary>
    public Redactor? ActiveRedactor { get; set; }

    /// <summary>Writes a line to the console through <see cref="ActiveRedactor"/> when a session is open.</summary>
    public void Report(string text) => Console.WriteLine(ActiveRedactor is null ? text : ActiveRedactor.Sweep(text));
}

/// <summary>A guard refused the launch (exit code 2).</summary>
internal sealed class ProbeRefusalException(string message) : Exception(message);

/// <summary>Writes to a <see cref="TextWriter"/>, sweeping every line through the redactor when there is one.</summary>
internal sealed class WriterConsole(TextWriter output, Func<string?> readLine, Redactor? redactor = null) : IProbeConsole
{
    /// <inheritdoc />
    public void WriteLine(string text) => output.WriteLine(redactor is null ? text : redactor.Sweep(text));

    /// <inheritdoc />
    public string? ReadLine(string prompt)
    {
        output.Write(prompt);
        output.Flush();
        return readLine();
    }
}
