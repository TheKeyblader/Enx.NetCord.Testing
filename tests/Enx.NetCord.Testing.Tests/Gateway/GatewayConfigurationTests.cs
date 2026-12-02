using System.Reflection;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Gateway.LatencyTimers;
using NetCord.Gateway.ReconnectStrategies;
using NetCord.Gateway.WebSockets;
using NetCord.Logging;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: the client factories keep the bot's configuration and replace the transport (ADR 0009, § 9), and a drift guard
/// fails when NetCord adds a configuration property the copy would silently drop. No row of <c>docs/parity</c>.
/// </summary>
public sealed class GatewayConfigurationTests
{
    /// <summary>Every public property of <see cref="GatewayClientConfiguration"/> the factory knows: replaced, defaulted or propagated.</summary>
    private static readonly string[] KnownGatewayProperties =
    [
        // Replaced by the fake's transport.
        nameof(GatewayClientConfiguration.WebSocketConnectionProvider),
        nameof(GatewayClientConfiguration.Compression),
        nameof(GatewayClientConfiguration.Hostname),
        nameof(GatewayClientConfiguration.RestClientConfiguration),

        // The caller's when set, otherwise deterministic.
        nameof(GatewayClientConfiguration.ReconnectStrategy),
        nameof(GatewayClientConfiguration.RateLimiterProvider),
        nameof(GatewayClientConfiguration.LatencyTimer),

        // The caller's.
        nameof(GatewayClientConfiguration.DefaultMessageProperties),
        nameof(GatewayClientConfiguration.Version),
        nameof(GatewayClientConfiguration.CacheProvider),
        nameof(GatewayClientConfiguration.Intents),
        nameof(GatewayClientConfiguration.ConnectionProperties),
        nameof(GatewayClientConfiguration.LargeThreshold),
        nameof(GatewayClientConfiguration.Presence),
        nameof(GatewayClientConfiguration.Shard),
        nameof(GatewayClientConfiguration.Logger),
    ];

    private static readonly string[] KnownShardedProperties =
    [
        nameof(ShardedGatewayClientConfiguration.WebSocketConnectionProviderFactory),
        nameof(ShardedGatewayClientConfiguration.CompressionFactory),
        nameof(ShardedGatewayClientConfiguration.Hostname),
        nameof(ShardedGatewayClientConfiguration.RestClientConfiguration),
        nameof(ShardedGatewayClientConfiguration.ReconnectStrategyFactory),
        nameof(ShardedGatewayClientConfiguration.RateLimiterProviderFactory),
        nameof(ShardedGatewayClientConfiguration.LatencyTimerFactory),
        nameof(ShardedGatewayClientConfiguration.MaxConcurrency),
        nameof(ShardedGatewayClientConfiguration.TotalShardCount),
        nameof(ShardedGatewayClientConfiguration.ShardRange),
        nameof(ShardedGatewayClientConfiguration.DefaultMessagePropertiesFactory),
        nameof(ShardedGatewayClientConfiguration.VersionFactory),
        nameof(ShardedGatewayClientConfiguration.CacheProviderFactory),
        nameof(ShardedGatewayClientConfiguration.IntentsFactory),
        nameof(ShardedGatewayClientConfiguration.ConnectionPropertiesFactory),
        nameof(ShardedGatewayClientConfiguration.LargeThresholdFactory),
        nameof(ShardedGatewayClientConfiguration.PresenceFactory),
        nameof(ShardedGatewayClientConfiguration.LoggerFactory),
    ];

    private static readonly string[] KnownRestProperties =
    [
        nameof(RestClientConfiguration.Hostname),
        nameof(RestClientConfiguration.RequestHandler),
        nameof(RestClientConfiguration.RateLimitManager),
        nameof(RestClientConfiguration.Version),
        nameof(RestClientConfiguration.DefaultRequestProperties),
        nameof(RestClientConfiguration.Logger),
    ];

    public static TheoryData<Type, string[]> Configurations => new()
    {
        { typeof(GatewayClientConfiguration), KnownGatewayProperties },
        { typeof(ShardedGatewayClientConfiguration), KnownShardedProperties },
        { typeof(RestClientConfiguration), KnownRestProperties },
    };

    [Theory]
    [MemberData(nameof(Configurations))]
    public void ConfigurationTypes_PublicProperties_AreAllKnownToTheFactory(Type type, string[] known)
    {
        // A property NetCord adds would be lost by the copy: list it in the factory, then here (PAR-SEAM).
        var actual = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order(StringComparer.Ordinal);

        Assert.Equal(known.Order(StringComparer.Ordinal), actual);
    }

