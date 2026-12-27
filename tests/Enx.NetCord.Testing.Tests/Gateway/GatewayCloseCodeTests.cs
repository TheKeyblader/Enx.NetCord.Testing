using System.Text;
using Enx.NetCord.Testing.Gateway;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: the close codes the protocol produces (ADR 0009, § 3), observed with the real NetCord client when it can send the
/// offending payload; otherwise on a raw connection (4003: NetCord waits for READY before sending anything else).
/// </summary>
public sealed class GatewayCloseCodeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("4004")]
    public async Task Identify_WrongToken_ClosesWith4004AndDoesNotReconnect()
    {
        // Observed (UR-039, step 1.d).
        await using var discord = FakeDiscord.Create();
        using var client = new GatewayClient(
            new BotToken("OTk5.wrong.token"),
            GatewayClientFactory.CreateConfiguration(discord.RestContext, discord.GatewayServer)
        );
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        await client.StartAsync(cancellationToken: Ct);
        var args = await disconnected.Task.WaitAsync(Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(4004, (int?)args.CloseStatus);
        Assert.Equal("Authentication failed", args.CloseStatusDescription);
        Assert.False(args.Reconnect);
        Assert.NotEqual(WebSocketStatus.Ready, client.Status);
    }

    [Fact, Parity("4010")]
    public async Task Identify_ShardOutOfRange_ClosesWith4010()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Shard = new Shard(2, 2) });

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("4010 Invalid shard", error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity("4011")]
    public async Task Identify_MoreThan2500GuildsOnTheShard_ClosesWith4011()
    {
        await using var discord = FakeDiscord.Create();
        for (var i = 0; i <= 2_500; i++)
        {
            discord.Seed.Guild($"Guild {i}");
        }

        using var client = discord.CreateGatewayClient();

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("4011 Sharding required", error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity("4011")]
    public async Task Identify_Exactly2500GuildsOnTheShard_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        for (var i = 0; i < 2_500; i++)
        {
            discord.Seed.Guild($"Guild {i}");
        }

        using var client = discord.CreateGatewayClient();
        ReadyEventArgs? ready = null;
        client.Ready += args =>
        {
            ready = args;
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(2_500, ready!.GuildIds.Count);
    }

    [Fact, Parity("4012")]
    public async Task Open_UnsupportedApiVersion_ClosesWith4012AndIgnoresTheIdentifySentMeanwhile()
    {
        // NetCord sends IDENTIFY right after opening, while the 4012 close is queued: the message is ignored without exception.
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Version = (ApiVersion)8 });
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));
        var args = await disconnected.Task.WaitAsync(Ct);

        Assert.Contains("4012 Invalid API version", error.Message, StringComparison.Ordinal);
        Assert.Equal(4012, (int?)args.CloseStatus);
        Assert.False(args.Reconnect);
    }

    [Fact, Parity("4013")]
    public async Task Identify_UndocumentedIntentBit_ClosesWith4013()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | (GatewayIntents)(1u << 17) });

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("4013 Invalid intent(s)", error.Message, StringComparison.Ordinal);
    }

    [Fact, Parity("4013")]
    public async Task Identify_WithoutIntents_ClosesWith4013()
    {
        // NetCord always sends intents: a raw IDENTIFY without them (observed, UR-039, step 2).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{ } } }"""
        );

        Assert.Equal(4013, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Fact, Parity("4014"), Parity("privileged-4014")]
    public async Task Identify_PrivilegedIntentNotEnabled_ClosesWith4014()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.MessageContent });
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers });

        await client.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("4014 Disallowed intent(s)", error.Message, StringComparison.Ordinal);
        Assert.NotEqual(WebSocketStatus.Ready, client.Status);
    }

    [Fact, Parity("privileged-4014")]
    public async Task Identify_PrivilegedIntentsEnabledByDefault_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.All });

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(WebSocketStatus.Ready, client.Status);
    }

    [Fact, Parity("4001"), Parity("RESUME"), Parity("RESUMED"), Parity("op 6")]
    public async Task Message_UnknownOpcode_ClosesWith4001ThenNetCordResumesTheSession()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sessionId = client.SessionId;
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);
        var resumed = 0;
        client.Resume += () =>
        {
            Interlocked.Increment(ref resumed);
            return default;
        };

        await client.SendMessageAsync("""{"op":42,"d":null}"""u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var args = await disconnected.Task.WaitAsync(Ct);
        Assert.Equal(4001, (int?)args.CloseStatus);
        Assert.Equal("Unknown opcode", args.CloseStatusDescription);
        Assert.True(args.Reconnect);
        Assert.Equal(1, Volatile.Read(ref resumed));
        Assert.Equal(sessionId, client.SessionId); // the session was resumable
        Assert.Equal(2, client.SequenceNumber); // READY (1), then RESUMED (2)
    }

    [Theory, Parity("4001")]
    [InlineData("""{"op":0,"d":null}""")]
    [InlineData("""{"op":10,"d":null}""")]
    [InlineData("""{"op":11,"d":null}""")]
    public async Task Message_OpcodeReservedToTheServer_ClosesWith4001(string payload)
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        await client.SendMessageAsync(Encoding.UTF8.GetBytes(payload), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(4001, (int?)(await disconnected.Task.WaitAsync(Ct)).CloseStatus);
    }

    [Fact, Parity("4002")]
    public async Task Message_InvalidJson_ClosesWith4002ThenNetCordResumes()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        await client.SendMessageAsync("{not json"u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var args = await disconnected.Task.WaitAsync(Ct);
        Assert.Equal(4002, (int?)args.CloseStatus);
        Assert.Equal("Decode error", args.CloseStatusDescription);
    }

    [Fact, Parity("4002"), Parity("op 1")]
    public async Task Message_Binary_IsReadLikeAText()
    {
        // Observed (UR-133; UR-039, step 14): a binary heartbeat receives op 11, not 4002.
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.SendMessageAsync(
            """{"op":1,"d":null}"""u8.ToArray(),
            new WebSocketMessageProperties { MessageType = WebSocketMessageType.Binary },
            Ct
        );
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal([10, 2, 0, 1, 11], discord.GatewayServer.Frames.Snapshot().Select(f => f.Opcode));
    }

    [Fact, Parity("4002")]
    public async Task Message_BinaryWithInvalidJson_ClosesWith4002()
    {
        // Extrapolated from UR-133: read like a text, so refused like one.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await connection.SendAsync("{not json"u8.ToArray(), WebSocketMessageType.Binary, WebSocketMessageFlags.EndOfMessage, Ct);

        Assert.Equal(4002, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Fact, Parity("4002")]
    public async Task Message_LargerThan4096Bytes_ClosesWith4002()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);
        var payload = $$"""{"op":1,"d":1,"padding":"{{new string('x', 4_096)}}"}""";

        await client.SendMessageAsync(Encoding.UTF8.GetBytes(payload), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(4002, (int?)(await disconnected.Task.WaitAsync(Ct)).CloseStatus);
    }

    [Theory, Parity("4003")]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(31)]
    [InlineData(43)]
    public async Task Message_SendOpcodeBeforeIdentify_ClosesWith4003(int opcode)
    {
        // NetCord never sends these before READY: a raw connection does (UR-039, step 6: 3 and 31 observed; 4, 8 and 43 not tried).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, $$$"""{"op":{{{opcode}}},"d":{}}""");

        Assert.Equal(4003, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Fact, Parity("4003"), Parity("op 1")]
    public async Task Message_HeartbeatBeforeIdentify_IsAcknowledgedWithoutClosing()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(connection, """{"op":1,"d":null}""");
        using var ack = await GatewayTestSupport.ReceiveAsync(connection);

        Assert.Equal(11, GatewayTestSupport.Opcode(ack!));
        Assert.Null(connection.CloseStatus);
    }

    [Theory, Parity("4002")]
    [InlineData("""{"d":null}""")]
    [InlineData("""{"op":"x"}""")]
    public async Task Message_WithoutAnIntegerOpcode_ClosesWith4002(string payload)
    {
        // Observed (UR-039, step 11).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, payload);

        Assert.Equal(4002, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Fact, Parity("4005"), Parity("op 9"), Parity("INVALID_SESSION")]
    public async Task Message_SecondIdentify_ClosesWith4005AndEndsTheSessionSoThatNetCordIdentifiesAgain()
    {
        // Observed (UR-039, step 5): the RESUME that follows 4005 receives an Invalid Session; NetCord answers it with an IDENTIFY.
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sessionId = client.SessionId;
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);
        var identify = $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":1}}""";

        await client.SendMessageAsync(Encoding.UTF8.GetBytes(identify), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(4005, (int?)(await disconnected.Task.WaitAsync(Ct)).CloseStatus);
        Assert.NotEqual(sessionId, client.SessionId);
        Assert.Equal([10, 6, 9, 2, 0], discord.GatewayServer.Frames.Snapshot().Where(f => f.ConnectionNumber == 2).Select(f => f.Opcode));
    }

    [Fact, Parity("INVALID_SESSION"), Parity("op 9"), Parity("RESUME")]
    public async Task Resume_UnknownSession_ReceivesInvalidSessionThenAcceptsIdentifyOnTheSameConnection()
    {
        // Observed (UR-039, step 9).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":6,"d":{"token":"{{{discord.Token.RawToken}}}","session_id":"unknown","seq":1}}"""
        );
        using var invalid = await GatewayTestSupport.ReceiveAsync(connection);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);

        Assert.Equal(9, GatewayTestSupport.Opcode(invalid!));
        Assert.False(invalid!.RootElement.GetProperty("d").GetBoolean());
        Assert.Equal("READY", ready!.RootElement.GetProperty("t").GetString());
    }

    [Fact, Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    public async Task ResumeAsync_AfterAClientCloseOtherThan1000_ResumesTheDetachedSession()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((System.Net.WebSockets.WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(sessionId, client.SessionId);
        Assert.Equal(sequence + 1, client.SequenceNumber); // RESUMED carries the next s (observed, UR-039, step 8)
    }

    [Fact, Parity("RESUME")]
    public async Task ResumeAsync_AfterANormalClosure_IsRefusedWithInvalidSessionAndIdentifiesAgain()
    {
        // A 1000 close from the client ends the session (gateway.mdx:242-244); NetCord answers op 9 with a new IDENTIFY.
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync(cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.NotEqual(sessionId, client.SessionId);
        Assert.Equal("00000000000000000000000000000002", client.SessionId);
    }
}
