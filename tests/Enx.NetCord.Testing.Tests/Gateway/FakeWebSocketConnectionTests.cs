using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using NetCord.Gateway.WebSockets;
using Xunit;
using WebSocketMessageFlags = NetCord.Gateway.WebSockets.WebSocketMessageFlags;
using WebSocketMessageType = NetCord.Gateway.WebSockets.WebSocketMessageType;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: the in-memory connection itself (ADR 0009, § 1), driven without NetCord's client for what the client never does
/// (compressed URI, small buffers, fragmented sends). Complements the tests through the real <c>GatewayClient</c>.
/// </summary>
public sealed class FakeWebSocketConnectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("wss://fake.discord.test/?v=10&encoding=json&compress=zlib-stream")]
    [InlineData("wss://fake.discord.test/?v=10&encoding=json&compress=zstd-stream")]
    [InlineData("wss://fake.discord.test/?v=10&encoding=etf")]
    public async Task OpenAsync_CompressedOrEtfUri_ThrowsNotSupportedException(string uri)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = discord.GatewayServer.CreateProvider().CreateConnection();

        var error = await Assert.ThrowsAsync<NotSupportedException>(() => connection.OpenAsync(new Uri(uri), Ct).AsTask());

        Assert.False(string.IsNullOrEmpty(error.Message));
    }

    [Fact]
    public async Task OpenAsync_CompressZlib_NamesTheUncompressedCompressionInTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = discord.GatewayServer.CreateProvider().CreateConnection();

        var error = await Assert.ThrowsAsync<NotSupportedException>(() =>
            connection.OpenAsync(new Uri("wss://fake.discord.test/?v=10&encoding=json&compress=zlib-stream"), Ct).AsTask()
        );

        Assert.Contains("UncompressedGatewayCompression", error.Message, StringComparison.Ordinal);
    }

    [Theory, Parity("op 10"), Parity("HELLO")]
    [InlineData("wss://fake.discord.test/?v=10&encoding=json&compress=uncompressed")]
    [InlineData("wss://fake.discord.test/?v=10&encoding=json")]
    [InlineData("wss://fake.discord.test/?v=10&compress=")]
    [InlineData("wss://other.host/path")]
    public async Task OpenAsync_AcceptedUri_SendsHelloWithTheHeartbeatInterval(string uri)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord, new Uri(uri));

        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        var root = hello!.RootElement;
        Assert.Equal(10, root.GetProperty("op").GetInt32());
        Assert.Equal(45_000, root.GetProperty("d").GetProperty("heartbeat_interval").GetInt64());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("s").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("t").ValueKind);
    }

    [Fact, Parity("op 10")]
    public async Task OpenAsync_ConfiguredInterval_IsAnnouncedInWholeMilliseconds()
    {
        await using var discord = FakeDiscord.Create(new() { GatewayHeartbeatInterval = TimeSpan.FromMilliseconds(1_234) });
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        Assert.Equal(1_234, hello!.RootElement.GetProperty("d").GetProperty("heartbeat_interval").GetInt64());
    }

    [Theory, Parity("READY"), Parity("HELLO")]
    [InlineData("wss://fake.discord.test/?v=9&encoding=json", 9)] // observed (UR-039, step 13; UR-073)
    [InlineData("wss://fake.discord.test/?v=10&encoding=json", 10)]
    [InlineData("wss://fake.discord.test/?encoding=json", 10)]
    public async Task OpenAsync_SupportedVersion_SendsHelloThenReadyWithThatVersion(string uri, int expected)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord, new Uri(uri));
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);

        Assert.Equal(10, GatewayTestSupport.Opcode(hello!));
        Assert.Equal(expected, ready!.RootElement.GetProperty("d").GetProperty("v").GetInt32());
    }

    [Theory, Parity("4012")]
    [InlineData("8")]
    [InlineData("11")]
    [InlineData("nine")]
    public async Task OpenAsync_UnsupportedVersion_ClosesWith4012WithoutHello(string version)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord, new Uri($"wss://fake.discord.test/?v={version}&encoding=json"));

        // Sent while the close is queued: ignored, without exception (ADR 0009, § 1).
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var frame = await GatewayTestSupport.ReceiveAsync(connection);

        Assert.Null(frame);
        Assert.Equal(4012, connection.CloseStatus);
        Assert.Equal("Invalid API version", connection.CloseStatusDescription);
    }

    [Fact]
    public async Task ReceiveAsync_BufferSmallerThanTheFrame_SplitsItUntilEndOfMessage()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        var buffer = new byte[8];
        var parts = 0;
        using var message = new MemoryStream();

        while (true)
        {
            var result = await connection.ReceiveAsync(buffer, Ct);
            parts++;
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            message.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }

            Assert.Equal(buffer.Length, result.Count);
        }

        using var hello = JsonDocument.Parse(message.ToArray());
        Assert.Equal(10, hello.RootElement.GetProperty("op").GetInt32());
        Assert.True(parts > 1);
    }

    [Fact, Parity("op 2")]
    public async Task SendAsync_FragmentedIdentify_IsProcessedAtEndOfMessage()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        var identify = Encoding.UTF8.GetBytes(
            $$$"""{"op":2,"d":{"token":"Bot {{{discord.Token.RawToken}}}","properties":{},"intents":1}}"""
        );

        await connection.SendAsync(identify.AsMemory(0, 10), WebSocketMessageType.Text, WebSocketMessageFlags.None, Ct);
        await connection.SendAsync(identify.AsMemory(10), WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, Ct);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);

        // The "Bot " prefix is tolerated.
        Assert.Equal("READY", ready!.RootElement.GetProperty("t").GetString());
        Assert.Equal(1, ready.RootElement.GetProperty("s").GetInt32());
    }

    [Fact]
    public async Task SendAsync_AfterDispose_ThrowsWebSocketException()
    {
        await using var discord = FakeDiscord.Create();
        var connection = await GatewayTestSupport.OpenAsync(discord);
        connection.Dispose();

        await Assert.ThrowsAsync<WebSocketException>(() => GatewayTestSupport.SendTextAsync(connection, """{"op":1,"d":null}""").AsTask());
    }

    [Fact]
    public async Task ReceiveAsync_PendingWhenTheClientDisposes_EndsWithWebSocketException()
    {
        await using var discord = FakeDiscord.Create();
        var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        var pending = connection.ReceiveAsync(new byte[64], Ct).AsTask();

        connection.Dispose();

        await Assert.ThrowsAsync<WebSocketException>(() => pending);
    }

    [Fact]
    public async Task ReceiveAsync_PendingWhenTheFakeIsDisposed_EndsWithWebSocketException()
    {
        var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        var pending = connection.ReceiveAsync(new byte[64], Ct).AsTask();

        await discord.DisposeAsync();

        await Assert.ThrowsAsync<WebSocketException>(() => pending);
    }

    [Fact]
    public async Task CreateConnection_AfterTheFakeIsDisposed_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => provider.CreateConnection());
    }

    [Fact, Parity("READY")]
    public async Task Identify_WithShard_EchoesTheShardInReady()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":1,"shard":[1,3]}}"""
        );
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);

        var d = ready!.RootElement.GetProperty("d");
        Assert.Equal([1, 3], d.GetProperty("shard").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(10, d.GetProperty("v").GetInt32());
        Assert.Equal(
            discord.ApplicationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            d.GetProperty("application").GetProperty("id").GetString()
        );
        Assert.Equal(0, d.GetProperty("application").GetProperty("flags").GetInt32());
        Assert.True(d.GetProperty("user").GetProperty("bot").GetBoolean());
    }
}
