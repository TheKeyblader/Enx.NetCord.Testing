using Enx.NetCord.Testing.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCord.Hosting;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Wires the host of a NetCord bot to a <see cref="FakeDiscord"/>.</summary>
public static class FakeDiscordHostingExtensions
{
    /// <summary>
    /// Wires the NetCord clients of this host to the fake: transport, token, public key. Call it last, after the <c>AddDiscord…</c> calls of the
    /// bot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The host stays the one of production: NetCord.Hosting builds the clients, and the settings of the bot (intents, presence, shards, cache,
    /// version…) are kept, as by <see cref="FakeDiscord.CreateGatewayClient"/>, <see cref="FakeDiscord.CreateShardedGatewayClient"/> and
    /// <see cref="FakeDiscord.CreateRestClient"/>. Its token and public key are ignored, so the test needs neither. A sharded bot that does not say
    /// how many shards it wants has one.
    /// </para>
    /// <para>
    /// The start of the host returns when the bot is ready: its gateway client, or every shard, has a session, and its commands are registered on
    /// the fake. A refused session, such as a privileged intent that <see cref="FakeDiscordOptions.PrivilegedIntents"/> does not enable, fails the
    /// start with the close code. With <c>AutoStartStop</c> set to <see langword="false"/>, nothing is awaited: start the client, then await
    /// <see cref="FakeDiscordGateway.WaitForReadyAsync(global::NetCord.Gateway.GatewayClient, CancellationToken)"/>. That method, and the commands of
    /// <see cref="FakeDiscord.Gateway"/>, accept the client resolved from the services of the host.
    /// </para>
    /// <para>
    /// The fake has no timeout: pass the cancellation token of the test to <c>StartAsync</c>. A host the test does not start itself, such as that of
    /// a <c>WebApplicationFactory</c>, is bounded by <c>HostOptions.StartupTimeout</c>, infinite by default:
    /// <c>services.Configure&lt;HostOptions&gt;(options =&gt; options.StartupTimeout = TimeSpan.FromSeconds(30))</c>. The message of the cancellation
    /// says what was not idle.
    /// </para>
    /// <para>
    /// The clients of NetCord.Hosting never reach the real Discord: when something changes their wiring after this call, the host refuses to start
    /// with an <see cref="InvalidOperationException"/>. For a sharded client, that includes its shard count and its time seams. The host also refuses
    /// a <c>GatewayClient</c>, <c>ShardedGatewayClient</c> or <c>RestClient</c> that the bot registers itself, without a key, and that does not carry
    /// the <see cref="FakeDiscord.Token"/> instance of the fake: build it with <see cref="FakeDiscord.CreateGatewayClient"/>,
    /// <see cref="FakeDiscord.CreateShardedGatewayClient"/> or <see cref="FakeDiscord.CreateRestClient"/>.
    /// </para>
    /// <para>
    /// No other client is verified. A <c>WebhookClient</c> reaches the real Discord unless it is given the REST client of the host:
    /// <c>new WebhookClient(id, token, new WebhookClientConfiguration { Client = rest })</c>. Neither a client registered with a key, nor one built
    /// outside the container, nor one that has the token of the fake without a configuration of the fake, is detected.
    /// </para>
    /// <para>
    /// This verification builds the clients, so it reads their options before any hosted service of the bot starts: a setting that a service loads
    /// in its <c>StartAsync</c> comes too late. One host is wired to one fake; several hosts may share a fake. Dispose the host before the fake.
    /// </para>
    /// <para>
    /// The exception of a module does not reach the test: as in production, NetCord.Hosting logs it and answers with its message. Read the
    /// <see cref="InteractionResult"/>.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// await using var discord = FakeDiscord.Create();
    /// var guild = discord.Seed.Guild("Test");
    /// var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
    ///
    /// var builder = Host.CreateApplicationBuilder();
    /// builder.Services.AddDiscordGateway().AddApplicationCommands();   // the registrations of the bot
    /// builder.Services.AddFakeDiscord(discord);                        // last
    /// using var host = builder.Build();
    /// host.AddSlashCommand("ping", "Replies.", () => "Pong!");
    /// await host.StartAsync(cancellationToken);
    ///
    /// var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(cancellationToken);
    /// result.ShouldHaveRespondedWithMessage(message => message.Content == "Pong!");
    /// </code>
    /// </example>
    /// <param name="services">The services of the host.</param>
    /// <param name="discord">The fake. The host does not dispose it. Wiring the same fake again has no effect.</param>
    /// <returns>The same services.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> or <paramref name="discord"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// No NetCord.Hosting client is registered yet, or another fake is already wired to this host.
    /// </exception>
    public static IServiceCollection AddFakeDiscord(this IServiceCollection services, FakeDiscord discord)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(discord);

        if (services.FirstOrDefault(service => service.ServiceType == typeof(HostWiring)) is { } existing)
        {
            return ReferenceEquals(((HostWiring)existing.ImplementationInstance!).Discord, discord)
                ? services
                : throw new InvalidOperationException("Another FakeDiscord is already wired to this host: a host is wired to one fake.");
        }

        // What each AddDiscord… registers, whichever it is.
        if (!services.Any(service => service.ServiceType == typeof(IOptions<IDiscordOptions>)))
        {
            throw new InvalidOperationException(
                "The host registers no NetCord.Hosting client: call AddFakeDiscord after AddDiscordGateway, AddDiscordShardedGateway or "
                    + "AddDiscordRest. A client built by hand is wired with FakeDiscord.CreateGatewayClient, CreateShardedGatewayClient or "
                    + "CreateRestClient instead."
            );
        }

        var wiring = new HostWiring(discord);
        return services
            .AddSingleton(wiring)
            .AddSingleton(discord)
            .AddSingleton<ITokenFactory>(wiring)
            .AddSingleton<IPostConfigureOptions<GatewayClientOptions>>(wiring)
            .AddSingleton<IPostConfigureOptions<ShardedGatewayClientOptions>>(wiring)
            .AddSingleton<IPostConfigureOptions<RestClientOptions>>(wiring)
            .AddSingleton<IValidateOptions<GatewayClientOptions>>(wiring)
            .AddSingleton<IValidateOptions<ShardedGatewayClientOptions>>(wiring)
            .AddSingleton<IValidateOptions<RestClientOptions>>(wiring)
            .AddSingleton<IHostedService>(provider => new FakeDiscordHostedService(wiring, provider));
    }

    /// <summary>
    /// Wires the NetCord clients of this host to the fake. Call it last, after the <c>UseDiscord…</c> calls of the bot; everything else is described by
    /// <see cref="AddFakeDiscord"/>.
    /// </summary>
    /// <param name="builder">The builder of the host.</param>
    /// <param name="discord">The fake. The host does not dispose it.</param>
    /// <returns>The same builder.</returns>
    /// <remarks>The services are configured when the host is built: the exceptions of <see cref="AddFakeDiscord"/> come out of <c>Build()</c>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> or <paramref name="discord"/> is <see langword="null"/>.</exception>
    public static IHostBuilder UseFakeDiscord(this IHostBuilder builder, FakeDiscord discord)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(discord);
        return builder.ConfigureServices((_, services) => services.AddFakeDiscord(discord));
    }
}
