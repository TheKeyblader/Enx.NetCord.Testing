using System.Text;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Rest;
using NetCord.Gateway.Compression;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The capturing transport (ADR 0015 section 3): what the decorator of NetCord's provider journals and guards.</summary>
public sealed class GatewayCaptureTests
{
    private static readonly Uri Gateway = new("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed");

    // No spacing by default: these tests send several IDENTIFY without moving the virtual clock (the spacing has its own tests).
    private static (
        GatewayFixture Fixture,
        HandleCapture Capture,
        IWebSocketConnection Connection,
        ScriptedWebSocketConnection Server
    ) Open(int planned = 20, int slack = 10, bool logReceived = true, TimeSpan? spacing = null)
    {
        var fixture = new GatewayFixture(planned, spacing ?? TimeSpan.Zero, slack);
        var capture = new HandleCapture("bot", fixture.Runtime);
        var server = new ScriptedWebSocketConnection();
        var provider = new CapturingWebSocketConnectionProvider(new ScriptedWebSocketProvider(() => server), capture, 0, logReceived);
        return (fixture, capture, provider.CreateConnection(), server);
    }

    private static async Task<string> ReceiveAllAsync(IWebSocketConnection connection, int messages, CancellationToken token)
    {
        var buffer = new byte[8192];
        var last = string.Empty;
        for (var received = 0; received < messages; )
        {
            var result = await connection.ReceiveAsync(buffer, token);
            if (result.EndOfMessage)
            {
                received++;
                last = Encoding.UTF8.GetString(buffer, 0, result.Count);
            }
        }

        return last;
    }

    [Fact]
    public async Task Receive_AMessageInThreeFragments_IsOneFrameEntry()
    {
        var (fixture, capture, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.Push(Wire.Hello(), fragments: 3);

        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);

        var frames = fixture.Journal.Of("gateway.frame");
        var frame = Assert.Single(frames);
        Assert.Equal("in", frame["dir"]!.GetValue<string>());
        Assert.Equal(10, frame["op"]!.GetValue<int>());
        Assert.Equal("netcord", frame["transport"]!.GetValue<string>());
        Assert.Equal("bot", frame["handle"]!.GetValue<string>());
        Assert.Equal(41250, frame["payload"]!["d"]!["heartbeat_interval"]!.GetValue<int>());
        Assert.Single(fixture.Journal.Of("gateway.open"));
        Assert.True(capture.HasInbound);
    }

    [Fact]
    public async Task Send_AnIdentify_IsJournaledWithoutTheTokenAndCounted()
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        var token = FakeTokens.Bot();
        var identify = new System.Text.Json.Nodes.JsonObject
        {
            ["op"] = 2,
            ["d"] = new System.Text.Json.Nodes.JsonObject { ["token"] = token, ["intents"] = 513 },
        }.ToJsonString();

        await connection.SendAsync(
            Encoding.UTF8.GetBytes(identify),
            WebSocketMessageType.Text,
            WebSocketMessageFlags.EndOfMessage,
            TestContext.Current.CancellationToken
        );

