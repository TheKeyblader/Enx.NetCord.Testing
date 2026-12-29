using Enx.NetCord.Testing.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Gateway.LatencyTimers;
using NetCord.Gateway.ReconnectStrategies;
using NetCord.Gateway.WebSockets;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>M5-01: the real host of a sharded bot, wired by <c>AddFakeDiscord</c> (ADR 0010, § 1 and § 2).</summary>
public sealed class ShardedGatewayHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("hosting:sharded")]
    public async Task StartAsync_NoShardCount_StartsOneShardWithoutAskingDiscord()
    {
        await using var discord = FakeDiscord.Create();
        using var host = Build(discord);

        await host.StartAsync(Ct);

        var client = host.Services.GetRequiredService<ShardedGatewayClient>();
        Assert.Equal(WebSocketStatus.Ready, Assert.Single(client).Status);
        Assert.Same(discord.Token, client.Token);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("hosting:sharded")]
    public async Task StartAsync_ThreeShards_AreAllReadyAndRunTheCommandsOfTheirGuilds()
    {
        await using var discord = FakeDiscord.Create();
        var guilds = Enumerable.Range(0, 6).Select(i => discord.Seed.Guild($"Guild {i}")).ToList();
        var builder = HostingTestSupport.CreateBuilder();
        builder
            .Services.AddSingleton<HostedGreeter>()
            .AddDiscordShardedGateway(options => options.TotalShardCount = 3)
            .AddApplicationCommands()
            .AddFakeDiscord(discord);
        using var host = builder.Build();
        host.AddApplicationCommandModule<HostedCommandModule>();

        // In one bucket: with NetCord's own default, two buckets more would cost ten real seconds.
        await host.StartAsync(Ct);

        var client = host.Services.GetRequiredService<ShardedGatewayClient>();
        Assert.Equal([0, 1, 2], client.Select(shard => shard.Shard!.Value.Id));
        Assert.All(client, shard => Assert.Equal(WebSocketStatus.Ready, shard.Status));
        discord.Recorded.ShouldNotHaveRequested("GET /gateway/bot");
        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
        foreach (var guild in guilds)
        {
            var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
            var result = await discord.Interactions.SlashCommand("where", alice, general.Id).DispatchAsync(Ct);
            result.ShouldHaveRespondedWithMessage(message =>
                message.Content.EndsWith($", shard {(guild.Id >> 22) % 3}", StringComparison.Ordinal)
            );
        }
    }

    [Fact]
    [Parity("hosting:sharded")]
    public async Task UseFakeDiscord_ShardedHostBuilder_WiresTheSameWay()
    {
        await using var discord = FakeDiscord.Create();
        using var host = new HostBuilder().UseDiscordShardedGateway(options => options.TotalShardCount = 2).UseFakeDiscord(discord).Build();

        await host.StartAsync(Ct);

        var client = host.Services.GetRequiredService<ShardedGatewayClient>();
        Assert.Equal([WebSocketStatus.Ready, WebSocketStatus.Ready], client.Select(shard => shard.Status));
        Assert.Same(discord.Token, client.Token);
    }

    [Fact]
    [Parity("hosting:sharded")]
    public async Task Disconnect_OneShardOfTheHost_ReconnectsItAlone()
    {
        await using var discord = FakeDiscord.Create();
        using var host = Build(discord, options => options.TotalShardCount = 3);
        await host.StartAsync(Ct);
        var client = host.Services.GetRequiredService<ShardedGatewayClient>();
        var sessions = client.Select(shard => shard.SessionId).ToList();

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.InvalidSequence, client[1]); // ends the session: a new one
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal([true, false, true], client.Select((shard, i) => shard.SessionId == sessions[i]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddFakeDiscord_SeamsOfTheBot_KeepItsTimeAndReplaceItsTransport(bool factories)
    {
        await using var discord = FakeDiscord.Create();
        var (reconnect, latency, limiter) = (new ReconnectStrategy(), new LatencyTimer(), new GatewayRateLimiterProvider(100, 1));
        var (transport, compression) = (new WebSocketConnectionProvider(), new ZLibGatewayCompression());
        using var host = Build(discord, options =>
        {
            options.TotalShardCount = 4;
            options.MaxConcurrency = 2;
            options.ShardRange = 1..3;
            options.Intents = GatewayIntents.Guilds;
            options.Hostname = "gateway.discord.gg";
            if (factories)
            {
                options.ReconnectStrategyFactory = shard => shard.Id == 1 ? reconnect : null;
                options.LatencyTimerFactory = _ => latency;
                options.RateLimiterProviderFactory = _ => limiter;
                options.WebSocketConnectionProviderFactory = _ => transport;
                options.CompressionFactory = _ => compression;
            }
            else
            {
                options.ReconnectStrategy = reconnect;
                options.LatencyTimer = latency;
                options.RateLimiterProvider = limiter;
                options.WebSocketConnectionProvider = transport;
                options.Compression = compression;
            }
        });

        var options = host.Services.GetRequiredService<IOptions<ShardedGatewayClientOptions>>().Value;
        var shard = new Shard(1, 4);

        Assert.Equal((4, 2, 1..3), (options.TotalShardCount, options.MaxConcurrency, options.ShardRange));
        Assert.Equal(GatewayIntents.Guilds, options.Intents);
        Assert.Equal("fake.discord.test", options.Hostname);
        Assert.IsType<FakeWebSocketConnectionProvider>(options.WebSocketConnectionProviderFactory!(shard));
        Assert.IsType<UncompressedGatewayCompression>(options.CompressionFactory!(shard));
        Assert.Same(reconnect, options.ReconnectStrategyFactory!(shard));
        Assert.Same(latency, options.LatencyTimerFactory!(shard));
        Assert.Same(limiter, options.RateLimiterProviderFactory!(shard));

        // NetCord refuses a value next to its factory.
        Assert.Null(options.WebSocketConnectionProvider);
        Assert.Null(options.Compression);
        Assert.Null(options.ReconnectStrategy);
        Assert.Null(options.LatencyTimer);
        Assert.Null(options.RateLimiterProvider);
        Assert.NotNull(host.Services.GetRequiredService<ShardedGatewayClient>());
        if (factories)
        {
            Assert.IsType<ImmediateReconnectStrategy>(options.ReconnectStrategyFactory(new Shard(2, 4)));
        }
    }

    public static TheoryData<string> Seams =>
        [
            nameof(ShardedGatewayClientOptions.WebSocketConnectionProvider),
            nameof(ShardedGatewayClientOptions.Compression),
            nameof(ShardedGatewayClientOptions.ReconnectStrategy),
            nameof(ShardedGatewayClientOptions.RateLimiterProvider),
            nameof(ShardedGatewayClientOptions.LatencyTimer),
        ];

    [Theory]
    [MemberData(nameof(Seams))]
    public async Task StartAsync_ValueAndFactoryOfTheSameSeam_FailsAsInProduction(string seam)
    {
        await using var discord = FakeDiscord.Create();
        using var host = Build(discord, options =>
        {
            switch (seam)
            {
                case nameof(ShardedGatewayClientOptions.WebSocketConnectionProvider):
                    options.WebSocketConnectionProvider = new WebSocketConnectionProvider();
                    options.WebSocketConnectionProviderFactory = _ => null;
                    break;
                case nameof(ShardedGatewayClientOptions.Compression):
                    options.Compression = new UncompressedGatewayCompression();
                    options.CompressionFactory = _ => null;
                    break;
                case nameof(ShardedGatewayClientOptions.ReconnectStrategy):
                    options.ReconnectStrategy = new ReconnectStrategy();
                    options.ReconnectStrategyFactory = _ => null;
                    break;
                case nameof(ShardedGatewayClientOptions.RateLimiterProvider):
                    options.RateLimiterProvider = NullRateLimiterProvider.Instance;
                    options.RateLimiterProviderFactory = _ => null;
                    break;
                default:
                    options.LatencyTimer = new LatencyTimer();
                    options.LatencyTimerFactory = _ => null;
                    break;
            }
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.StartsWith($"Cannot specify both '{seam}' and '{seam}Factory'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_ShardRangeWithoutTotal_FailsAsInProduction()
    {
        await using var discord = FakeDiscord.Create();
        using var host = Build(discord, options => options.ShardRange = 0..2);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(nameof(ShardedGatewayClientOptions.TotalShardCount), error.Message, StringComparison.Ordinal);
    }

    private static IHost Build(FakeDiscord discord, Action<ShardedGatewayClientOptions>? configure = null)
    {
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordShardedGateway(configure ?? (_ => { })).AddFakeDiscord(discord);
        return builder.Build();
    }
}
