using NetCord.Gateway;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>The one client a harness creates and owns: a gateway client for the Gateway transport, a REST client for the HTTP transport (ADR 0008, § 2).</summary>
internal sealed class HarnessClients : IDisposable
{
    private readonly GatewayClient? _gateway;

    private HarnessClients(GatewayClient? gateway, RestClient rest)
    {
        _gateway = gateway;
        Rest = rest;
    }

    /// <summary>Gets the REST client the interactions keep: the gateway client's own one, or the HTTP bot's client.</summary>
    public RestClient Rest { get; }

    /// <summary>Gets the gateway client, never started: its cache is empty and its REST client targets the fake.</summary>
    /// <exception cref="InvalidOperationException">The harness runs as an HTTP bot.</exception>
    public GatewayClient Gateway => _gateway ?? throw new InvalidOperationException("An HTTP harness has no gateway client.");

    /// <summary>Creates the client of a transport.</summary>
    /// <param name="discord">The fake the client targets.</param>
    /// <param name="transport">The transport of the harness.</param>
    /// <returns>The clients; the caller disposes them.</returns>
    public static HarnessClients Create(FakeDiscord discord, InteractionTransport transport)
    {
        if (transport == InteractionTransport.Gateway)
        {
            var gateway = discord.CreateGatewayClient();
            return new HarnessClients(gateway, gateway.Rest);
        }

        return new HarnessClients(null, discord.CreateRestClient());
    }

    /// <summary>Disposes the client; a gateway client disposes its REST client with it.</summary>
    public void Dispose()
    {
        if (_gateway is { } gateway)
        {
            gateway.Dispose();
        }
        else
        {
            Rest.Dispose();
        }
    }
}
