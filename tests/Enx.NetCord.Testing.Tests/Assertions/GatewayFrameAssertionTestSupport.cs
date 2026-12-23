using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>Helpers for the tests of the Gateway frame assertions, all driven by NetCord's real client.</summary>
internal static class GatewayFrameAssertionTestSupport
{
    public const GatewayIntents Messages = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts a client of the fake and waits until it is ready.</summary>
    public static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = Messages)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }
}
