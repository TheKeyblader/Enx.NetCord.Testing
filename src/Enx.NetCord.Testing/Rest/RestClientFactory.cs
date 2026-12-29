using NetCord.Logging;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Rest;

/// <summary>Builds the configuration that wires a real NetCord client to the fake REST transport.</summary>
internal static class RestClientFactory
{
    /// <summary>
    /// Builds the REST configuration of one client, REST or gateway, with a new handler and a new no-wait rate limit
    /// manager so that disposing one client affects no other. The hostname only lets the handler recognize requests: the
    /// in-memory handler, with no network fallback, is what guarantees nothing leaves the process. Of the caller's
    /// configuration, only the version, the default request properties and the logger are kept, and it is not modified.
    /// </summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <param name="caller">The bot's configuration, or <see langword="null"/>.</param>
    /// <param name="fallbackLogger">The logger to use when the caller's configuration has none.</param>
    /// <returns>A new configuration.</returns>
    public static RestClientConfiguration CreateConfiguration(
        RestPipelineContext context,
        RestClientConfiguration? caller = null,
        IRestLogger? fallbackLogger = null
    ) =>
        new()
        {
            Hostname = context.Hostname,
            RequestHandler = new FakeRestRequestHandler(context),
            RateLimitManager = new NoWaitRateLimitManager(),
            Version = caller?.Version,
            DefaultRequestProperties = caller?.DefaultRequestProperties,
            Logger = caller?.Logger ?? fallbackLogger,
        };
}
