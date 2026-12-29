using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Gateway.LatencyTimers;
using NetCord.Gateway.ReconnectStrategies;
using NetCord.Gateway.WebSockets;
using NetCord.Hosting;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Rest;
using NetCord.Rest;
using NetCord.Rest.RateLimits;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>
/// M5-01: a host that would not lead to the fake is refused, before any hosted service starts (ADR 0010, § 1). Nothing here may reach the network:
/// a guard that failed would show a real connection. No row of <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class HostGuardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- The call -------------------------------------------------------------------------

    [Fact]
    public async Task AddFakeDiscord_NullArgument_Throws()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentNullException>("services", () => FakeDiscordHostingExtensions.AddFakeDiscord(null!, discord));
        Assert.Throws<ArgumentNullException>("discord", () => new ServiceCollection().AddFakeDiscord(null!));
        Assert.Throws<ArgumentNullException>("builder", () => FakeDiscordHostingExtensions.UseFakeDiscord(null!, discord));
        Assert.Throws<ArgumentNullException>("discord", () => new HostBuilder().UseFakeDiscord(null!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AddFakeDiscord_NoClientYet_Throws(bool configured)
    {
        await using var discord = FakeDiscord.Create();
        var services = new ServiceCollection();
        if (configured)
        {
            services.ConfigureDiscordGateway(options => options.Intents = GatewayIntents.Guilds); // configures a client, adds none
        }

        var error = Assert.Throws<InvalidOperationException>(() => services.AddFakeDiscord(discord));

        Assert.Equal(
            "The host registers no NetCord.Hosting client: call AddFakeDiscord after AddDiscordGateway, AddDiscordShardedGateway or AddDiscordRest. "
                + "A client built by hand is wired with FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or CreateRestClient instead.",
            error.Message
        );
    }

    [Fact]
    public async Task UseFakeDiscord_BeforeTheClient_ThrowsFromBuild()
    {
        await using var discord = FakeDiscord.Create();
        var builder = new HostBuilder().UseFakeDiscord(discord).UseDiscordGateway();

        var error = Assert.Throws<InvalidOperationException>(builder.Build);

        Assert.StartsWith("The host registers no NetCord.Hosting client", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddFakeDiscord_AnotherFake_Throws()
    {
        await using var first = FakeDiscord.Create();
        await using var second = FakeDiscord.Create();
        var services = new ServiceCollection().AddDiscordGateway().AddFakeDiscord(first);

        var error = Assert.Throws<InvalidOperationException>(() => services.AddFakeDiscord(second));

        Assert.Equal("Another FakeDiscord is already wired to this host: a host is wired to one fake.", error.Message);
    }

    [Fact]
    public async Task AddFakeDiscord_SameFakeTwice_HasNoEffect()
    {
        await using var discord = FakeDiscord.Create();
        var services = new ServiceCollection().AddDiscordGateway().AddFakeDiscord(discord);
        var count = services.Count;

        Assert.Same(services, services.AddFakeDiscord(discord));

        Assert.Equal(count, services.Count);
    }

    [Fact]
    public async Task AddFakeDiscord_FakeRegisteredByTheTest_StillWiresTheHost()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton(discord).AddDiscordRest().AddFakeDiscord(discord);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        Assert.Same(discord.Token, host.Services.GetRequiredService<RestClient>().Token);
    }

    // ----- Options configured after the fake ------------------------------------------------

    public static TheoryData<string, Action<IServiceCollection>> LateTransports =>
        new()
        {
            {
                "GatewayClientOptions.WebSocketConnectionProvider",
                Gateway(o => o.WebSocketConnectionProvider = new WebSocketConnectionProvider())
            },
            { "GatewayClientOptions.WebSocketConnectionProvider", Gateway(o => o.WebSocketConnectionProvider = null) },
            { "GatewayClientOptions.Compression", Gateway(o => o.Compression = new ZLibGatewayCompression()) },
            { "GatewayClientOptions.Hostname", Gateway(o => o.Hostname = null) },
            {
                "GatewayClientOptions.RestClientConfiguration",
                Gateway(o => o.RestClientConfiguration = new() { Version = ApiVersion.V10 })
            },
            { "GatewayClientOptions.Token", Gateway(o => o.Token = null) },
            { "GatewayClientOptions.PublicKey", Gateway(o => o.PublicKey = new string('0', 64)) },
            {
                "ShardedGatewayClientOptions.WebSocketConnectionProviderFactory",
                Sharded(o => o.WebSocketConnectionProviderFactory = _ => null)
            },
            {
                "ShardedGatewayClientOptions.WebSocketConnectionProvider",
                Sharded(o => o.WebSocketConnectionProvider = new WebSocketConnectionProvider())
            },
            { "ShardedGatewayClientOptions.CompressionFactory", Sharded(o => o.CompressionFactory = null) },
            { "ShardedGatewayClientOptions.Compression", Sharded(o => o.Compression = new ZLibGatewayCompression()) },
            { "ShardedGatewayClientOptions.Hostname", Sharded(o => o.Hostname = "gateway.discord.gg") },
            { "ShardedGatewayClientOptions.RestClientConfiguration", Sharded(o => o.RestClientConfiguration = null) },
            { "ShardedGatewayClientOptions.Token", Sharded(o => o.Token = "x") },
            { "ShardedGatewayClientOptions.PublicKey", Sharded(o => o.PublicKey = null) },
            { "ShardedGatewayClientOptions.ReconnectStrategy", Sharded(o => o.ReconnectStrategy = new ReconnectStrategy()) },
            { "ShardedGatewayClientOptions.ReconnectStrategyFactory", Sharded(o => o.ReconnectStrategyFactory = null) },
            { "ShardedGatewayClientOptions.RateLimiterProvider", Sharded(o => o.RateLimiterProvider = NullRateLimiterProvider.Instance) },
            { "ShardedGatewayClientOptions.RateLimiterProviderFactory", Sharded(o => o.RateLimiterProviderFactory = _ => null) },
            { "ShardedGatewayClientOptions.LatencyTimer", Sharded(o => o.LatencyTimer = new LatencyTimer()) },
            { "ShardedGatewayClientOptions.LatencyTimerFactory", Sharded(o => o.LatencyTimerFactory = _ => null) },
            { "ShardedGatewayClientOptions.TotalShardCount", Sharded(o => o.TotalShardCount = 3) },
            { "ShardedGatewayClientOptions.ShardRange", Sharded(o => o.ShardRange = 0..1) },
            { "ShardedGatewayClientOptions.MaxConcurrency", Sharded(o => o.MaxConcurrency = null) },
            { "RestClientOptions.RequestHandler", Rest(o => o.RequestHandler = null) },
            { "RestClientOptions.Hostname", Rest(o => o.Hostname = "discord.com") },
            { "RestClientOptions.RateLimitManager", Rest(o => o.RateLimitManager = new RateLimitManager()) },
            { "RestClientOptions.Token", Rest(o => o.Token = null) },
            { "RestClientOptions.PublicKey", Rest(o => o.PublicKey = null) },
        };

    [Theory]
    [MemberData(nameof(LateTransports), DisableDiscoveryEnumeration = true)]
    public async Task StartAsync_TransportConfiguredAfterTheFake_IsRefusedBeforeAnyServiceStarts(
        string property,
        Action<IServiceCollection> configure
    )
    {
        await using var discord = FakeDiscord.Create();
        var probe = new StartProbe();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton<IHostedService>(probe).AddDiscordGateway().AddDiscordShardedGateway().AddDiscordRest();
        builder.Services.AddFakeDiscord(discord);
        configure(builder.Services);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired(property), error.Message);
        Assert.False(probe.Started);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task GetRequiredService_TransportConfiguredAfterTheFake_NeverHandsOutAClient()
    {
        // Before the start of the host, when Program.cs uses a client between Build and Run.
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest().AddFakeDiscord(discord).ConfigureDiscordRest(options => options.RequestHandler = null);
        using var host = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(host.Services.GetRequiredService<RestClient>);

        Assert.Equal(NoLongerWired("RestClientOptions.RequestHandler"), error.Message);
    }

    [Fact]
    public async Task GetRequiredService_ShardedTimeSeamConfiguredAfterTheFake_NamesTheCauseBeforeNetCord()
    {
        // NetCord would say "Cannot specify both 'LatencyTimer' and 'LatencyTimerFactory'", and the bot never set the factory.
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder
            .Services.AddDiscordShardedGateway()
            .AddFakeDiscord(discord)
            .ConfigureDiscordShardedGateway(options => options.LatencyTimer = new LatencyTimer());
        using var host = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(host.Services.GetRequiredService<ShardedGatewayClient>);

        Assert.Equal(NoLongerWired("ShardedGatewayClientOptions.LatencyTimer"), error.Message);
    }

    [Fact]
    public async Task StartAsync_ShardCountConfiguredAfterTheFake_IsRefusedInsteadOfWaiting()
    {
        // The MaxConcurrency computed for one shard would cost ten real seconds.
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder
            .Services.AddDiscordShardedGateway()
            .AddFakeDiscord(discord)
            .ConfigureDiscordShardedGateway(options => options.TotalShardCount = 3);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired("ShardedGatewayClientOptions.TotalShardCount"), error.Message);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task StartAsync_ServicesStartedConcurrently_AreNotStartedWhenTheGuardRefuses()
    {
        await using var discord = FakeDiscord.Create();
        var (before, after) = (new StartProbe(), new StartProbe());
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.Configure<HostOptions>(options => options.ServicesStartConcurrently = true);
        builder.Services.AddSingleton<IHostedService>(before).AddDiscordGateway().AddFakeDiscord(discord);
        builder.Services.AddSingleton<IHostedService>(after).ConfigureDiscordGateway(options => options.Hostname = null);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired("GatewayClientOptions.Hostname"), error.Message);
        Assert.False(before.Started);
        Assert.False(after.Started);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task StartAsync_OtherSettingsConfiguredAfterTheFake_AreKept()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder
            .Services.AddDiscordGateway()
            .AddFakeDiscord(discord)
            .ConfigureDiscordGateway(options => options.Intents = GatewayIntents.Guilds);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        var identify = discord.Recorded.GatewayFrames.ShouldHaveSentOnce(GatewayOpcode.Identify);
        Assert.Equal((uint)GatewayIntents.Guilds, identify.Data!.Value.GetProperty("intents").GetUInt32());
    }

    // ----- Clients added after the fake -----------------------------------------------------

    [Fact]
    public async Task StartAsync_ClientAddedAfterTheFakeWithItsOwnTransport_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest().AddFakeDiscord(discord).AddDiscordGateway(options => options.Hostname = "gateway.discord.gg");

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired("GatewayClientOptions.Hostname"), error.Message);
    }

    [Fact]
    public async Task StartAsync_ClientAddedAfterTheFake_IsWiredAndAwaited()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest().AddFakeDiscord(discord).AddDiscordGateway(options => options.Intents = GatewayIntents.Guilds);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        var client = host.Services.GetRequiredService<GatewayClient>();
        Assert.Equal(WebSocketStatus.Ready, client.Status);
        Assert.Same(discord.Token, client.Token);
    }

    // ----- Services replaced ----------------------------------------------------------------

    [Fact]
    public async Task StartAsync_OptionsReplacedAfterTheFake_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        builder.Services.AddSingleton<IOptions<GatewayClientOptions>>(
            Options.Create(new GatewayClientOptions { Token = discord.Token.RawToken })
        );

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired("GatewayClientOptions.WebSocketConnectionProvider"), error.Message);
    }

    [Fact]
    public async Task StartAsync_TokenFactoryAddedAfterTheFake_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord).AddSingleton<ITokenFactory, BotTokenFactory>();

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NoLongerWired("ITokenFactory"), error.Message);
    }

    [Fact]
    public async Task StartAsync_TokenFactoryOfTheBot_IsReplaced()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton<ITokenFactory, BotTokenFactory>().AddDiscordGateway().AddFakeDiscord(discord);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        Assert.Same(discord.Token, host.Services.GetRequiredService<GatewayClient>().Token);
    }

    [Fact]
    public async Task StartAsync_ClientBuiltByHandWithoutTheFake_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        using var foreign = new RestClient(new BotToken(discord.Token.RawToken));
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord).AddSingleton(foreign);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NotRecognized("RestClient"), error.Message);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task StartAsync_ForeignClientHiddenByThatOfTheHost_IsRefused()
    {
        // GetService only returns the last one; a service that asks for all of them, or that captured this one, would use it.
        await using var discord = FakeDiscord.Create();
        using var hidden = new RestClient(new BotToken(discord.Token.RawToken));
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton(hidden).AddDiscordGateway().AddFakeDiscord(discord);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NotRecognized("RestClient"), error.Message);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task StartAsync_WiredClientWithoutToken_IsRefusedAsUnrecognized()
    {
        // It would reach the fake, but nothing public tells it: the message does not claim the contrary.
        await using var discord = FakeDiscord.Create();
        using var anonymous = new RestClient(discord.CreateRestClientConfiguration());
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord).AddSingleton(anonymous);

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NotRecognized("RestClient"), error.Message);
    }

    // ----- Clients with another lifetime, scopes validated as in Development ----------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_ScopedClientOfTheFake_IsAcceptedAndReleasedWithTheHost(bool asynchronously)
    {
        // The probe only implements IAsyncDisposable: a scope disposed synchronously would throw.
        await using var discord = FakeDiscord.Create();
        var probe = new AsyncOnlyDisposable();
        var builder = CreateValidatingBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        builder.Services.AddScoped(_ => probe);
        builder.Services.AddScoped(services =>
        {
            _ = services.GetRequiredService<AsyncOnlyDisposable>();
            return discord.CreateRestClient();
        });
        var host = builder.Build();

        await host.StartAsync(Ct);
        Assert.Equal(WebSocketStatus.Ready, host.Services.GetRequiredService<GatewayClient>().Status);
        Assert.Equal(0, probe.Disposals);
        await host.StopAsync(Ct);
        if (asynchronously)
        {
            await ((IAsyncDisposable)host).DisposeAsync();
        }
        else
        {
            host.Dispose();
        }

        Assert.Equal(1, probe.Disposals);
    }

    [Fact]
    public async Task Dispose_ContainerDisposedSynchronously_ReleasesTheScopedClients()
    {
        // Host.Dispose goes through DisposeAsync; a container disposed by hand does not.
        await using var discord = FakeDiscord.Create();
        var probe = new AsyncOnlyDisposable();
        var services = new ServiceCollection().AddLogging().AddDiscordRest();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).AddFakeDiscord(discord);
        services.AddScoped(_ => probe);
        services.AddScoped(provider =>
        {
            _ = provider.GetRequiredService<AsyncOnlyDisposable>();
            return discord.CreateRestClient();
        });
        var container = services.BuildServiceProvider(validateScopes: true);
        foreach (var service in container.GetServices<IHostedService>().OfType<IHostedLifecycleService>())
        {
            await service.StartingAsync(Ct);
        }

        container.Dispose();

        Assert.Equal(1, probe.Disposals);
    }

    [Fact]
    public async Task StartAsync_ScopedForeignClient_IsRefusedByTheGuard()
    {
        await using var discord = FakeDiscord.Create();
        var builder = CreateValidatingBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        builder.Services.AddScoped(_ => new RestClient(new BotToken(discord.Token.RawToken)));

        var error = await HostingTestSupport.AssertRefusesToStartAsync(builder);

        Assert.Equal(NotRecognized("RestClient"), error.Message);
        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    [Fact]
    public async Task StartAsync_TransientAliasOfTheClientOfTheHost_LeavesItUsable()
    {
        // The scope that read the alias owns what it returned, the client of the host: closing it at once would dispose that client.
        await using var discord = FakeDiscord.Create();
        var (_, general, _) = HostingTestSupport.Seed(discord);
        var builder = CreateValidatingBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        builder.Services.AddTransient(services => services.GetRequiredService<GatewayClient>().Rest);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        await host.Services.GetRequiredService<GatewayClient>().Rest.SendMessageAsync(general.Id, "Hello", cancellationToken: Ct);
        discord.Recorded.ShouldHaveRequestedOnce("POST /channels/{channel_id}/messages");
    }

    [Fact]
    public async Task WebhookClient_GivenTheRestClientOfTheHost_ReachesTheFake()
    {
        // The remedy the documentation gives: the guard cannot see the client a WebhookClient uses.
        await using var discord = FakeDiscord.Create();
        var (_, general, _) = HostingTestSupport.Seed(discord);
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest().AddFakeDiscord(discord);
        using var host = builder.Build();
        await host.StartAsync(Ct);
        var rest = host.Services.GetRequiredService<RestClient>();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        using var client = new WebhookClient(webhook.Id, webhook.Token, new WebhookClientConfiguration { Client = rest });
        await client.ExecuteAsync("Hello", cancellationToken: Ct);

        discord.Recorded.ShouldHaveRequestedOnce("POST /webhooks/{webhook_id}/{webhook_token}");
    }

    [Fact]
    public async Task StartAsync_ClientBuiltByHandWithTheFake_IsAcceptedAndNotAwaited()
    {
        // The host does not start this client: nobody waits for it.
        await using var discord = FakeDiscord.Create();
        using var byHand = discord.CreateGatewayClient();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest().AddSingleton(byHand).AddFakeDiscord(discord);
        using var host = builder.Build();

        await host.StartAsync(Ct);

        Assert.NotEqual(WebSocketStatus.Ready, byHand.Status);
    }

    // ----- Support --------------------------------------------------------------------------

    private static HostApplicationBuilder CreateValidatingBuilder()
    {
        var builder = HostingTestSupport.CreateBuilder();
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true }));
        return builder;
    }

    private sealed class AsyncOnlyDisposable : IAsyncDisposable
    {
        public int Disposals { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.CompletedTask;
        }
    }

    private static string NoLongerWired(string culprit) =>
        $"The NetCord options of the host no longer carry the wiring of the fake ({culprit}): something configured them after AddFakeDiscord. "
        + "Call AddFakeDiscord last.";

    private static string NotRecognized(string client) =>
        $"A {client} of the host cannot be recognized as wired to the fake: it was registered by hand, without the token instance of the fake, and "
        + "might reach the real Discord. Build it with FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or CreateRestClient.";

    private static Action<IServiceCollection> Gateway(Action<GatewayClientOptions> configure) =>
        services => services.ConfigureDiscordGateway(configure);

    private static Action<IServiceCollection> Sharded(Action<ShardedGatewayClientOptions> configure) =>
        services => services.ConfigureDiscordShardedGateway(configure);

    private static Action<IServiceCollection> Rest(Action<RestClientOptions> configure) =>
        services => services.ConfigureDiscordRest(configure);

    private sealed class BotTokenFactory : ITokenFactory
    {
        public IToken CreateToken(string token) => new BotToken(token);
    }
}
