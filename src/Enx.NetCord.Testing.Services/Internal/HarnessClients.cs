using NetCord.Gateway;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>
/// The one client a harness creates and owns: a gateway client for the Gateway transport, connected on demand, a REST client for the HTTP
/// transport (ADR 0008, § 2, and amendment 08B).
/// </summary>
internal sealed class HarnessClients
{
    private readonly FakeDiscord _discord;
    private readonly GatewayClient? _gateway;

    private HarnessClients(FakeDiscord discord, GatewayClient? gateway, RestClient rest, GatewayIntents intents)
    {
        _discord = discord;
        _gateway = gateway;
        Rest = rest;
        Intents = intents;
    }

    /// <summary>Gets the REST client the interactions keep: the gateway client's own one, or the HTTP bot's client.</summary>
    public RestClient Rest { get; }

    /// <summary>Gets the gateway client; until <see cref="ConnectAsync"/>, its cache is empty and only its REST client is of use.</summary>
    /// <exception cref="InvalidOperationException">The harness runs as an HTTP bot.</exception>
    public GatewayClient Gateway => _gateway ?? throw new InvalidOperationException("An HTTP harness has no gateway client.");

    /// <summary>Gets the intents the gateway client requests, for the messages of the harness.</summary>
    public GatewayIntents Intents { get; }

    /// <summary>Gets whether <see cref="ConnectAsync"/> was called: events reach the harness through the Gateway.</summary>
    public bool IsConnected { get; private set; }

    /// <summary>Gets the intents a configuration requests: its own, or NetCord's default.</summary>
    /// <param name="configuration">The configuration, or <see langword="null"/>.</param>
    /// <returns>The intents.</returns>
    public static GatewayIntents IntentsOf(GatewayClientConfiguration? configuration) =>
        configuration?.Intents ?? GatewayIntents.AllNonPrivileged;

    /// <summary>Creates the client of a transport.</summary>
    /// <param name="discord">The fake the client targets.</param>
    /// <param name="transport">The transport of the harness.</param>
    /// <param name="configuration">The configuration of the gateway client, or <see langword="null"/> for NetCord's defaults; unused by the HTTP transport.</param>
    /// <returns>The clients; the caller closes them.</returns>
    public static HarnessClients Create(FakeDiscord discord, InteractionTransport transport, GatewayClientConfiguration? configuration)
    {
        if (transport == InteractionTransport.Gateway)
        {
            var gateway = discord.CreateGatewayClient(configuration);
            return new HarnessClients(discord, gateway, gateway.Rest, IntentsOf(configuration));
        }

        return new HarnessClients(discord, null, discord.CreateRestClient(), default);
    }

    /// <summary>Starts the gateway client and waits until its session is ready; the handlers are subscribed before.</summary>
    /// <param name="cancellationToken">Abandons the connection.</param>
    /// <returns>A task that completes when the client is ready.</returns>
    /// <exception cref="InvalidOperationException">The fake refused the session, for example <c>4014 Disallowed intent(s)</c>.</exception>
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        IsConnected = true;
        await Gateway.StartAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await _discord.Gateway.WaitForReadyAsync(Gateway, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Ends the session of a connected client (close 1000), then disposes the client; a gateway client disposes its REST client with it.</summary>
    /// <returns>A task that completes when the client is disposed.</returns>
    public async ValueTask CloseAsync()
    {
        if (_gateway is not { } gateway)
        {
            Rest.Dispose();
            return;
        }

        if (IsConnected)
        {
            try
            {
                await gateway.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Nothing left to end: the session was refused, or the test disposed the fake first.
            }
        }

        gateway.Dispose();
    }
}