        Assert.DoesNotContain(token, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Contains("<redacted:bot-token#1>", fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Single(server.Sent);
        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Equal("out", entry["dir"]!.GetValue<string>());
        Assert.Equal(2, entry["op"]!.GetValue<int>());
    }

    [Fact]
    public async Task Send_AnIdentifyBeyondThePlanPlusTheSlack_StopsTheRunAndDropsTheConnection()
    {
        var (fixture, _, connection, server) = Open(planned: 1, slack: 1);
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        var bytes = Encoding.UTF8.GetBytes("""{"op":2,"d":{"token":"x","intents":1}}""");

        await connection.SendAsync(
            bytes,
            WebSocketMessageType.Text,
            WebSocketMessageFlags.EndOfMessage,
            TestContext.Current.CancellationToken
        );
        await connection.SendAsync(
            bytes,
            WebSocketMessageType.Text,
            WebSocketMessageFlags.EndOfMessage,
            TestContext.Current.CancellationToken
        );
        Assert.Null(fixture.Runtime.Failure);

        await Assert.ThrowsAsync<ProbeAbortException>(async () =>
            await connection.SendAsync(
                bytes,
                WebSocketMessageType.Text,
                WebSocketMessageFlags.EndOfMessage,
                TestContext.Current.CancellationToken
            )
        );

        Assert.NotNull(fixture.Runtime.Failure);
        Assert.Contains("IDENTIFY", fixture.Runtime.Failure, StringComparison.Ordinal);
        Assert.True(server.Aborted);
        Assert.Equal(2, server.Sent.Count);
    }

    [Fact]
    public async Task Send_AnIdentifyAfterTheRunFailedForAnotherReason_IsRefusedAndNotCountedAsSent()
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        fixture.Runtime.Fail("a guild outside the whitelist");

        await Assert.ThrowsAsync<ProbeAbortException>(async () =>
            await connection.SendAsync(
                Encoding.UTF8.GetBytes("""{"op":2,"d":{"token":"x","intents":1}}"""),
                WebSocketMessageType.Text,
                WebSocketMessageFlags.EndOfMessage,
                TestContext.Current.CancellationToken
            )
        );

        Assert.Equal(0, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
        Assert.Empty(server.Sent);
        Assert.Equal("a guild outside the whitelist", fixture.Runtime.Failure);
        Assert.True(Assert.Single(fixture.Journal.Of("gateway.frame"))["refused"]!.GetValue<bool>());
    }

    [Fact]
    public void TempDirectory_NameHoldsNoRunOfDigits()
    {
        for (var i = 0; i < 200; i++)
        {
            using var directory = new TempDirectory();
            Assert.DoesNotMatch(@"\d", System.IO.Path.GetFileName(directory.Path));
        }
    }

    [Theory]
    [InlineData("wss://evil.example/?v=10")]
    [InlineData("ws://gateway.discord.gg/?v=10")]
    [InlineData("wss://gateway.discord.gg:8443/?v=10")]
    [InlineData("wss://user@gateway.discord.gg/?v=10")]
    [InlineData("wss://resume.discord.gg/?v=10")]
    public async Task Open_AnotherHostSchemeOrPort_IsRefusedBeforeAnythingIsSent(string uri)
    {
        var (fixture, _, connection, server) = Open();

        await Assert.ThrowsAsync<ProbeGuardException>(async () =>
            await connection.OpenAsync(new Uri(uri), TestContext.Current.CancellationToken)
        );

        Assert.NotNull(fixture.Runtime.Failure);
        Assert.Null(server.Opened);
        Assert.Empty(fixture.Journal.Of("gateway.open"));
    }

    [Fact]
    public async Task Open_TheHostOfAResumeUrlReceivedInReady_IsAllowedAfterward()
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.Push(Wire.Ready(guilds: Ids.G1));
        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);

        var second = new CapturingWebSocketConnectionProvider(
            new ScriptedWebSocketProvider(() => new ScriptedWebSocketConnection()),
            new HandleCapture("bot", fixture.Runtime),
            0
        ).CreateConnection();
        await second.OpenAsync(new Uri("wss://resume.discord.gg/?v=10&encoding=json"), TestContext.Current.CancellationToken);

