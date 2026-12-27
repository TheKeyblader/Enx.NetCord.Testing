using System.Net;
using System.Text;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Gateway;

/// <summary>M3-06: <c>GET /gateway</c> and <c>GET /gateway/bot</c> through the real NetCord <see cref="RestClient"/> (ADR 0009, § 6).</summary>
public sealed class GatewayRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("GET /gateway")]
    public async Task GetGatewayAsync_Bot_ReturnsTheUrlReadyGivesToResume()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var url = await client.Rest.GetGatewayAsync(cancellationToken: Ct);

        Assert.Equal("wss://fake.discord.test", url);
        var ready = Assert.Single(discord.GatewayServer.Frames.Snapshot(), frame => frame.EventName == "READY").ReadPayload()!.Value;
        Assert.Equal(ready.GetProperty("d").GetProperty("resume_gateway_url").GetString(), url);
        discord.Recorded.ShouldHaveRequestedOnce("GET /gateway");
    }

    [Fact, Parity("GET /gateway")]
    public async Task GetGatewayAsync_WithoutToken_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var anonymous = discord.CreateAnonymousRestClient();

        Assert.Equal("wss://fake.discord.test", await anonymous.GetGatewayAsync(cancellationToken: Ct));
    }

    [Fact, Parity("GET /gateway/bot")]
    public async Task GetGatewayBotAsync_Bot_RecommendsOneShardAndNoWait()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var gateway = await rest.GetGatewayBotAsync(cancellationToken: Ct);

        Assert.Equal(("wss://fake.discord.test", 1), (gateway.Url, gateway.ShardCount));
        var limit = gateway.SessionStartLimit;
        Assert.Equal((1000, 1000, TimeSpan.Zero, 1), (limit.Total, limit.Remaining, limit.ResetAfter, limit.MaxConcurrency));
        Assert.Equal(
            """{"url":"wss://fake.discord.test","shards":1,"session_start_limit":{"total":1000,"remaining":1000,"reset_after":0,"max_concurrency":1}}""",
            discord.Recorded.Requests[^1].ResponseBody?.GetRawText()
        );
    }

    [Fact, Parity("GET /gateway/bot")]
    public async Task GetGatewayBotAsync_AfterSessionsStarted_KeepsTheSameLimit()
    {
        // A choice of the fake (ADR 0009, § 6): Discord counts the session starts, the fake refuses none.
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 3 });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var gateway = await sharded.Rest.GetGatewayBotAsync(cancellationToken: Ct);

        Assert.Equal((1, 1000), (gateway.ShardCount, gateway.SessionStartLimit.Remaining));
    }

    [Fact, Parity("GET /gateway/bot"), Parity("http:401")]
    public async Task GetGatewayBotAsync_WithoutToken_Returns401()
    {
        await using var discord = FakeDiscord.Create();
        using var anonymous = discord.CreateAnonymousRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => anonymous.GetGatewayBotAsync(cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact, Parity("GET /gateway/bot"), Parity("http:401")]
    public async Task GetGatewayBotAsync_TokenOfAnotherBot_Returns401()
    {
        await using var discord = FakeDiscord.Create();
        var otherId = Convert.ToBase64String(Encoding.ASCII.GetBytes("424242424242424242")).TrimEnd('=');
        using var stranger = new RestClient(
            new BotToken(otherId + ".other.token"),
            global::Enx.NetCord.Testing.Rest.RestClientFactory.CreateConfiguration(discord.RestContext)
        );

        var exception = await Assert.ThrowsAsync<RestException>(() => stranger.GetGatewayBotAsync(cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact, Parity("GET /gateway/bot"), Parity("shard-routing")]
    public async Task StartAsync_ShardedClientLeftToDiscord_AsksGatewayBotAndStartsTheRecommendedShard()
    {
        // The factory of the fake always sets both counts. A client built without them, as a host may, asks the route.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var wired = global::Enx.NetCord.Testing.Gateway.GatewayClientFactory.CreateShardedConfiguration(
            discord.RestContext,
            discord.GatewayServer
        );
        using var sharded = new ShardedGatewayClient(
            discord.Token,
            new ShardedGatewayClientConfiguration
            {
                WebSocketConnectionProviderFactory = wired.WebSocketConnectionProviderFactory,
                CompressionFactory = wired.CompressionFactory,
                Hostname = wired.Hostname,
                RestClientConfiguration = wired.RestClientConfiguration,
                ReconnectStrategyFactory = wired.ReconnectStrategyFactory,
                RateLimiterProviderFactory = wired.RateLimiterProviderFactory,
                LatencyTimerFactory = wired.LatencyTimerFactory,
            }
        );

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        discord.Recorded.ShouldHaveRequestedOnce("GET /gateway/bot");
        var shard = Assert.Single(sharded).Shard!.Value;
        Assert.Equal((0, 1), (shard.Id, shard.Count));
        Assert.Equal([guild.Id], sharded[0].Cache.Guilds.Keys);
    }
}
