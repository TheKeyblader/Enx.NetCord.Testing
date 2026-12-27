using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Tests.Rest;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>Helpers for the Gateway tests that drive a raw fake connection, without NetCord's client.</summary>
internal static class GatewayTestSupport
{
    /// <summary>The URI NetCord builds for the fake's clients.</summary>
    public static readonly Uri DefaultUri = new("wss://fake.discord.test/?v=10&encoding=json&compress=uncompressed");

    public static FakeGatewayServer CreateServer(RestTestHarness harness) =>
        new(
            harness.Context.State,
            RestTestHarness.BotRawToken,
            RestTestHarness.BotId,
            RestPipelineContext.DefaultHostname,
            TimeSpan.FromSeconds(45),
            GatewayIntentRules.Privileged
        );

    /// <summary>Opens a raw connection to a fake's Gateway.</summary>
    public static async Task<IWebSocketConnection> OpenAsync(FakeDiscord discord, Uri? uri = null)
    {
        var connection = discord.GatewayServer.CreateProvider().CreateConnection();
        await connection.OpenAsync(uri ?? DefaultUri, TestContext.Current.CancellationToken);
        return connection;
    }

    /// <summary>Sends one text message.</summary>
    public static ValueTask SendTextAsync(IWebSocketConnection connection, string json) =>
        connection.SendAsync(
            Encoding.UTF8.GetBytes(json),
            WebSocketMessageType.Text,
            WebSocketMessageFlags.EndOfMessage,
            TestContext.Current.CancellationToken
        );

    /// <summary>Sends an IDENTIFY with the fake's token.</summary>
    public static ValueTask IdentifyAsync(
        IWebSocketConnection connection,
        FakeDiscord discord,
        GatewayIntents intents = GatewayIntents.Guilds
    ) =>
        SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":{{{(uint)intents}}}}}"""
        );

    /// <summary>Sends a RESUME with the fake's token.</summary>
    public static ValueTask ResumeAsync(IWebSocketConnection connection, FakeDiscord discord, string sessionId, int sequence) =>
        SendTextAsync(connection, ResumeJson(discord, sessionId, sequence));

    /// <summary>Writes a RESUME with the fake's token.</summary>
    public static string ResumeJson(FakeDiscord discord, string sessionId, int sequence) =>
        $$$"""{"op":6,"d":{"token":"{{{discord.Token.RawToken}}}","session_id":"{{{sessionId}}}","seq":{{{sequence}}}}}""";

    /// <summary>Reads one whole frame; a close frame is returned as <see langword="null"/>.</summary>
    public static async Task<JsonDocument?> ReceiveAsync(IWebSocketConnection connection, int bufferSize = 8192)
    {
        var buffer = new byte[bufferSize];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await connection.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return JsonDocument.Parse(message.ToArray());
            }
        }
    }

    /// <summary>Reads frames until the close frame and returns the close code.</summary>
    public static async Task<int?> ReceiveCloseAsync(IWebSocketConnection connection)
    {
        while (await ReceiveAsync(connection) is { } frame)
        {
            frame.Dispose();
        }

        return connection.CloseStatus;
    }

    /// <summary>
    /// Observes the first <c>Disconnect</c> of a client, which NetCord raises on its own time after a close without reconnection: await it, no
    /// barrier covers it.
    /// </summary>
    public static TaskCompletionSource<DisconnectEventArgs> ObserveDisconnect(GatewayClient client)
    {
        var disconnected = new TaskCompletionSource<DisconnectEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnect += args =>
        {
            disconnected.TrySetResult(args);
            return default;
        };
        return disconnected;
    }

    /// <summary>Gets the opcode of a frame.</summary>
    public static int Opcode(JsonDocument frame) => frame.RootElement.GetProperty("op").GetInt32();
}
