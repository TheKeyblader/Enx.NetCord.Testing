using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Logging;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Probe.Gateways;

/// <summary>
/// The logger given to the NetCord clients (ADR 0015 section 3): a message of level <c>Warning</c> or more (a frame NetCord could
/// not read, an exception of its loops) is a <c>netcord.log</c> entry, which signals a gap of the seam.
/// </summary>
internal sealed class HandleLogger(HandleCapture capture) : IGatewayLogger
{
    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning && logLevel != LogLevel.None;

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
        {
            return;
        }

        // NetCord catches what a logger throws: a redaction failure is raised again by the next entry of the run.
        capture.Runtime.Journal.Write(
            "netcord.log",
            capture.Runtime.CurrentStep,
            new JsonObject
            {
                ["handle"] = capture.Label,
                ["level"] = logLevel.ToString(),
                ["message"] = formatter(state, exception),
                ["exception"] = exception?.GetType().Name,
            }
        );
    }
}

/// <summary>
/// The REST handler of the NetCord clients: it sends nothing. The Gateway clients carry a <c>RestClient</c> that nothing here uses
/// (the sharded client would ask <c>GET /gateway/bot</c> if the shard count or the concurrency were missing, and the tool gives both);
/// whatever tried to use it would otherwise leave through a default HTTP client, outside the guards and the journal.
/// </summary>
internal sealed class RefusingRestRequestHandler : IRestRequestHandler
{
    /// <inheritdoc />
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default) =>
        throw new ProbeGuardException(
            "A NetCord Gateway client tried to send a REST request: every request goes through the probe transport."
        );

    /// <inheritdoc />
    public void AddDefaultHeader(string name, IEnumerable<string> values) { }

    /// <inheritdoc />
    public void Dispose() { }
}
