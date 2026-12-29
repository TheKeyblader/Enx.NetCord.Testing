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

    public static TheoryData<Type, string[]> Configurations =>
        new()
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
        var reconnect = new ReconnectStrategy();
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
            RestClientConfiguration = new()
            {
                Hostname = "discord.com",
                Version = ApiVersion.V9,
                DefaultRequestProperties = restProperties,
                Logger = logger,
            },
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
        Assert.IsType<FakeGatewayLogger>(configuration.Logger); // wrapped: Logger_OfTheCaller_ReceivesEveryCallUnchanged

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
        var reconnect = new ReconnectStrategy();
        Func<Shard, GatewayIntents?> intents = _ => GatewayIntents.Guilds;
        var caller = new ShardedGatewayClientConfiguration
        {
            TotalShardCount = 4,
            ShardRange = 1..3,
            ReconnectStrategyFactory = s => s.Id == 1 ? reconnect : null,
            IntentsFactory = intents,
            Hostname = "gateway.discord.gg",
            RestClientConfiguration = new() { Version = ApiVersion.V9 },
        };

        var configuration = GatewayClientFactory.CreateShardedConfiguration(harness.Context, server, caller);

        Assert.Equal(4, configuration.TotalShardCount);
        Assert.Equal(4, configuration.MaxConcurrency); // every shard in one bucket
        Assert.Equal(1..3, configuration.ShardRange);
        Assert.Same(intents, configuration.IntentsFactory);
        Assert.Same(reconnect, configuration.ReconnectStrategyFactory!(new Shard(1, 4)));
        Assert.IsType<ImmediateReconnectStrategy>(configuration.ReconnectStrategyFactory(new Shard(2, 4)));
        Assert.Equal(RestPipelineContext.DefaultHostname, configuration.Hostname);
        Assert.Equal(ApiVersion.V9, configuration.RestClientConfiguration!.Version);
    }

    [Fact]
    public void CreateShardedConfiguration_ExplicitMaxConcurrency_IsKept()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);

        var configuration = GatewayClientFactory.CreateShardedConfiguration(
            harness.Context,
            server,
            new() { TotalShardCount = 4, MaxConcurrency = 2 }
        );

        Assert.Equal(2, configuration.MaxConcurrency);
    }

    // ----- Logger: wrapped for the exceptions of the interaction handlers (ADR 0009, amendment 09D) --------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Logger_OfTheCaller_ReceivesEveryCallUnchanged(bool sharded)
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);
        var caller = new RecordingLogger();
        var logger = sharded
            ? GatewayClientFactory
                .CreateShardedConfiguration(harness.Context, server, new() { LoggerFactory = _ => caller })
                .LoggerFactory!(new Shard(0, 1))!
            : GatewayClientFactory.CreateConfiguration(harness.Context, server, new() { Logger = caller }).Logger!;
        var state = new object();
        var exception = new InvalidOperationException();
        Func<object, Exception?, string> formatter = static (_, _) => throw new InvalidOperationException("The fake never formats.");

        logger.Log(LogLevel.Debug, state, null, formatter);
        logger.Log(LogLevel.Error, state, exception, formatter);

        Assert.Equal([(LogLevel.Debug, state, null, formatter), (LogLevel.Error, state, exception, formatter)], caller.Calls);
        Assert.True(logger.IsEnabled(LogLevel.Warning));
        Assert.False(logger.IsEnabled(LogLevel.Debug));
    }

    [Fact]
    public void Logger_NoCallerLogger_IsNeverEnabledAndAcceptsEveryCall()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);
        var single = GatewayClientFactory.CreateConfiguration(harness.Context, server);
        var sharded = GatewayClientFactory.CreateShardedConfiguration(harness.Context, server);

        foreach (var logger in new[] { single.Logger!, sharded.LoggerFactory!(new Shard(0, 1))! })
        {
            Assert.False(logger.IsEnabled(LogLevel.Critical));
            logger.Log(LogLevel.Error, "state", new InvalidOperationException(), static (_, _) => throw new InvalidOperationException());
        }

        Assert.Null(single.RestClientConfiguration!.Logger);
        Assert.Null(sharded.LoggerFactory(null));
    }

    // NetCord gives the REST client RestClientConfiguration.Logger, otherwise the logger of the client when it is an IRestLogger too.
    [Fact]
    public void RestLogger_OfTheCaller_IsTheOneNetCordWouldUse()
    {
        using var harness = new Rest.RestTestHarness();
        var server = GatewayTestSupport.CreateServer(harness);
        var (both, rest, gatewayOnly) = (new ConsoleLogger(), new ConsoleLogger(), new RecordingLogger());

        Assert.Same(both, RestLoggerOf(new() { Logger = both }));
        Assert.Same(
            both,
            RestLoggerOf(
                new()
                {
                    Logger = both,
                    RestClientConfiguration = new() { Version = ApiVersion.V10 },
                }
            )
        );
        Assert.Same(
            rest,
            RestLoggerOf(
                new()
                {
                    Logger = both,
                    RestClientConfiguration = new() { Logger = rest },
                }
            )
        );
        Assert.Null(RestLoggerOf(new() { Logger = gatewayOnly }));

        // Sharded: NetCord asks the factory, without a shard, for the logger of the REST client. It gets the caller's, as is.
        var asked = new List<int?>();
        var sharded = GatewayClientFactory.CreateShardedConfiguration(
            harness.Context,
            server,
            new()
            {
                LoggerFactory = shard =>
                {
                    asked.Add(shard?.Id);
                    return both;
                },
            }
        );
        Assert.Empty(asked);
        Assert.Null(sharded.RestClientConfiguration!.Logger);
        Assert.Same(both, sharded.LoggerFactory!(null));
        Assert.IsType<FakeGatewayLogger>(sharded.LoggerFactory(new Shard(1, 2)));
        Assert.Equal([null, 1], asked);

        IRestLogger? RestLoggerOf(GatewayClientConfiguration caller) =>
            GatewayClientFactory.CreateConfiguration(harness.Context, server, caller).RestClientConfiguration!.Logger;
    }

    private sealed class RecordingLogger : IGatewayLogger
    {
        public List<(LogLevel Level, object? State, Exception? Exception, object Formatter)> Calls { get; } = [];

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Calls.Add((logLevel, state, exception, formatter));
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
