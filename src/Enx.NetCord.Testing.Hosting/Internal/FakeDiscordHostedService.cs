using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCord;
using NetCord.Gateway;
using NetCord.Hosting;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Rest;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Hosting;

/// <summary>
/// Frames the start of the host (ADR 0010, § 1 and § 2): before any hosted service starts, verifies that every NetCord client of the host leads to
/// the fake; once they have all started, waits for the clients the host started to be ready.
/// </summary>
/// <param name="wiring">The wiring of this host.</param>
/// <param name="services">The container of the host, read at start: a client registered after <c>AddFakeDiscord</c> is seen.</param>
internal sealed class FakeDiscordHostedService(HostWiring wiring, IServiceProvider services)
    : IHostedLifecycleService,
        IAsyncDisposable,
        IDisposable
{
    /// <summary>
    /// The scope the clients are verified in, so that scoped ones can be. It lives as long as the host: it owns the transient clients it resolved,
    /// and one of them may be the client of the host under another registration, which closing the scope would dispose.
    /// </summary>
    private AsyncServiceScope? _scope;

    /// <summary>Refuses to start a host that would reach the real Discord.</summary>
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        // Reading the options validates them; verifying them again covers an IOptions replaced by the bot, which nothing wired, and options
        // modified since.
        foreach (var options in OptionsOfTheClients())
        {
            wiring.Verify(options);
        }

        if (!ReferenceEquals(services.GetService<ITokenFactory>(), wiring))
        {
            throw HostWiring.NoLongerWired(nameof(ITokenFactory));
        }

        // A client registered by hand ignores the options: its token is all that tells whether the fake wired it.
        var scoped = (_scope ??= services.CreateAsyncScope()).ServiceProvider;
        VerifyClients<GatewayClient>(scoped, client => client.Token);
        VerifyClients<ShardedGatewayClient>(scoped, client => client.Token);
        VerifyClients<RestClient>(scoped, client => client.Token);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Waits for the clients the host starts itself; a refused IDENTIFY fails the start of the host, with its close code.</summary>
    public async Task StartedAsync(CancellationToken cancellationToken)
    {
        var gateway = wiring.Discord.Gateway;
        foreach (var options in OptionsOfTheClients())
        {
            switch (options)
            {
                case GatewayClientOptions { AutoStartStop: not false }:
                    await gateway.WaitForReadyAsync(services.GetRequiredService<GatewayClient>(), cancellationToken).ConfigureAwait(false);
                    break;
                case ShardedGatewayClientOptions { AutoStartStop: not false }:
                    await gateway
                        .WaitForReadyAsync(services.GetRequiredService<ShardedGatewayClient>(), cancellationToken)
                        .ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <inheritdoc/>
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc/>
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Closes the scope, called by the container of the host.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_scope is { } scope)
        {
            _scope = null;
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Closes the scope of a container disposed synchronously. It blocks, as <c>Host.Dispose</c> does: a synchronous close would throw when the
    /// scope holds a service that only implements <see cref="IAsyncDisposable"/>.
    /// </summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Reads the options of each client NetCord.Hosting adds to this host: every <c>AddDiscord…</c> registers its own under this type. The
    /// container also offers the open generic <c>IOptions&lt;&gt;</c>, which cannot create an interface: it is none of the three.
    /// </summary>
    private IEnumerable<IDiscordOptions> OptionsOfTheClients() =>
        services
            .GetServices<IOptions<IDiscordOptions>>()
            .Where(options =>
                options is IOptions<GatewayClientOptions> or IOptions<ShardedGatewayClientOptions> or IOptions<RestClientOptions>
            )
            .Select(options => options.Value);

    /// <summary>Verifies every client registered without a key, including one that a later registration hides.</summary>
    private void VerifyClients<TClient>(IServiceProvider scoped, Func<TClient, IToken?> tokenOf)
        where TClient : class
    {
        if (scoped.GetServices<TClient>().Any(client => !ReferenceEquals(tokenOf(client), wiring.Discord.Token)))
        {
            throw new InvalidOperationException(
                $"A {typeof(TClient).Name} of the host cannot be recognized as wired to the fake: it was registered by hand, without the token "
                    + "instance of the fake, and might reach the real Discord. Build it with FakeDiscord.CreateGatewayClient, "
                    + "CreateShardedGatewayClient or CreateRestClient."
            );
        }
    }
}
