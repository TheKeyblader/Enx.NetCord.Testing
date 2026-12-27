using System.Collections.Concurrent;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Logging;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// Creates real NetCord gateway clients wired to the fake (ADR 0009, § 9): the caller's configuration is kept, except the
/// transport, which is always the fake's, and the time seams, replaced when the caller did not set them.
/// </summary>
internal static class GatewayClientFactory
{
    /// <summary>
    /// Creates a caller-owned gateway client. Its <see cref="GatewayClient.Rest"/> has its own handler and no-wait rate limit
    /// manager, as <see cref="RestClientFactory.Create"/> gives a REST client; disposing the gateway client disposes it too.
    /// </summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="token">The token the client authenticates with.</param>
    /// <param name="configuration">The bot's configuration, or <see langword="null"/>.</param>
    /// <returns>A new <see cref="GatewayClient"/>.</returns>
    public static GatewayClient Create(
        RestPipelineContext context,
        FakeGatewayServer server,
        IEntityToken token,
        GatewayClientConfiguration? configuration
    ) => new(token, CreateConfiguration(context, server, configuration));

    /// <summary>Creates a caller-owned sharded gateway client; every shard gets its own provider.</summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="token">The token the client and its shards authenticate with.</param>
    /// <param name="configuration">The bot's configuration, or <see langword="null"/>.</param>
    /// <returns>A new <see cref="ShardedGatewayClient"/>.</returns>
    public static ShardedGatewayClient CreateSharded(
        RestPipelineContext context,
        FakeGatewayServer server,
        IEntityToken token,
        ShardedGatewayClientConfiguration? configuration
    ) => new(token, CreateShardedConfiguration(context, server, configuration));

    /// <summary>
    /// Builds the configuration of one gateway client from the caller's. Always the fake's: WebSocket provider (new per
    /// client), <see cref="UncompressedGatewayCompression"/>, sentinel hostname, REST handler and rate limit manager. Kept
    /// when set, replaced otherwise: reconnect strategy (one attempt, no delay), rate limiter
    /// (<see cref="NullRateLimiterProvider"/>), latency timer (on the fake's clock). Wrapped: the logger
    /// (<see cref="FakeGatewayLogger"/>), which receives every call. Everything else is the caller's. The
    /// caller's configuration is not modified; every call returns new instances.
    /// </summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="configuration">The bot's configuration, or <see langword="null"/> for NetCord's defaults.</param>
    /// <returns>A new configuration.</returns>
    public static GatewayClientConfiguration CreateConfiguration(
        RestPipelineContext context,
        FakeGatewayServer server,
        GatewayClientConfiguration? configuration = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(server);
        var provider = server.CreateProvider();
        return new()
        {
            // Transport: always the fake's.
            WebSocketConnectionProvider = provider,
            Compression = new UncompressedGatewayCompression(),
            Hostname = context.Hostname,

            // The fallback NetCord makes on the logger of the client, which the wrapped one below would hide from it.
            RestClientConfiguration = CreateRestConfiguration(
                context,
                configuration?.RestClientConfiguration,
                configuration?.Logger as IRestLogger
            ),

            // Time seams: the caller's when set, otherwise ones that never wait (ADR 0009, § 4).
            ReconnectStrategy = configuration?.ReconnectStrategy ?? new ImmediateReconnectStrategy(provider),
            RateLimiterProvider = configuration?.RateLimiterProvider ?? NullRateLimiterProvider.Instance,
            LatencyTimer = configuration?.LatencyTimer ?? new TimeProviderLatencyTimer(context.TimeProvider),

            // The bot's own settings.
            DefaultMessageProperties = configuration?.DefaultMessageProperties,
            Version = configuration?.Version,
            CacheProvider = configuration?.CacheProvider,
            Intents = configuration?.Intents,
            ConnectionProperties = configuration?.ConnectionProperties,
            LargeThreshold = configuration?.LargeThreshold,
            Presence = configuration?.Presence,
            Shard = configuration?.Shard,
            Logger = new FakeGatewayLogger(configuration?.Logger, context, provider),
        };
    }

