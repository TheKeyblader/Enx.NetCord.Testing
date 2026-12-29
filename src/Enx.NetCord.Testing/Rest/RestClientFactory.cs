using NetCord.Rest;

namespace Enx.NetCord.Testing.Rest;

/// <summary>Builds the configuration that wires a real NetCord client to the fake REST transport.</summary>
internal static class RestClientFactory
{
    /// <summary>
    /// Builds the configuration every fake client uses, with a new handler and a new no-wait rate limit manager so that
    /// disposing one client affects no other. Gateway and Hosting reuse it for their own REST client. The hostname only lets
    /// the handler recognize requests: the in-memory handler, with no network fallback, is what guarantees nothing leaves the
    /// process.
    /// </summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <returns>A new configuration.</returns>
    public static RestClientConfiguration CreateConfiguration(RestPipelineContext context) =>
        new()
        {
            Hostname = context.Hostname,
            RequestHandler = new FakeRestRequestHandler(context),
            RateLimitManager = new NoWaitRateLimitManager(),
        };
}
