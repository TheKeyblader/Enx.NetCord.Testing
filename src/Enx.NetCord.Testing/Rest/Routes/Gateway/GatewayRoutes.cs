using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Serialization;

namespace Enx.NetCord.Testing.Rest.Routes.Gateway;

/// <summary>The handlers of <c>GET /gateway</c> and <c>GET /gateway/bot</c> (M3-06; ADR 0009, § 6).</summary>
/// <remarks>
/// <para>
/// <c>GET /gateway</c> needs no authentication, <c>GET /gateway/bot</c> needs the bot token (<c>gateway.mdx</c>): the pipeline applies both from
/// the inventory. Neither takes a parameter, so neither has a validator.
/// </para>
/// <para>
/// The answers are constants. The session start limit never decreases: the fake refuses no IDENTIFY for its rate. NetCord still obeys the
/// <c>max_concurrency</c> it reads here: a sharded client configured without <c>MaxConcurrency</c> waits five real seconds between two shards.
/// The clients of <see cref="FakeDiscord.CreateShardedGatewayClient"/> always have one, so they do not read it.
/// </para>
/// <para>
/// One shard is recommended whatever the guilds of the bot. Beyond <see cref="FakeGatewayServer.MaxGuildsPerShard"/> guilds, a client that
/// follows the recommendation is closed with 4011, where Discord would recommend more shards.
/// </para>
/// </remarks>
internal static class GatewayRoutes
{
    /// <summary>The recommended number of shards.</summary>
    internal const int RecommendedShards = 1;

    /// <summary>The session starts allowed, and always left.</summary>
    internal const int SessionStartLimit = 1000;

    /// <summary>The number of IDENTIFY requests allowed per five seconds.</summary>
    internal const int MaxConcurrency = 1;

    // Every fake has the default sentinel host (RestPipelineContext), so the URL is the one READY gives as resume_gateway_url.
    private static readonly string Url = FakeGatewayServer.UrlOf(RestPipelineContext.DefaultHostname);

    /// <summary>Gets the bindings of this family, registered in <see cref="RestRoutes.Bindings"/>.</summary>
    public static IReadOnlyList<RouteBinding> Bindings { get; } =
    [
        RouteBinding.Of("GET /gateway", GetGateway),
        RouteBinding.Of("GET /gateway/bot", GetGatewayBot),
    ];

    private static RestResult GetGateway(FakeRestRequest request)
        => RestResult.Ok(new GatewayResponse { Url = Url }, FakeDiscordJsonContext.Default.GatewayResponse);

    private static RestResult GetGatewayBot(FakeRestRequest request)
        => RestResult.Ok(
            new GatewayBotResponse
            {
                Url = Url,
                Shards = RecommendedShards,
                SessionStartLimit = new GatewayBotSessionStartLimitResponse
                {
                    Total = SessionStartLimit,
                    Remaining = SessionStartLimit,
                    ResetAfter = 0,
                    MaxConcurrency = MaxConcurrency,
                },
            },
            FakeDiscordJsonContext.Default.GatewayBotResponse);
}
