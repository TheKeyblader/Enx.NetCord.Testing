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
/// The answers are constants. One shard is recommended whatever the guilds of the bot, and the session start limit never decreases: the fake
/// refuses no IDENTIFY for its rate, so a client that starts as many shards as it wants never has to wait.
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
