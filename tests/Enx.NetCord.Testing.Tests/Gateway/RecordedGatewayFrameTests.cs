using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using WebSocketMessageFlags = NetCord.Gateway.WebSockets.WebSocketMessageFlags;
using WebSocketMessageType = NetCord.Gateway.WebSockets.WebSocketMessageType;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-10A: <c>discord.Recorded.GatewayFrames</c> (ADR 0012, amendment 12D), the public projection of the journal of the Gateway frames, written by
/// the real NetCord client, or by a raw connection for the messages it never sends. The journal itself: <see cref="GatewayFrameJournalTests"/>.
/// </summary>
public sealed class RecordedGatewayFrameTests
{
    private const string Key = "harness:gateway-frames";
    private const string Mask = "[redacted]";

    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Order and snapshot ---------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task GatewayFrames_Handshake_ListsBothDirectionsInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);

        var frames = discord.Recorded.GatewayFrames;

        var session = client.SessionId;
        Assert.NotNull(session);
        (GatewayFrameDirection, GatewayOpcode?, string?, int, string?)[] expected =
        [
            (GatewayFrameDirection.ToClient, GatewayOpcode.Hello, null, 1, null),
            (GatewayFrameDirection.FromClient, GatewayOpcode.Identify, null, 1, null),
            (GatewayFrameDirection.ToClient, GatewayOpcode.Dispatch, "READY", 1, session),
            (GatewayFrameDirection.ToClient, GatewayOpcode.Dispatch, "GUILD_CREATE", 1, session),
        ];
        Assert.Equal(expected, frames.Select(f => (f.Direction, f.Opcode, f.EventName, f.ConnectionNumber, f.SessionId)));
        Assert.All(frames, f => Assert.False(f.IsReplay));
        Assert.All(frames, f => Assert.Null(f.CloseCode));
        Assert.Equal(DispatchTestSupport.Id(guild.Id), Data(frames[3]).GetProperty("id").GetString());
        Assert.Equal([null, null, 1, 2], frames.Select(f => f.Sequence));
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_ReadAgain_ReturnsANewListOfTheSameFramesThenTheNewOnes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);

        var before = discord.Recorded.GatewayFrames;
        var again = discord.Recorded.GatewayFrames;
        var count = before.Count;
        guild.TextChannel("general");
        await discord.Gateway.FlushAsync(Ct);
        var after = discord.Recorded.GatewayFrames;

        Assert.NotSame(before, again);
        AssertSameFrames(before, again);
        Assert.Equal(count, before.Count);
        AssertSameFrames(before, after.Take(count));
        Assert.Equal("CHANNEL_CREATE", Assert.Single(after.Skip(count)).EventName);
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_AfterDispose_ThrowsWhileASnapshotStaysReadable()
    {
        var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        IReadOnlyList<RecordedGatewayFrame> frames;
        using (await StartAsync(discord))
        {
            frames = discord.Recorded.GatewayFrames;
        }

        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Recorded.GatewayFrames);
        Assert.Equal("Test", Data(frames[^1]).GetProperty("name").GetString());
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_WithoutClient_IsEmptyWhateverIsCommitted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.TextChannel("general").Message("hello", guild.Member("alice"));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(discord.Recorded.GatewayFrames);
    }

    // ----- Data -----------------------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task Data_DispatchOfARestCall_IsItsPayloadAndNeverChanges()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);
        var message = await client.Rest.SendMessageAsync(general.Id, "before", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var created = discord.Recorded.GatewayFrames[^1];

        await client.Rest.ModifyMessageAsync(general.Id, message.Id, m => m.Content = "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal((GatewayFrameDirection.ToClient, "MESSAGE_CREATE"), (created.Direction, created.EventName));
        Assert.Equal("before", Data(created).GetProperty("content").GetString());
        Assert.Equal(DispatchTestSupport.Id(message.Id), Data(created).GetProperty("id").GetString());
        var updated = discord.Recorded.GatewayFrames[^1];
        Assert.Equal(("MESSAGE_UPDATE", "after"), (updated.EventName, Data(updated).GetProperty("content").GetString()));
    }

    [Fact(Timeout = 30_000), Parity(Key)]
    public async Task Data_Reconnect_IsTheJsonNull()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        discord.Gateway.RequestReconnect(client);
        await discord.Gateway.WaitForReadyAsync(client, TestContext.Current.CancellationToken);

        var reconnect = Assert.Single(discord.Recorded.GatewayFrames, f => f.Opcode == GatewayOpcode.Reconnect);
        Assert.Equal(JsonValueKind.Null, Data(reconnect).ValueKind);
        Assert.Null(reconnect.EventName);
    }

    [Fact, Parity(Key)]
    public async Task Data_MessagesOfTheClient_IsWhatTheySent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        var before = discord.Recorded.GatewayFrames.Count;

        await client.SendMessageAsync("""{"op":1,"d":7}"""u8.ToArray(), cancellationToken: Ct);
        await client.SendMessageAsync("""{"op":1}"""u8.ToArray(), cancellationToken: Ct);
        await client.RequestGuildUsersAsync(new(guild.Id) { Query = "" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var sent = discord.Recorded.GatewayFrames.Skip(before).Where(f => f.Direction == GatewayFrameDirection.FromClient).ToList();
        Assert.Equal(
            [GatewayOpcode.Heartbeat, GatewayOpcode.Heartbeat, GatewayOpcode.RequestGuildUsers],
            sent.Select(f => f.Opcode!.Value)
        );
        Assert.All(sent, f => Assert.Equal(client.SessionId, f.SessionId));
        Assert.Equal(7, Data(sent[0]).GetInt32());
        Assert.Null(sent[1].Data); // no d at all, unlike a null one
        Assert.Equal(guild.Id, Data(sent[2]).GetProperty("guild_id").GetUInt64()); // a number: what NetCord writes, kept as sent
    }

    // ----- Tokens ---------------------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task Data_IdentifyAndResume_MasksTheBotTokenAndKeepsTheRest()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var frames = discord.Recorded.GatewayFrames;
        var identify = Data(Assert.Single(frames, f => f.Opcode == GatewayOpcode.Identify));
        Assert.Equal(Mask, identify.GetProperty("token").GetString());
        Assert.Equal(JsonValueKind.Number, identify.GetProperty("intents").ValueKind);
        var resume = Data(Assert.Single(frames, f => f.Opcode == GatewayOpcode.Resume));
        Assert.Equal(Mask, resume.GetProperty("token").GetString());
        Assert.Equal((sessionId, sequence), (resume.GetProperty("session_id").GetString(), resume.GetProperty("seq").GetInt32()));
        AssertAbsent(discord.Token.RawToken, frames);
    }

    [Fact, Parity(Key)]
    public async Task Data_InteractionDispatchedThenReplayed_MasksItsTokenWhileTheBotAnswers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var tokens = new ConcurrentQueue<string>();
        client.InteractionCreate += async interaction =>
        {
            tokens.Enqueue(interaction.Token);
            if (tokens.Count == 1)
            {
                await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
            }
        };
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct); // from before the interaction, which is sent again
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        // The token that reached the handler both times is the real one: the response went through.
        Assert.Equal("pong", result.Response!.Content);
        Assert.Equal(2, tokens.Count);
        var token = Assert.Single(tokens.Distinct());
        var frames = discord.Recorded.GatewayFrames;
        var interactions = frames.Where(f => f.EventName == "INTERACTION_CREATE").ToList();
        Assert.Equal([false, true], interactions.Select(f => f.IsReplay));
        Assert.All(interactions, f => Assert.Equal(Mask, Data(f).GetProperty("token").GetString()));
        Assert.All(interactions, f => Assert.Equal(DispatchTestSupport.Id(result.InteractionId), Data(f).GetProperty("id").GetString()));
        AssertAbsent(token, frames);
    }

    [Fact, Parity(Key)]
    public async Task Data_VoiceServerUpdateOfTheTest_IsMaskedButReachesTheClientIntact()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var received = new List<string>();
        client.VoiceServerUpdate += args =>
        {
            received.Add(args.Token);
            return default;
        };

        discord.Gateway.Dispatch(
            "VOICE_SERVER_UPDATE",
            $$"""{"token":"voice-secret","guild_id":"{{guild.Id}}","endpoint":"voice.discord.test"}""",
            guild.Id
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["voice-secret"], received);
        var frame = discord.Recorded.GatewayFrames[^1];
        Assert.Equal($$"""{"token":"[redacted]","guild_id":"{{guild.Id}}","endpoint":"voice.discord.test"}""", Data(frame).GetRawText());
        Assert.Contains(
            "voice-secret",
            Encoding.UTF8.GetString(discord.GatewayServer.Frames.Snapshot()[^1].Json!),
            StringComparison.Ordinal
        );
    }

    [Fact, Parity(Key)]
    public async Task Data_TokensOfAnyTypeAndDepth_AreMaskedAndTheRestIsKeptAsSent()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        const string sent =
            """{ "token": {"value":"s3cret"}, "list": [{"token":["s3cret"]}, {"token":1234}, {"tok\u0065n":"s3cret"}], "none": {"token":null}, "token_type": "kept" }""";
        const string masked =
            """{ "token": "[redacted]", "list": [{"token":"[redacted]"}, {"token":"[redacted]"}, {"tok\u0065n":"[redacted]"}], "none": {"token":null}, "token_type": "kept" }""";
        var received = new List<string>();
        client.UnknownEvent += args =>
        {
            received.Add(args.Data.GetRawText());
            return default;
        };

        discord.Gateway.Dispatch("BRAND_NEW_EVENT", sent);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([sent], received);
        Assert.Equal(masked, Data(discord.Recorded.GatewayFrames[^1]).GetRawText());
    }

    [Fact, Parity(Key)]
    public async Task Data_TwoTokenPropertiesOfOneObject_MasksBothInBothDirections()
    {
        // NetCord never writes a name twice: a raw connection sends it, and a dispatch of the test receives it.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        const string tokens = """{"token":"first-secret","tok\u0065n":"second-secret"}""";
        const string masked = """{"token":"[redacted]","tok\u0065n":"[redacted]"}""";

        discord.Gateway.Dispatch("BRAND_NEW_EVENT", tokens);
        await GatewayTestSupport.SendTextAsync(connection, $$"""{"op":2,"d":{{tokens}}}""");

        var frames = discord.Recorded.GatewayFrames;
        var received = Assert.Single(frames, f => f.EventName == "BRAND_NEW_EVENT");
        Assert.Equal(GatewayFrameDirection.ToClient, received.Direction);
        Assert.Equal(masked, Data(received).GetRawText());
        var sent = frames.Last(f => f.Direction == GatewayFrameDirection.FromClient && f.Opcode == GatewayOpcode.Identify);
        Assert.Equal(masked, Data(sent).GetRawText());
        AssertAbsent("first-secret", frames);
        AssertAbsent("second-secret", frames);
    }

    // ----- Replay and closes ----------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task IsReplay_DispatchMissedWhileDetached_MarksItsOnlyFrame()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        general.Message("missed", alice);
        await discord.Gateway.FlushAsync(Ct);
        var detached = discord.Recorded.GatewayFrames;
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.DoesNotContain(detached, f => f.EventName == "MESSAGE_CREATE");
        var frames = discord.Recorded.GatewayFrames;
        var replayed = Assert.Single(frames, f => f.IsReplay);
        Assert.Equal(("MESSAGE_CREATE", 2, sessionId), (replayed.EventName, replayed.ConnectionNumber, replayed.SessionId));
        Assert.Equal("missed", Data(replayed).GetProperty("content").GetString());
        Assert.Equal(("RESUMED", false), (frames[^1].EventName, frames[^1].IsReplay));
    }

    [Fact(Timeout = 30_000), Parity(Key)]
    public async Task CloseCode_CloseOfTheFake_IsToClientWithoutOpcodeNorData()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var sessionId = client.SessionId;

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        await discord.Gateway.WaitForReadyAsync(client, TestContext.Current.CancellationToken);

        var close = Assert.Single(discord.Recorded.GatewayFrames, f => f.CloseCode is not null);
        Assert.Equal(
            (GatewayFrameDirection.ToClient, 4000, 1, sessionId),
            (close.Direction, close.CloseCode, close.ConnectionNumber, close.SessionId)
        );
        Assert.Null(close.Opcode);
        Assert.Null(close.EventName);
        Assert.Null(close.Data);
        Assert.Equal("Unknown error", close.CloseDescription);
    }

    [Fact, Parity(Key)]
    public async Task CloseCode_CloseOfTheClient_IsFromClient()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var sessionId = client.SessionId;

        await client.CloseAsync(statusDescription: "bye", cancellationToken: Ct);

        var close = discord.Recorded.GatewayFrames[^1];
        Assert.Equal((GatewayFrameDirection.FromClient, 1000, sessionId), (close.Direction, close.CloseCode, close.SessionId));
        Assert.Null(close.Opcode);
        Assert.Null(close.Data);
        Assert.Equal("bye", close.CloseDescription);
    }

    [Theory, Parity(Key)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GatewayFrames_ClientAbortsOrDisposes_AddsNoFrame(bool dispose)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var before = discord.Recorded.GatewayFrames;

        if (dispose)
        {
            client.Dispose();
        }
        else
        {
            client.Abort();
        }

        await discord.Gateway.FlushAsync(Ct);

        AssertSameFrames(before, discord.Recorded.GatewayFrames);
    }

    // ----- Messages NetCord never sends -----------------------------------------------------

    [Theory, Parity(Key)]
    [InlineData("{not json", WebSocketMessageType.Text)]
    [InlineData("{not json", WebSocketMessageType.Binary)]
    [InlineData(null, WebSocketMessageType.Text)] // larger than 4096 bytes
    public async Task Opcode_UndecodableMessage_IsNullLikeItsData(string? message, WebSocketMessageType type)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        message ??= $$"""{"op":1,"d":1,"padding":"{{new string('x', 4_096)}}"}""";

        await connection.SendAsync(Encoding.UTF8.GetBytes(message), type, WebSocketMessageFlags.EndOfMessage, Ct);

        var frames = discord.Recorded.GatewayFrames;
        var sent = Assert.Single(frames, f => f.Direction == GatewayFrameDirection.FromClient);
        Assert.Null(sent.Opcode);
        Assert.Null(sent.Data);
        Assert.Null(sent.CloseCode);
        Assert.Equal(4002, frames[^1].CloseCode);
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_BinaryIdentify_IsRecordedLikeATextWithItsTokenMasked()
    {
        // A binary message is read like a text one (UR-133): its token must be masked like that of a text one.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        var identify = $$$"""{"op":2,"d":{"token":"{{{discord.Token.RawToken}}}","properties":{},"intents":1}}""";

        await connection.SendAsync(Encoding.UTF8.GetBytes(identify), WebSocketMessageType.Binary, WebSocketMessageFlags.EndOfMessage, Ct);

        var frames = discord.Recorded.GatewayFrames;
        var sent = Assert.Single(frames, f => f.Direction == GatewayFrameDirection.FromClient);
        Assert.Equal(GatewayOpcode.Identify, sent.Opcode);
        Assert.Equal("[redacted]", Data(sent).GetProperty("token").GetString());
        Assert.Equal("READY", frames[^1].EventName);
    }

    [Theory, Parity(Key)]
    [InlineData("31", 31)] // documented, but absent from GatewayOpcode
    [InlineData("255", 255)]
    [InlineData("256", null)]
    [InlineData("70000", null)]
    [InlineData("-1", null)]
    [InlineData("\"1\"", null)]
    public async Task Opcode_ValueOutsideTheEnumeration_IsKeptWhenItFitsAByte(string op, int? expected)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, $$"""{"op":{{op}},"d":"kept"}""");

        var sent = Assert.Single(discord.Recorded.GatewayFrames, f => f.Direction == GatewayFrameDirection.FromClient);
        Assert.Equal((GatewayOpcode?)expected, sent.Opcode);
        Assert.Equal("kept", Data(sent).GetString());
    }

    [Theory, Parity(Key)]
    [InlineData("""{"op":1,"d":{"\ud800":1}}""")]
    [InlineData("""{"op":1,"\ud800":1}""")]
    public async Task GatewayFrames_PropertyNameWithALoneSurrogate_KeepsTheOpcodeWithoutData(string message)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, message);

        var sent = Assert.Single(discord.Recorded.GatewayFrames, f => f.Direction == GatewayFrameDirection.FromClient);
        Assert.Equal(GatewayOpcode.Heartbeat, sent.Opcode);
        Assert.Null(sent.Data);
    }

    [Fact, Parity(Key)]
    public async Task Data_LoneSurrogateThatIsNotCompared_IsKept()
    {
        // The reader tells these names from "token" without unescaping them, and a value is never compared.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, """{"x\ud800":1,"op":1,"d":{"x\ud800":"\ud800"}}""");

        var sent = Assert.Single(discord.Recorded.GatewayFrames, f => f.Direction == GatewayFrameDirection.FromClient);
        Assert.Equal("""{"x\ud800":"\ud800"}""", Data(sent).GetRawText());
    }

    [Fact, Parity(Key)]
    public async Task Data_DispatchOfTheTestWithAnUnreadableName_IsNull()
    {
        // Such a payload cannot be masked reliably: the one case of a dispatch without data. A raw connection: NetCord is not concerned.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);

        discord.Gateway.Dispatch("BRAND_NEW_EVENT", """{"\ud800":1,"token":"s3cret"}""");

        var frame = discord.Recorded.GatewayFrames[^1];
        Assert.Equal((GatewayOpcode.Dispatch, "BRAND_NEW_EVENT"), (frame.Opcode, frame.EventName));
        Assert.Null(frame.Data);
    }

    // ----- Attribution ----------------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task SessionId_ShardedClient_IsTheOneOfTheShard()
    {
        await using var discord = FakeDiscord.Create();
        var even = discord.Seed.Guild("Even", id: EvenGuildId);
        var odd = discord.Seed.Guild("Odd", id: OddGuildId);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        odd.TextChannel("odd");
        even.TextChannel("even");
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        Assert.NotEqual(sharded[0].SessionId, sharded[1].SessionId);
        Assert.Equal(
            ["READY", "GUILD_CREATE", "CHANNEL_CREATE"],
            frames.Where(f => f.SessionId == sharded[0].SessionId).Select(f => f.EventName)
        );
        Assert.Equal(
            ["READY", "GUILD_CREATE", "CHANNEL_CREATE"],
            frames.Where(f => f.SessionId == sharded[1].SessionId).Select(f => f.EventName)
        );
        var channels = frames
            .Where(f => f.EventName == "CHANNEL_CREATE")
            .Select(f => (f.SessionId, Data(f).GetProperty("name").GetString()));
        Assert.Equal([(sharded[1].SessionId, "odd"), (sharded[0].SessionId, "even")], channels);
    }

    [Fact, Parity(Key)]
    public async Task SessionId_TwoClients_GivesOneFramePerSession()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);

        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames.Where(f => f.EventName == "MESSAGE_CREATE");
        Assert.Equal([(first.SessionId, 1), (second.SessionId, 2)], frames.Select(f => (f.SessionId, f.ConnectionNumber)));
    }

    [Fact, Parity(Key)]
    public async Task SessionId_MessageSentAfterACloseOfTheFake_IsNull()
    {
        // NetCord would read the close and stop sending: a raw connection keeps it unread.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        await GatewayTestSupport.SendTextAsync(connection, """{"op":42,"d":null}""");

        await GatewayTestSupport.SendTextAsync(connection, """{"op":1,"d":7}""");

        var frames = discord.Recorded.GatewayFrames;
        Assert.NotNull(frames[^2].SessionId);
        Assert.Equal(4001, frames[^2].CloseCode);
        Assert.Equal((GatewayOpcode.Heartbeat, null, 1), (frames[^1].Opcode, frames[^1].SessionId, frames[^1].ConnectionNumber));
    }

    // ----- Locks ----------------------------------------------------------------------------

    [Fact, Parity(Key)]
    public async Task GatewayFrames_ReadFromAHandler_HoldsTheFrameBeingHandled()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var last = new List<string?>();
        client.MessageCreate += _ =>
        {
            last.Add(discord.Recorded.GatewayFrames[^1].EventName);
            return default;
        };

        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct); // the barrier waits while the handler reads

        Assert.Equal(["MESSAGE_CREATE"], last);
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_WhileAnotherThreadHoldsTheGatewayLock_DoesNotWait()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var holder = Task.Run(
            () =>
            {
                lock (discord.GatewayServer.Gate)
                {
                    held.SetResult();
                    release.Wait(Ct);
                }
            },
            Ct
        );

        try
        {
            await held.Task.WaitAsync(Ct);

            // The guard only fails the test instead of blocking it: a read that took the Gateway lock would never complete here.
            var frames = await Task.Run(() => discord.Recorded.GatewayFrames, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

            Assert.Equal([GatewayOpcode.Hello, GatewayOpcode.Identify, GatewayOpcode.Dispatch], frames.Select(f => f.Opcode!.Value));
        }
        finally
        {
            release.Set();
        }

        await holder;
    }

    [Fact, Parity(Key)]
    public async Task GatewayFrames_TwoReadersWhileFramesAreWritten_ShareTheSameFramesInOrder()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var readers = Enumerable
            .Range(0, 2)
            .Select(_ =>
                Task.Run(
                    () =>
                    {
                        var snapshots = new List<IReadOnlyList<RecordedGatewayFrame>>();
                        do
                        {
                            snapshots.Add(discord.Recorded.GatewayFrames);
                        } while (!stop.IsCancellationRequested && snapshots.Count < 1_000);

                        return snapshots;
                    },
                    Ct
                )
            )
            .ToList();

        for (var i = 0; i < 200; i++)
        {
            await client.SendMessageAsync("""{"op":1,"d":1}"""u8.ToArray(), cancellationToken: Ct);
        }

        await stop.CancelAsync();
        var read = await Task.WhenAll(readers);
        await discord.Gateway.FlushAsync(Ct);

        var all = discord.Recorded.GatewayFrames;
        Assert.Equal(3 + (2 * 200), all.Count);
        Assert.All(read.SelectMany(snapshots => snapshots), snapshot => AssertSameFrames(snapshot, all.Take(snapshot.Count)));
    }

    // ----- Support --------------------------------------------------------------------------

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents? intents = null)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static JsonElement Data(RecordedGatewayFrame frame) => Assert.NotNull(frame.Data);

    private static void AssertSameFrames(IEnumerable<RecordedGatewayFrame> expected, IEnumerable<RecordedGatewayFrame> actual) =>
        Assert.Equal(expected, actual, ReferenceEqualityComparer.Instance);

    private static void AssertAbsent(string token, IEnumerable<RecordedGatewayFrame> frames) =>
        Assert.All(frames, f => Assert.DoesNotContain(token, f.Data?.GetRawText() ?? string.Empty, StringComparison.Ordinal));
}
