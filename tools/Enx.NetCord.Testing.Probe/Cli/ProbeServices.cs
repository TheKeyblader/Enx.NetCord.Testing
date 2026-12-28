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

    /// <summary>
    /// The next line typed, without a prompt, while something else is awaited (a human step); <see langword="null"/> at the end of the
    /// input. A line typed after the wait was cancelled is not lost: the next read gets it. A console that reads nothing never answers.
    /// </summary>
    Task<string?> WaitLineAsync(CancellationToken cancellationToken) =>
        new TaskCompletionSource<string?>().Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Drops the lines already typed, so that a line typed between two gestures does not answer the next one. A console that reads
    /// nothing has none.
    /// </summary>
    void DiscardTypedLines() { }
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

    /// <summary>NetCord's own REST client over the probe handler; <see langword="null"/> when the session has none.</summary>
    IProbeNetCordRest? NetCordRest => null;
}

/// <summary>What a launch asks of the session factory.</summary>
/// <param name="NeedsSecondBot">True when a chosen scenario authenticates as the second bot.</param>
internal sealed record SessionRequest(bool NeedsSecondBot);

/// <summary>Everything the commands depend on; <c>Program</c> wires the real ones, the tests wire fakes.</summary>
internal sealed class ProbeServices
{
    private readonly GuardedConsole _console = null!;

    /// <summary>
    /// Where the commands write. Whatever console is given is wrapped in a <see cref="GuardedConsole"/>, so that no line or
    /// prompt of any command can skip the sweep and the fuse.
    /// </summary>
    public required IProbeConsole Console
    {
        get => _console;
        init => _console = new GuardedConsole(value, () => ActiveRedactor);
    }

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

    /// <summary>Writes the message of a failed launch; swept and fused like every other line.</summary>
    public void Report(string text) => Console.WriteLine(text);

    /// <summary>
    /// The text as the console would show it (swept, then fused), for a caller that reworks it before writing it: the fuse
    /// must see the token shape before another replacement can break it.
    /// </summary>
    public string Screen(string text) => _console.Screen(text);

    /// <summary>Why the run must stop after a line was withheld by the fuse; <see langword="null"/> while none was.</summary>
    public string? ConsoleLeak => _console.Leak;

    /// <summary>Stops the run when the fuse withheld a console line (ADR 0015 section 5).</summary>
    public void StopOnConsoleLeak()
    {
        if (ConsoleLeak is { } leak)
        {
            throw new RedactionFailureException(leak);
        }
    }
}

/// <summary>A guard refused the launch (exit code 2).</summary>
internal sealed class ProbeRefusalException(string message) : Exception(message);

/// <summary>
/// The console of every command: each line and prompt is swept by the redactor of the open session, when there is one, then
/// tested by the fuse. A line that still holds a token shape is withheld and remembered; writing never throws, so that the
/// lines that follow it (a cleanup to finish by hand) still show.
/// </summary>
internal sealed class GuardedConsole(IProbeConsole inner, Func<Redactor?> redactor) : IProbeConsole
{
    /// <summary>The reason of the first withheld line, or <see langword="null"/>.</summary>
    public string? Leak { get; private set; }

    /// <inheritdoc />
    public void WriteLine(string text) => inner.WriteLine(Screen(text));

    /// <inheritdoc />
    public string? ReadLine(string prompt) => inner.ReadLine(Screen(prompt));

    /// <inheritdoc />
    public Task<string?> WaitLineAsync(CancellationToken cancellationToken) => inner.WaitLineAsync(cancellationToken);

    /// <inheritdoc />
    public void DiscardTypedLines() => inner.DiscardTypedLines();

    /// <summary>Sweeps, then fuses: what is returned is safe to show.</summary>
    public string Screen(string text)
    {
        var swept = redactor()?.Sweep(text) ?? text;
        if (!Redactor.TryFindLeak(swept, out var family))
        {
            return swept;
        }

        var name = family.ToString().ToLowerInvariant();
        Leak ??=
            $"A '{name}' token shape was still present in a console line after masking: the run stops. Regenerate the token if it was real.";
        return $"<line withheld: a '{name}' token shape was still present after masking; regenerate the token if it was real>";
    }
}

/// <summary>Writes to a <see cref="TextWriter"/>; the commands reach it through <see cref="GuardedConsole"/>.</summary>
internal sealed class WriterConsole(TextWriter output, Func<string?> readLine, Func<Task, bool>? returnsAtOnce = null) : IProbeConsole
{
    // A blocking read cannot be cancelled: the one in flight is kept, and whoever reads next takes its line.
    private Task<string?>? _pending;

    // Says whether a read that has begun returns at once, which is how a line already in the input is found. Only time can tell on a
    // real input; a test knows what it has typed and answers without a clock.
    private readonly Func<Task, bool> _returnsAtOnce = returnsAtOnce ?? (static read => read.Wait(TimeSpan.FromMilliseconds(100)));

    /// <inheritdoc />
    public void WriteLine(string text) => output.WriteLine(text);

    /// <inheritdoc />
    public string? ReadLine(string prompt)
    {
        output.Write(prompt);
        output.Flush();
        var pending = Interlocked.Exchange(ref _pending, null);
        return pending is null ? readLine() : pending.GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public async Task<string?> WaitLineAsync(CancellationToken cancellationToken)
    {
        var pending = _pending ??= Read();
        var line = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
        // Only if it is still the one in flight: a discard may have moved on.
        _ = Interlocked.CompareExchange(ref _pending, null, pending);
        return line;
    }

    /// <inheritdoc />
    public void DiscardTypedLines()
    {
        // A line typed while nothing was read waits in the input: only a read finds it. Read for as long as lines come at once, and
        // keep the read that waits. The end of the input is not a line: it stays for the next read.
        while (true)
        {
            var pending = _pending ??= Read();
            if (!_returnsAtOnce(pending) || pending.Result is null)
            {
                return;
            }

            _pending = null;
        }
    }

    // A thread of its own: the read blocks for as long as nothing is typed. Returns once that thread runs, so that a late start is never
    // taken for an input with nothing in it.
    private Task<string?> Read()
    {
        var begun = new TaskCompletionSource();
        var read = Task.Factory.StartNew(
            () =>
            {
                begun.SetResult();
                return readLine();
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );
        begun.Task.Wait();
        return read;
    }
}