    /// <summary>
    /// Builds the configuration of a sharded client with the rules of <see cref="CreateConfiguration"/>, per shard factory.
    /// <c>TotalShardCount</c> defaults to one shard when neither it nor <c>ShardRange</c> is set: what <c>GET /gateway/bot</c> recommends,
    /// without a request the test did not make (ADR 0009, amendment 09C, 15). A <c>ShardRange</c> alone is passed on as is, for NetCord to refuse
    /// it as in production. <c>MaxConcurrency</c> defaults to the shard count, so that every shard starts in one bucket without NetCord's five
    /// real seconds between buckets. Both are then set, so a client of the fake never asks <c>GET /gateway/bot</c> by itself.
    /// </summary>
    /// <param name="context">The shared pipeline configuration.</param>
    /// <param name="server">The fake's Gateway.</param>
    /// <param name="configuration">The bot's configuration, or <see langword="null"/>.</param>
    /// <returns>A new configuration.</returns>
    public static ShardedGatewayClientConfiguration CreateShardedConfiguration(
        RestPipelineContext context,
        FakeGatewayServer server,
        ShardedGatewayClientConfiguration? configuration = null
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(server);
        var clock = context.TimeProvider;
        var totalShardCount = configuration?.TotalShardCount ?? (configuration?.ShardRange is null ? 1 : null);
        var reconnect = configuration?.ReconnectStrategyFactory;
        var rateLimiter = configuration?.RateLimiterProviderFactory;
        var latency = configuration?.LatencyTimerFactory;
        var logger = configuration?.LoggerFactory;

        // The strategy of a shard needs the provider of that shard. NetCord builds a shard by calling the provider factory, then the strategy
        // factory; each start of the client builds new shards, so the last provider wins.
        var providers = new ConcurrentDictionary<int, FakeWebSocketConnectionProvider>();
        return new()
        {
            WebSocketConnectionProviderFactory = shard => providers[shard.Id] = server.CreateProvider(),
            CompressionFactory = _ => new UncompressedGatewayCompression(),
            Hostname = context.Hostname,
            RestClientConfiguration = CreateRestConfiguration(context, configuration?.RestClientConfiguration),

            ReconnectStrategyFactory = shard =>
                reconnect?.Invoke(shard) ?? new ImmediateReconnectStrategy(providers.GetValueOrDefault(shard.Id)),
            RateLimiterProviderFactory = shard => rateLimiter?.Invoke(shard) ?? NullRateLimiterProvider.Instance,
            LatencyTimerFactory = shard => latency?.Invoke(shard) ?? new TimeProviderLatencyTimer(clock),
            MaxConcurrency = configuration?.MaxConcurrency ?? totalShardCount,
            TotalShardCount = totalShardCount,
            ShardRange = configuration?.ShardRange,

            DefaultMessagePropertiesFactory = configuration?.DefaultMessagePropertiesFactory,
            VersionFactory = configuration?.VersionFactory,
            CacheProviderFactory = configuration?.CacheProviderFactory,
            IntentsFactory = configuration?.IntentsFactory,
            ConnectionPropertiesFactory = configuration?.ConnectionPropertiesFactory,
            LargeThresholdFactory = configuration?.LargeThresholdFactory,
            PresenceFactory = configuration?.PresenceFactory,

            // Without a shard, NetCord looks for the logger of the REST client: the caller's as is, so that it is found when it is an IRestLogger.
            // With one, NetCord built the provider of the shard before.
            LoggerFactory = shard =>
                shard is { } s
                    ? new FakeGatewayLogger(logger?.Invoke(shard), context, providers.GetValueOrDefault(s.Id))
                    : logger?.Invoke(null),
        };
    }

    /// <summary>
    /// Builds the REST configuration of a gateway client: <see cref="RestClientFactory.CreateConfiguration"/> (hostname,
    /// handler, no-wait rate limit manager, never duplicated), plus the caller's version, default request properties and logger, or
    /// <paramref name="fallbackLogger"/> when that one is not set.
    /// </summary>
    private static RestClientConfiguration CreateRestConfiguration(
        RestPipelineContext context,
        RestClientConfiguration? caller,
        IRestLogger? fallbackLogger = null
    )
    {
        var fake = RestClientFactory.CreateConfiguration(context);
        return new()
        {
            Hostname = fake.Hostname,
            RequestHandler = fake.RequestHandler,
            RateLimitManager = fake.RateLimitManager,
            Version = caller?.Version,
            DefaultRequestProperties = caller?.DefaultRequestProperties,
            Logger = caller?.Logger ?? fallbackLogger,
        };
    }
}