        Assert.Null(fixture.Runtime.Failure);
    }

    [Fact]
    public async Task Receive_AGuildCreateOutsideTheWhitelist_IsJournaledWithoutPayloadAndStopsTheRun()
    {
        var (fixture, capture, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.Push(Wire.GuildCreate("999999999999999999"));

        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);

        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Equal("foreign-guild", entry["dropped"]!.GetValue<string>());
        Assert.Null(entry["payload"]);
        Assert.DoesNotContain("999999999999999999", fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Contains("GUILD_CREATE", fixture.Runtime.Failure, StringComparison.Ordinal);
        Assert.True(capture.FramesSince(default)[0].Dropped);
    }

    [Fact]
    public async Task Receive_AGuildOfTheWhitelist_KeepsItsPayload()
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.Push(Wire.GuildCreate(Ids.G1));

        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);

        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Null(entry["dropped"]);
        Assert.Equal(Ids.G1, entry["payload"]!["d"]!["id"]!.GetValue<string>());
        Assert.Null(fixture.Runtime.Failure);
    }

    [Theory]
    [InlineData("777777777777777777", true)]
    [InlineData(Ids.Operator, false)]
    [InlineData(Ids.Bot, false)]
    public async Task Receive_APrivateMessage_IsKeptOnlyForTheConfiguredAccountsAndTheBot(string author, bool dropped)
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        var message = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "1",
            ["channel_id"] = "2",
            ["content"] = "hi",
            ["author"] = new System.Text.Json.Nodes.JsonObject { ["id"] = author, ["username"] = "u" },
        };
        server.Push(Wire.Dispatch("MESSAGE_CREATE", 5, message.ToJsonString()));

        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);

        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Equal(dropped, entry["dropped"] is not null);
        Assert.Equal(dropped, entry["payload"] is null);
    }

    [Fact]
    public async Task Receive_TheClosingOfTheServer_IsJournaledWithItsCodeAndReasonOnce()
    {
        var (fixture, capture, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.PushClose(4014, "Disallowed intent(s)");

        await connection.ReceiveAsync(new byte[16], TestContext.Current.CancellationToken);
        await connection.CloseAsync(1000, "ack", TestContext.Current.CancellationToken);

        var close = Assert.Single(fixture.Journal.Of("gateway.close"));
        Assert.Equal(4014, close["code"]!.GetValue<int>());
        Assert.Equal("server", close["by"]!.GetValue<string>());
        Assert.Equal("Disallowed intent(s)", close["description"]!.GetValue<string>());
        Assert.Equal(1, capture.Closes);
    }

    [Fact]
    public async Task Close_ByTheClient_IsJournaledAsAClientClosing()
    {
        var (fixture, _, connection, server) = Open();
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);

        await connection.CloseAsync(1000, "bye", TestContext.Current.CancellationToken);

        var close = Assert.Single(fixture.Journal.Of("gateway.close"));
        Assert.Equal("client", close["by"]!.GetValue<string>());
        Assert.Equal(1000, close["code"]!.GetValue<int>());
        Assert.Equal([1000], server.ClosedByClient);
    }

    [Fact]
    public async Task Receive_WhenTheCompressionDecoratorReadsTheFrames_TheConnectionDoesNotJournalThemTwice()
    {
        var (fixture, capture, connection, server) = Open(logReceived: false);
        await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken);
        server.Push(Wire.Hello());
        await ReceiveAllAsync(connection, 1, TestContext.Current.CancellationToken);
        Assert.Empty(fixture.Journal.Of("gateway.frame"));

        var compression = new CapturingGatewayCompression(new EchoCompression(), capture, 0);
        var output = compression.Decompress(Encoding.UTF8.GetBytes(Wire.Hello()));

        Assert.Equal(Wire.Hello(), Encoding.UTF8.GetString(output));
        var frame = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Equal(10, frame["op"]!.GetValue<int>());
        Assert.Equal("zlib-stream", compression.Name);
    }

    [Fact]
    public async Task Open_AFailedConnection_IsJournaledAsAnErrorClosing()
    {
        var fixture = new GatewayFixture();
        var capture = new HandleCapture("bot", fixture.Runtime);
        var provider = new CapturingWebSocketConnectionProvider(new ThrowingProvider(), capture, 0);
        var connection = provider.CreateConnection();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await connection.OpenAsync(Gateway, TestContext.Current.CancellationToken)
        );

        var close = Assert.Single(fixture.Journal.Of("gateway.close"));
        Assert.Equal("error", close["by"]!.GetValue<string>());
    }

    private sealed class EchoCompression : IGatewayCompression
    {
        public string Name => "zlib-stream";

        public ReadOnlySpan<byte> Decompress(ReadOnlySpan<byte> payload) => payload.ToArray();

        public void Initialize() { }

        public void Dispose() { }
    }

    private sealed class ThrowingProvider : IWebSocketConnectionProvider
    {
        public IWebSocketConnection CreateConnection() => new ThrowingConnection();

        private sealed class ThrowingConnection : IWebSocketConnection
        {
            public int? CloseStatus => null;

            public string? CloseStatusDescription => null;

            public ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default) =>
                throw new InvalidOperationException("no network");

            public void Abort() { }

            public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default) =>
                ValueTask.CompletedTask;

            public ValueTask<WebSocketConnectionReceiveResult> ReceiveAsync(
                Memory<byte> buffer,
                CancellationToken cancellationToken = default
            ) => throw new InvalidOperationException();

            public ValueTask SendAsync(
                ReadOnlyMemory<byte> buffer,
                WebSocketMessageType messageType,
                WebSocketMessageFlags messageFlags,
                CancellationToken cancellationToken = default
            ) => ValueTask.CompletedTask;

            public void Dispose() { }
        }
    }
}
