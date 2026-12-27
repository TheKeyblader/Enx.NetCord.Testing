using System.Globalization;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Text;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>The NetCord calls the tool makes, on one client built over one request handler.</summary>
internal interface IProbeNetCordCalls : IDisposable
{
    /// <summary><c>SendInteractionResponseAsync</c> of the client.</summary>
    Task<InteractionCallbackResponse?> SendInteractionResponseAsync(
        ulong interactionId,
        string interactionToken,
        InteractionCallbackProperties callback,
        bool withResponse,
        CancellationToken cancellationToken
    );
}

/// <summary>
/// Builds a NetCord REST client of its own (never the <c>Rest</c> of a Gateway client) over a request handler. The only real
/// implementation is in the live-session factory.
/// </summary>
internal interface IProbeNetCordRest
{
    /// <summary>A client whose every request goes through <paramref name="handler"/>.</summary>
    IProbeNetCordCalls Create(IRestRequestHandler handler);
}

/// <summary>Carries a response the transport could not give NetCord back to the caller of the NetCord method.</summary>
internal sealed class NetCordStoppedException() : Exception("The probe transport gave no response to hand to NetCord.");

/// <summary>
/// The request handler of that client: it turns the message NetCord wrote into the one request the step declared, sent by the probe
/// transport, so that the same guards and the same journal apply (<c>via: "netcord"</c>). A message that is not the declared method and
/// path, or a second message, is refused and never sent. NetCord gets the status and the body, without any rate-limit header: replays
/// belong to the transport.
/// </summary>
internal sealed class NetCordRequestHandler(IProbeRestTransport transport, ProbeRestRequest declared) : IRestRequestHandler
{
    /// <summary>What the transport answered to the one request, or <see langword="null"/> when NetCord sent nothing.</summary>
    public ProbeRestResponse? Response { get; private set; }

    /// <summary>
    /// What the transport threw (the redaction fuse, the journal, an abort), kept as it was: NetCord's method may swallow or wrap
    /// it, and the caller rethrows it so that the run stops as it does for any other step.
    /// </summary>
    public ExceptionDispatchInfo? TransportFailure { get; private set; }

    private int _sent;

    /// <inheritdoc />
    public void AddDefaultHeader(string name, IEnumerable<string> values)
    {
        // The transport writes its own User-Agent and Authorization; NetCord's defaults are not forwarded.
    }

    /// <inheritdoc />
    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken = default)
    {
        var uri = request.RequestUri ?? throw new ProbeGuardException("NetCord sent a request without a URI.");
        var prefix = new Uri(ProbeHttpHandler.ApiBase).AbsolutePath;
        var path = uri.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal) ? uri.AbsolutePath[prefix.Length..] : uri.AbsolutePath;
        if (request.Method != declared.Method || path != declared.Path || Interlocked.Increment(ref _sent) > 1)
        {
            throw new ProbeGuardException("NetCord tried to send another request than the one the step declares: it was not sent.");
        }

        string? body = null;
        if (request.Content is { } content)
        {
            var type = content.Headers.ContentType?.MediaType;
            if (type != "application/json")
            {
                throw new ProbeGuardException(
                    string.Create(CultureInfo.InvariantCulture, $"NetCord wrote a {type ?? "typeless"} body: only JSON is sent this way.")
                );
            }

            body = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            Response = await transport
                .SendAsync(declared with { Query = Parse(uri.Query), Body = body, Via = "netcord" }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            TransportFailure = ExceptionDispatchInfo.Capture(exception);
            throw;
        }

        if (Response.Failure != RestFailure.None)
        {
            throw new NetCordStoppedException();
        }

        return new HttpResponseMessage((HttpStatusCode)Response.Status)
        {
            Content = new StringContent(Response.BodyText, Encoding.UTF8, "application/json"),
            RequestMessage = request,
        };
    }

    /// <inheritdoc />
    public void Dispose() { }

    private static IReadOnlyList<KeyValuePair<string, string>> Parse(string query) =>
        [
            .. query
                .TrimStart('?')
                .Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Select(pair => pair.Split('=', 2))
                .Select(parts =>
                    KeyValuePair.Create(
                        Uri.UnescapeDataString(parts[0]),
                        parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty
                    )
                ),
        ];
}
