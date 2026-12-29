using System.Reflection;
using NetCord.Hosting;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>
/// M5-01: fails when NetCord.Hosting adds an option. One that carries the transport must be wired and sealed in <c>HostWiring</c>, otherwise a host
/// could reach the real Discord; then list it here (PAR-SEAM). No row of <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class HostingOptionsDriftTests
{
    /// <summary>Set by the fake, and verified at the start of the host.</summary>
    private static readonly string[] GatewayTransport =
    [
        nameof(GatewayClientOptions.Token),
        nameof(GatewayClientOptions.PublicKey),
        nameof(GatewayClientOptions.WebSocketConnectionProvider),
        nameof(GatewayClientOptions.Compression),
        nameof(GatewayClientOptions.Hostname),
        nameof(GatewayClientOptions.RestClientConfiguration),
    ];

    /// <summary>The bot's when set, otherwise the fake's; for a sharded client, a value or a factory, verified at the start of the host.</summary>
    private static readonly string[] GatewayTime =
    [
        nameof(GatewayClientOptions.ReconnectStrategy),
        nameof(GatewayClientOptions.RateLimiterProvider),
        nameof(GatewayClientOptions.LatencyTimer),
    ];

    /// <summary>Never touched; for a sharded client, a value or a factory.</summary>
    private static readonly string[] GatewayBot =
    [
        nameof(GatewayClientOptions.DefaultMessageProperties),
        nameof(GatewayClientOptions.Version),
        nameof(GatewayClientOptions.CacheProvider),
        nameof(GatewayClientOptions.Intents),
        nameof(GatewayClientOptions.ConnectionProperties),
        nameof(GatewayClientOptions.LargeThreshold),
        nameof(GatewayClientOptions.Presence),
    ];

    private static readonly string[] Gateway =
    [
        .. GatewayTransport,
        .. GatewayTime,
        .. GatewayBot,
        nameof(GatewayClientOptions.AutoStartStop),
        nameof(GatewayClientOptions.Shard),
    ];

    private static readonly string[] Sharded =
    [
        .. GatewayTransport,
        .. GatewayTime,
        .. GatewayBot,
        nameof(ShardedGatewayClientOptions.WebSocketConnectionProviderFactory),
        nameof(ShardedGatewayClientOptions.CompressionFactory),
        .. GatewayTime.Concat(GatewayBot).Select(name => name + "Factory"),
        nameof(ShardedGatewayClientOptions.AutoStartStop),
        nameof(ShardedGatewayClientOptions.MaxConcurrency),
        nameof(ShardedGatewayClientOptions.ShardRange),
        nameof(ShardedGatewayClientOptions.TotalShardCount),
    ];

    private static readonly string[] Rest =
    [
        nameof(RestClientOptions.Token),
        nameof(RestClientOptions.PublicKey),
        nameof(RestClientOptions.Hostname),
        nameof(RestClientOptions.RequestHandler),
        nameof(RestClientOptions.RateLimitManager),
        nameof(RestClientOptions.Version),
        nameof(RestClientOptions.DefaultRequestProperties),
    ];

    public static TheoryData<Type, string[]> Options =>
        new()
        {
            { typeof(GatewayClientOptions), Gateway },
            { typeof(ShardedGatewayClientOptions), Sharded },
            { typeof(RestClientOptions), Rest },
        };

    [Theory]
    [MemberData(nameof(Options))]
    public void OptionsTypes_PublicProperties_AreAllKnownToTheWiring(Type type, string[] known)
    {
        var actual = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order(StringComparer.Ordinal);

        Assert.Equal(known.Order(StringComparer.Ordinal), actual);
    }

    [Fact]
    public void DiscordOptions_Implementations_AreAllWired()
    {
        // A fourth kind of client would have its own options, which nothing would wire.
        var implementations = typeof(IDiscordOptions)
            .Assembly.GetExportedTypes()
            .Where(type => type.IsClass && type.IsAssignableTo(typeof(IDiscordOptions)));

        Assert.Equal(
            [typeof(GatewayClientOptions), typeof(RestClientOptions), typeof(ShardedGatewayClientOptions)],
            implementations.OrderBy(type => type.Name, StringComparer.Ordinal)
        );
    }
}
