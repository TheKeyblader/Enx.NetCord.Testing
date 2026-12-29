using Enx.NetCord.Testing.Gateway;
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
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Hosting.Services.Commands;
using NetCord.Hosting.Services.ComponentInteractions;
using NetCord.Rest;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>M5-01: the real host of a gateway bot, wired by <c>AddFakeDiscord</c> (ADR 0010, § 1, § 2 and § 4).</summary>
public sealed class GatewayHostTests
{
    private const string Commands = "PUT /applications/{application_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- As a developer writes it ---------------------------------------------------------

    [Fact]
    [Parity("hosting:gateway")]
    [Parity("services:minimal-api")]
    public async Task StartAsync_BotWithAMinimalCommand_IsReadyAndRunsIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDiscordGateway().AddApplicationCommands();
        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();
        host.AddSlashCommand("ping", "Replies.", () => "Pong!");
        await host.StartAsync(Ct);

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);
        result.ShouldHaveRespondedWithMessage(message => message.Content == "Pong!");
    }

    [Fact]
    [Parity("hosting:gateway")]
    public async Task UseFakeDiscord_HostBuilder_WiresTheSameWay()
    {
        await using var discord = FakeDiscord.Create();
        var (guild, general, alice) = HostingTestSupport.Seed(discord);

        using var host = new HostBuilder()
            .UseDiscordGateway(options => options.Intents = GatewayIntents.Guilds)
            .ConfigureServices(services => services.AddApplicationCommands().AddSingleton<HostedGreeter>())
            .UseFakeDiscord(discord)
            .Build();
        host.AddApplicationCommandModule<HostedCommandModule>();
        await host.StartAsync(Ct);

        Assert.Equal([guild.Id], host.Services.GetRequiredService<GatewayClient>().Cache.Guilds.Keys);
        var result = await discord.Interactions.SlashCommand("greet", alice, general.Id).WithString("name", "Bob").DispatchAsync(Ct);
        result.ShouldHaveRespondedWithMessage(message => message.Content == "Hello Bob!");
    }

    // ----- Modules --------------------------------------------------------------------------

    [Fact]
    [Parity("hosting:gateway")]
    public async Task StartAsync_BotWithAModule_RegistersItsCommandsOnce()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        using var host = BuildModuleHost(discord);

        await host.StartAsync(Ct);

        discord.Recorded.ShouldHaveRequestedOnce(Commands);
        var registered = await host
            .Services.GetRequiredService<RestClient>()
            .GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(["boom", "greet", "where"], registered.Select(command => command.Name).Order(StringComparer.Ordinal));

        // The interaction carries the command the host registered, and the module sees the cache of the client of the host.
        var result = await discord.Interactions.SlashCommand("where", alice, general.Id).DispatchAsync(Ct);
        result.ShouldHaveRespondedWithMessage(message => message.Content == "Test, shard ");
    }

    [Fact]
    [Parity("hosting:gateway")]
    public async Task DispatchAsync_ModuleThatThrows_RendersTheMessageOfTheResultHandler()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        using var host = BuildModuleHost(discord);
        await host.StartAsync(Ct);

        // As in production, NetCord.Hosting catches the exception, logs it and answers: DispatchAsync does not throw.
        var result = await discord.Interactions.SlashCommand("boom", alice, general.Id).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(message => message.Content == HostedCommandModule.Failure);
    }

    [Fact]
    [Parity("hosting:gateway")]
    [Parity("services:minimal-api")]
    public async Task DispatchAsync_Button_RunsTheComponentInteractionOfTheHost()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var panel = general.Message(
            "Vote",
            discord.ApplicationId,
            options: new() { Components = [new ActionRowProperties([new ButtonProperties("vote:2", "Two", ButtonStyle.Primary)])] }
        );
        var builder = HostingTestSupport.CreateBuilder();
        builder
            .Services.AddDiscordGateway()
            .AddComponentInteractions<ButtonInteraction, ButtonInteractionContext>()
            .AddFakeDiscord(discord);
        using var host = builder.Build();
        host.AddComponentInteraction("vote", (int choice) => $"Voted {choice}");
        await host.StartAsync(Ct);

        var result = await discord.Interactions.Button("vote:2", alice, panel).DispatchAsync(Ct);

        result.ShouldHaveRespondedWithMessage(message => message.Content == "Voted 2");
    }

    [Fact]
    [Parity("hosting:gateway")]
    public async Task Message_WithATextCommand_IsAnsweredByTheHost()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway(options => options.Intents = GatewayIntents.GuildMessages | GatewayIntents.MessageContent);
        builder.Services.AddCommands(options => options.Prefix = "!").AddFakeDiscord(discord);
        using var host = builder.Build();
        host.AddCommand(["ping"], () => "Pong!");
        await host.StartAsync(Ct);

        general.Message("!ping", alice);
        await discord.Gateway.FlushAsync(Ct);

        var request = discord.Recorded.ShouldHaveRequestedOnce("POST /channels/{channel_id}/messages");
        Assert.Equal("Pong!", request.RequestBody!.Value.GetProperty("content").GetString());
    }

    [Fact]
    [Parity("hosting:gateway")]
    public async Task StartAsync_AutoRegisterCommandsDisabled_RegistersNothing()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddApplicationCommands(options => options.AutoRegisterCommands = false);
        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();
        host.AddSlashCommand("ping", "Replies.", () => "Pong!");

        await host.StartAsync(Ct);

        Assert.Empty(discord.Recorded.Requests);
        Assert.Equal(WebSocketStatus.Ready, host.Services.GetRequiredService<GatewayClient>().Status);
    }

    // ----- The client of the host -----------------------------------------------------------

    [Fact]
    [Parity("hosting:gateway")]
    public async Task Commands_ClientOfTheHost_AcceptItAsAClientOfTheFake()
    {
        await using var discord = FakeDiscord.Create();
        var (guild, _, _) = HostingTestSupport.Seed(discord);
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        using var host = builder.Build();
        await host.StartAsync(Ct);
        var client = host.Services.GetRequiredService<GatewayClient>();
        var session = client.SessionId;

        // Reconnected without delay, and what was missed is replayed.
        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        var missed = guild.TextChannel("missed");
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Contains(missed.Id, client.Cache.Guilds[guild.Id].Channels.Keys);
        Assert.Equal(session, client.SessionId);

        discord.Gateway.InvalidateSession(client: client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.NotEqual(session, client.SessionId);
    }

    [Fact]
    public async Task AddFakeDiscord_IdentityOfTheBot_IsReplacedByThatOfTheFake()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Configuration["Discord:Token"] = "Bearer not-even-a-bot-token";
        builder.Configuration["Discord:PublicKey"] = new string('0', 64);
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        using var host = builder.Build();
        await host.StartAsync(Ct);

        Assert.Same(discord.Token, host.Services.GetRequiredService<GatewayClient>().Token);
        Assert.Same(discord.Token, host.Services.GetRequiredService<RestClient>().Token);
        Assert.Equal(discord.PublicKey, host.Services.GetRequiredService<IOptions<IDiscordOptions>>().Value.PublicKey);
        Assert.Same(discord, host.Services.GetRequiredService<FakeDiscord>());
    }

    [Fact]
    public async Task AddFakeDiscord_SettingsOfTheBot_AreKeptExceptTheTransport()
    {
        await using var discord = FakeDiscord.Create();
        var (reconnect, latency, limiter) = (new ReconnectStrategy(), new LatencyTimer(), new GatewayRateLimiterProvider(100, 1));
        var (presence, restProperties) = (new PresenceProperties(UserStatusType.Idle), new RestRequestProperties());
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway(options =>
        {
            options.Intents = GatewayIntents.Guilds;
            options.Shard = new Shard(1, 2);
            options.Presence = presence;
            options.ReconnectStrategy = reconnect;
            options.LatencyTimer = latency;
            options.RateLimiterProvider = limiter;
            options.WebSocketConnectionProvider = new WebSocketConnectionProvider();
            options.Compression = new ZLibGatewayCompression();
            options.Hostname = "gateway.discord.gg";
            options.RestClientConfiguration = new() { Hostname = "discord.com", DefaultRequestProperties = restProperties };
        });
        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();

        var options = host.Services.GetRequiredService<IOptions<GatewayClientOptions>>().Value;

        Assert.Equal(GatewayIntents.Guilds, options.Intents);
        Assert.Equal(1, options.Shard!.Value.Id);
        Assert.Same(presence, options.Presence);
        Assert.Same(reconnect, options.ReconnectStrategy);
        Assert.Same(latency, options.LatencyTimer);
        Assert.Same(limiter, options.RateLimiterProvider);
        Assert.IsType<FakeWebSocketConnectionProvider>(options.WebSocketConnectionProvider);
        Assert.IsType<UncompressedGatewayCompression>(options.Compression);
        Assert.Equal("fake.discord.test", options.Hostname);
        Assert.Equal("fake.discord.test", options.RestClientConfiguration!.Hostname);
        Assert.Same(restProperties, options.RestClientConfiguration.DefaultRequestProperties);
    }

    [Fact]
    public async Task AddFakeDiscord_NoTimeSeamOfTheBot_UsesOnesThatNeverWait()
    {
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        using var host = builder.Build();

        var options = host.Services.GetRequiredService<IOptions<GatewayClientOptions>>().Value;

        Assert.IsType<ImmediateReconnectStrategy>(options.ReconnectStrategy);
        Assert.IsType<TimeProviderLatencyTimer>(options.LatencyTimer);
        Assert.Same(NullRateLimiterProvider.Instance, options.RateLimiterProvider);
        Assert.Null(options.RestClientConfiguration!.Logger); // NetCord then takes the logger of the host
    }

    // ----- Several hosts and fakes ----------------------------------------------------------

    [Fact]
    public async Task StartAsync_HostsOfSeveralFakesInParallel_StayApart()
    {
        // Default fakes: same IDs, same token text.
        await Task.WhenAll(
            Enumerable
                .Range(0, 8)
                .Select(async i =>
                {
                    await using var discord = FakeDiscord.Create();
                    var guild = discord.Seed.Guild($"Guild {i}");
                    var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
                    using var host = BuildModuleHost(discord);
                    await host.StartAsync(Ct);

                    var result = await discord.Interactions.SlashCommand("where", alice, general.Id).DispatchAsync(Ct);

                    result.ShouldHaveRespondedWithMessage(message => message.Content == $"Guild {i}, shard ");
                    discord.Recorded.ShouldHaveRequestedOnce(Commands);
                    await host.StopAsync(Ct);
                })
        );
    }

    [Fact]
    public async Task StartAsync_TwoHostsOfOneFake_ShareItsState()
    {
        await using var discord = FakeDiscord.Create();
        using var first = BuildGatewayHost(discord);
        using var second = BuildGatewayHost(discord);
        await Task.WhenAll(first.StartAsync(Ct), second.StartAsync(Ct));

        var guild = discord.Seed.Guild("Shared");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([guild.Id], first.Services.GetRequiredService<GatewayClient>().Cache.Guilds.Keys);
        Assert.Equal([guild.Id], second.Services.GetRequiredService<GatewayClient>().Cache.Guilds.Keys);
    }

    // ----- Support --------------------------------------------------------------------------

    private static IHost BuildGatewayHost(FakeDiscord discord)
    {
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordGateway().AddFakeDiscord(discord);
        return builder.Build();
    }

    private static IHost BuildModuleHost(FakeDiscord discord)
    {
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton<HostedGreeter>().AddDiscordGateway().AddApplicationCommands().AddFakeDiscord(discord);
        var host = builder.Build();
        host.AddApplicationCommandModule<HostedCommandModule>();
        return host;
    }
}