    [Fact]
    public void CreateConfiguration_CallerConfiguration_KeepsTheBotSettingsAndReplacesTheTransport()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);
        var reconnect = new ImmediateReconnectStrategy();
        var latency = new LatencyTimer();
        var rateLimiter = new GatewayRateLimiterProvider(1, 1);
        var messageProperties = new WebSocketMessageProperties();
        var cache = ImmutableGatewayClientCacheProvider.Empty;
        var connection = ConnectionPropertiesProperties.Default;
        var presence = new PresenceProperties(UserStatusType.Online);
        var logger = new ConsoleLogger();
        var restProperties = new RestRequestProperties();
        var caller = new GatewayClientConfiguration
        {
            WebSocketConnectionProvider = new WebSocketConnectionProvider(),
            Compression = new ZLibGatewayCompression(),
            Hostname = "gateway.discord.gg",
            RestClientConfiguration = new() { Hostname = "discord.com", Version = ApiVersion.V9, DefaultRequestProperties = restProperties, Logger = logger },
            ReconnectStrategy = reconnect,
            RateLimiterProvider = rateLimiter,
            LatencyTimer = latency,
            DefaultMessageProperties = messageProperties,
            Version = ApiVersion.V10,
            CacheProvider = cache,
            Intents = GatewayIntents.GuildMessages,
            ConnectionProperties = connection,
            LargeThreshold = 100,
            Presence = presence,
            Shard = new Shard(1, 2),
            Logger = logger,
        };

        var configuration = GatewayClientFactory.CreateConfiguration(harness.Context, server, caller);

        // Transport: the fake's, silently.
        Assert.IsType<FakeWebSocketConnectionProvider>(configuration.WebSocketConnectionProvider);
        Assert.IsType<UncompressedGatewayCompression>(configuration.Compression);
        Assert.Equal(RestPipelineContext.DefaultHostname, configuration.Hostname);
        var rest = configuration.RestClientConfiguration!;
        Assert.Equal(RestPipelineContext.DefaultHostname, rest.Hostname);
        Assert.IsType<FakeRestRequestHandler>(rest.RequestHandler);
        Assert.IsType<NoWaitRateLimitManager>(rest.RateLimitManager);
        Assert.Equal(ApiVersion.V9, rest.Version);
        Assert.Same(restProperties, rest.DefaultRequestProperties);
        Assert.Same(logger, rest.Logger);

        // Everything else: the caller's.
        Assert.Same(reconnect, configuration.ReconnectStrategy);
        Assert.Same(rateLimiter, configuration.RateLimiterProvider);
        Assert.Same(latency, configuration.LatencyTimer);
        Assert.Same(messageProperties, configuration.DefaultMessageProperties);
        Assert.Equal(ApiVersion.V10, configuration.Version);
        Assert.Same(cache, configuration.CacheProvider);
        Assert.Equal(GatewayIntents.GuildMessages, configuration.Intents);
        Assert.Same(connection, configuration.ConnectionProperties);
        Assert.Equal(100, configuration.LargeThreshold);
        Assert.Same(presence, configuration.Presence);
        Assert.Equal(1, configuration.Shard!.Value.Id);
        Assert.Same(logger, configuration.Logger);

        // The caller's configuration is not modified.
        Assert.Equal("gateway.discord.gg", caller.Hostname);
        Assert.IsType<ZLibGatewayCompression>(caller.Compression);
    }

    [Fact]
    public void CreateShardedConfiguration_NoCallerConfiguration_OneShardInOneBucketWithDeterministicSeams()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);

        var configuration = GatewayClientFactory.CreateShardedConfiguration(harness.Context, server);
        var shard = new Shard(0, 1);

        Assert.Equal(1, configuration.TotalShardCount);
        Assert.Equal(1, configuration.MaxConcurrency);
        Assert.Null(configuration.ShardRange);
        Assert.Equal(RestPipelineContext.DefaultHostname, configuration.Hostname);
        Assert.IsType<FakeWebSocketConnectionProvider>(configuration.WebSocketConnectionProviderFactory!(shard));
        Assert.NotSame(configuration.WebSocketConnectionProviderFactory(shard), configuration.WebSocketConnectionProviderFactory(shard));
        Assert.IsType<UncompressedGatewayCompression>(configuration.CompressionFactory!(shard));
        Assert.IsType<ImmediateReconnectStrategy>(configuration.ReconnectStrategyFactory!(shard));
        Assert.Same(NullRateLimiterProvider.Instance, configuration.RateLimiterProviderFactory!(shard));
        Assert.IsType<TimeProviderLatencyTimer>(configuration.LatencyTimerFactory!(shard));
        Assert.IsType<FakeRestRequestHandler>(configuration.RestClientConfiguration!.RequestHandler);
    }

    [Fact]
    public void CreateShardedConfiguration_CallerConfiguration_KeepsShardCountConcurrencyAndFactories()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);
        var reconnect = new ImmediateReconnectStrategy();
        Func<Shard, GatewayIntents?> intents = _ => GatewayIntents.Guilds;
        var caller = new ShardedGatewayClientConfiguration
        {
            TotalShardCount = 4,
            ShardRange = 1..3,
            ReconnectStrategyFactory = s => s.Id == 1 ? reconnect : null,
            IntentsFactory = intents,
            Hostname = "gateway.discord.gg",
        };

        var configuration = GatewayClientFactory.CreateShardedConfiguration(harness.Context, server, caller);

        Assert.Equal(4, configuration.TotalShardCount);
        Assert.Equal(4, configuration.MaxConcurrency); // every shard in one bucket
        Assert.Equal(1..3, configuration.ShardRange);
        Assert.Same(intents, configuration.IntentsFactory);
        Assert.Same(reconnect, configuration.ReconnectStrategyFactory!(new Shard(1, 4)));
        Assert.IsType<ImmediateReconnectStrategy>(configuration.ReconnectStrategyFactory(new Shard(2, 4)));
        Assert.NotSame(reconnect, configuration.ReconnectStrategyFactory(new Shard(2, 4)));
        Assert.Equal(RestPipelineContext.DefaultHostname, configuration.Hostname);
    }

    [Fact]
    public void CreateShardedConfiguration_ExplicitMaxConcurrency_IsKept()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);

        var configuration = GatewayClientFactory.CreateShardedConfiguration(harness.Context, server, new() { TotalShardCount = 4, MaxConcurrency = 2 });

        Assert.Equal(2, configuration.MaxConcurrency);
    }

    [Fact]
    public void LatencyTimer_OnTheFakeClock_MeasuresVirtualTime()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var timer = new TimeProviderLatencyTimer(clock);

        timer.Start();
        clock.Advance(TimeSpan.FromMilliseconds(250));

        Assert.Equal(TimeSpan.FromMilliseconds(250), timer.Elapsed);
    }
}
