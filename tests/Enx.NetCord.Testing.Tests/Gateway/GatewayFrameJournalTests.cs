using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Recording;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using WebSocketMessageFlags = NetCord.Gateway.WebSockets.WebSocketMessageFlags;
using WebSocketMessageType = NetCord.Gateway.WebSockets.WebSocketMessageType;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01B: the internal journal of the Gateway frames (ADR 0009, § 10), written by the real NetCord client, or by a raw connection for the
/// messages it never sends. An observation tool of the fake: it covers no row of <c>docs/parity</c>.
/// </summary>
public sealed class GatewayFrameJournalTests
{
    private const string FirstSession = "00000000000000000000000000000001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Snapshot_HandshakeThenHeartbeat_ListsBothDirectionsInOrder()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);

        await client.SendMessageAsync("""{"op":1,"d":2}"""u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        (int, GatewayFrameDirection, int?, string?, int?, string?)[] expected =
        [
            (1, GatewayFrameDirection.ToClient, 10, null, null, null),
            (1, GatewayFrameDirection.FromClient, 2, null, null, null),
            (1, GatewayFrameDirection.ToClient, 0, "READY", 1, FirstSession),
            (1, GatewayFrameDirection.ToClient, 0, "GUILD_CREATE", 2, FirstSession),
            (1, GatewayFrameDirection.FromClient, 1, null, null, FirstSession),
            (1, GatewayFrameDirection.ToClient, 11, null, null, FirstSession),
        ];
        var frames = Frames(discord);
        Assert.Equal(expected, frames.Select(f => (f.ConnectionNumber, f.Direction, f.Opcode, f.EventName, f.Sequence, f.SessionId)));
        Assert.All(frames, f => Assert.False(f.IsReplay));
        Assert.All(frames, f => Assert.Null(f.CloseCode));
        Assert.Equal(2, Payload(frames[4]).GetProperty("d").GetInt32());
    }

    [Fact]
    public async Task Snapshot_AfterARestMutation_EndsWithItsDispatch()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);

        await client.Rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var frame = Frames(discord)[^1];
        Assert.Equal("MESSAGE_CREATE", frame.EventName);
        Assert.Equal(client.SequenceNumber, frame.Sequence);
        var payload = Payload(frame);
        Assert.Equal("MESSAGE_CREATE", payload.GetProperty("t").GetString());
        Assert.Equal(frame.Sequence, payload.GetProperty("s").GetInt32());
        Assert.Equal("hello", payload.GetProperty("d").GetProperty("content").GetString());
    }

    [Fact]
    public async Task Snapshot_IdentifyAndResume_MaskTheTokenAndKeepTheRest()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var identify = Payload(Assert.Single(Frames(discord), f => f.Opcode == 2)).GetProperty("d");
        Assert.Equal("[redacted]", identify.GetProperty("token").GetString());
        Assert.Equal(JsonValueKind.Number, identify.GetProperty("intents").ValueKind);
        Assert.Equal(JsonValueKind.Object, identify.GetProperty("properties").ValueKind);
        var resume = Payload(Assert.Single(Frames(discord), f => f.Opcode == 6)).GetProperty("d");
        Assert.Equal("[redacted]", resume.GetProperty("token").GetString());
        Assert.Equal(sessionId, resume.GetProperty("session_id").GetString());
        Assert.Equal(sequence, resume.GetProperty("seq").GetInt32());
        AssertTokenAbsent(discord);
    }

    [Theory]
    [InlineData("""{"op":2,"d":{"token":{"value":"TOKEN","list":["TOKEN"]},"intents":1}}""")]
    [InlineData("""{"op":2,"d":{"tok\u0065n":"TOKEN","token":"TOKEN"}}""")]
    [InlineData("""{"op":42,"token":"TOKEN"}""")]
    [InlineData("""{"d":{"token":"TOKEN"}}""")]
    [InlineData("""{"op":2,"d":{"token":"TOKEN""")]
    public async Task Snapshot_MalformedMessageWithTheToken_NeverContainsIt(string message)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, message.Replace("TOKEN", discord.Token.RawToken, StringComparison.Ordinal));

        Assert.Single(Frames(discord), f => f.Direction == GatewayFrameDirection.FromClient);
        AssertTokenAbsent(discord);
    }

    [Fact]
    public async Task Snapshot_NullToken_IsKeptAsSent()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        const string message = """{"op":2,  "d":{"token":null}}""";

        await GatewayTestSupport.SendTextAsync(connection, message);

        Assert.Equal(message, Encoding.UTF8.GetString(Frames(discord)[1].Json!));
    }

    [Fact]
    public async Task Snapshot_CloseByTheFake_HasItsCodeReasonAndSession()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        await client.SendMessageAsync("""{"op":42,"d":null}"""u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var frames = Frames(discord);
        var close = Assert.Single(frames, f => f is { CloseCode: not null, Direction: GatewayFrameDirection.ToClient });
        Assert.Equal((4001, "Unknown opcode"), (close.CloseCode, close.CloseDescription));
        Assert.Equal((1, FirstSession), (close.ConnectionNumber, close.SessionId));
        Assert.Null(close.Opcode);
        Assert.Null(close.ReadPayload());

        // NetCord then resumes on a second connection.
        Assert.Equal([10, 6, 0], frames.Where(f => f.ConnectionNumber == 2).Select(f => f.Opcode));
        Assert.Equal("RESUMED", frames[^1].EventName);
        Assert.Equal(FirstSession, frames[^1].SessionId);
    }

    [Fact]
    public async Task Snapshot_CloseByTheClient_HasItsCodeReasonAndSession()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        await client.CloseAsync(statusDescription: "bye", cancellationToken: Ct);

        var close = Frames(discord)[^1];
        Assert.Equal(GatewayFrameDirection.FromClient, close.Direction);
        Assert.Equal((1000, "bye", FirstSession), (close.CloseCode, close.CloseDescription, close.SessionId));
    }

    [Fact]
    public async Task Snapshot_DispatchOfADetachedSession_AppearsOnlyWhenReplayedAndMarked()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        general.Message("missed", alice);
        await discord.Gateway.FlushAsync(Ct);
        var detached = Frames(discord);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.DoesNotContain(detached, f => f.EventName == "MESSAGE_CREATE");
        var frames = Frames(discord);
        var replayed = Assert.Single(frames, f => f.EventName == "MESSAGE_CREATE");
        Assert.True(replayed.IsReplay);
        Assert.Equal((2, sequence + 1, sessionId), (replayed.ConnectionNumber, replayed.Sequence, replayed.SessionId));
        Assert.Equal("missed", Payload(replayed).GetProperty("d").GetProperty("content").GetString());
        Assert.Same(replayed, Assert.Single(frames, f => f.IsReplay));
        Assert.Equal("RESUMED", frames[^1].EventName);
    }

    [Fact]
    public async Task Snapshot_DispatchReceivedThenReplayed_AppearsTwiceAndOnlyTheReplayIsMarked()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var sessionId = client.SessionId!;
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        await client.ResumeAsync(sessionId, 1, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var frames = Frames(discord).Where(f => f.EventName == "GUILD_CREATE").ToList();
        Assert.Equal([false, true], frames.Select(f => f.IsReplay));
        Assert.Equal([2, 2], frames.Select(f => f.Sequence));
    }

    [Fact]
    public async Task Snapshot_IdentifySentToAnUnsupportedVersion_PrecedesTheHeldClose()
    {
        // The 4012 close is held until NetCord's IDENTIFY, which the fake ignores: it is written to the queue only then.
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Version = (ApiVersion)8 });

        await client.StartAsync(cancellationToken: Ct);

        var frames = Frames(discord);
        Assert.Equal((GatewayFrameDirection.FromClient, 2), (frames[0].Direction, frames[0].Opcode));
        Assert.Equal(
            (GatewayFrameDirection.ToClient, 4012, "Invalid API version"),
            (frames[1].Direction, frames[1].CloseCode, frames[1].CloseDescription)
        );
        AssertTokenAbsent(discord);
    }

    [Fact]
    public async Task Snapshot_MessageIgnoredDuringAClose_IsRecordedWithoutAnswer()
    {
        // NetCord would read the close and stop sending: a raw connection keeps it unread.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.SendTextAsync(connection, """{"op":42,"d":null}""");

        await GatewayTestSupport.SendTextAsync(connection, """{"op":1,"d":7}""");

        var frames = Frames(discord);
        Assert.Equal([10, 42, null, 1], frames.Select(f => f.Opcode));
        Assert.Equal(4001, frames[2].CloseCode);
        Assert.Equal(7, Payload(frames[3]).GetProperty("d").GetInt32());
    }

    [Theory]
    [InlineData("{not json", WebSocketMessageType.Text)]
    [InlineData("""{"op":1,"d":1}""", WebSocketMessageType.Binary)]
    [InlineData(null, WebSocketMessageType.Text)] // larger than 4096 bytes
    public async Task Snapshot_UndecodableMessage_IsRecordedWithoutPayloadBeforeThe4002Close(string? message, WebSocketMessageType type)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        message ??= $$"""{"op":1,"d":1,"padding":"{{new string('x', 4_096)}}"}""";

        await connection.SendAsync(Encoding.UTF8.GetBytes(message), type, WebSocketMessageFlags.EndOfMessage, Ct);

        var frames = Frames(discord);
        Assert.Equal(3, frames.Count);
        Assert.Equal(GatewayFrameDirection.FromClient, frames[1].Direction);
        Assert.Null(frames[1].Opcode);
        Assert.Null(frames[1].ReadPayload());
        Assert.Equal(4002, frames[2].CloseCode);
    }

    [Theory]
    [InlineData("""{"op":1,"d":{"\ud800":1}}""")]
    [InlineData("""{"op":1,"\ud800":1}""")]
    public async Task Snapshot_PropertyNameWithALoneSurrogate_IsRecordedWithoutPayloadAndAnswered(string message)
    {
        // Valid JSON for the parser, but the name cannot be unescaped to be compared with "token". A raw connection: NetCord retries a send that
        // throws, without end, so a regression would hang the test instead of failing it.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);

        await GatewayTestSupport.SendTextAsync(connection, message);

        var frames = Frames(discord);
        Assert.Equal([10, 2, 0, 1, 11], frames.Select(f => f.Opcode));
        Assert.Null(frames[3].ReadPayload());
    }

    [Fact]
    public async Task Snapshot_LoneSurrogateDuringAClose_IsRecordedAndIgnored()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.SendTextAsync(connection, """{"op":42,"d":null}""");

        await GatewayTestSupport.SendTextAsync(connection, """{"\ud800":1,"op":1,"d":{"\ud800":1}}""");

        Assert.Equal([10, 42, null, 1], Frames(discord).Select(f => f.Opcode));
    }

    [Theory]
    [InlineData("""{"op":2,"d":{"token":"\ud800","intents":1}}""", null, 4004)]
    [InlineData("""{"op":6,"d":{"token":"\ud800","session_id":"\ud800","seq":1,"\ud800":1}}""", 9, null)]
    public async Task Snapshot_CredentialWithALoneSurrogate_IsRefusedLikeAWrongOne(string message, int? opcode, int? closeCode)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await GatewayTestSupport.SendTextAsync(connection, message);

        var answer = Frames(discord)[^1];
        Assert.Equal((GatewayFrameDirection.ToClient, opcode, closeCode), (answer.Direction, answer.Opcode, answer.CloseCode));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Snapshot_ClientAbortsOrDisposes_AddsNoEntry(bool dispose)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var before = Frames(discord);

        if (dispose)
        {
            client.Dispose();
        }
        else
        {
            client.Abort();
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(before, Frames(discord));
    }

    [Fact]
    public async Task Snapshot_ClientClosesAfterReadingTheCloseOfTheFake_AddsItsCloseWithoutSession()
    {
        // NetCord drops the connection instead of answering the close: a raw connection answers it.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        await GatewayTestSupport.SendTextAsync(connection, """{"op":42,"d":null}""");
        Assert.Equal(4001, await GatewayTestSupport.ReceiveCloseAsync(connection));

        await connection.CloseAsync(1000, "bye", Ct);

        var closes = Frames(discord)
            .Where(f => f.CloseCode is not null)
            .Select(f => (f.Direction, f.CloseCode, f.CloseDescription, f.SessionId));
        Assert.Equal(
            [(GatewayFrameDirection.ToClient, 4001, "Unknown opcode", FirstSession), (GatewayFrameDirection.FromClient, 1000, "bye", null)],
            closes
        );
    }

    [Fact]
    public async Task Snapshot_IdentifyOnABoundConnection_CarriesTheSession()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);

        await GatewayTestSupport.IdentifyAsync(connection, discord);

        Assert.Equal([null, FirstSession], Frames(discord).Where(f => f.Opcode == 2).Select(f => f.SessionId));
        Assert.Equal(4005, Frames(discord)[^1].CloseCode);
    }

    [Fact]
    public async Task Snapshot_StateChangedLater_KeepsThePayloadAndTheList()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);
        var message = await client.Rest.SendMessageAsync(general.Id, "before", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        var before = Frames(discord);
        var count = before.Count;

        await client.Rest.ModifyMessageAsync(general.Id, message.Id, m => m.Content = "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(count, before.Count);
        Assert.Equal("before", Payload(before[^1]).GetProperty("d").GetProperty("content").GetString());
        Assert.Equal("after", Payload(Frames(discord)[^1]).GetProperty("d").GetProperty("content").GetString());
        Assert.Equal(before, Frames(discord).Take(count)); // the same entries, in the same order
    }

    [Fact]
    public async Task Snapshot_WhileAnotherThreadHoldsTheGatewayLock_DoesNotWait()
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
            var frames = await Task.Run(() => Frames(discord), Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

            Assert.Equal([10, 2, 0], frames.Select(f => f.Opcode));
        }
        finally
        {
            release.Set();
        }

        await holder;
    }

    [Fact]
    public async Task Snapshot_ReadWhileFramesAreWritten_IsAlwaysAPrefixOfTheJournal()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var reader = Task.Run(
            () =>
            {
                var snapshots = new List<IReadOnlyList<GatewayFrameEntry>>();
                do
                {
                    snapshots.Add(Frames(discord));
                } while (!stop.IsCancellationRequested && snapshots.Count < 1_000);

                return snapshots;
            },
            Ct
        );

        for (var i = 0; i < 200; i++)
        {
            await client.SendMessageAsync("""{"op":1,"d":1}"""u8.ToArray(), cancellationToken: Ct);
        }

        await stop.CancelAsync();
        var read = await reader;
        await discord.Gateway.FlushAsync(Ct);

        var all = Frames(discord);
        Assert.Equal(3 + (2 * 200), all.Count);
        Assert.All(read, snapshot => Assert.Equal(all.Take(snapshot.Count), snapshot));
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents? intents = null)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static IReadOnlyList<GatewayFrameEntry> Frames(FakeDiscord discord) => discord.GatewayServer.Frames.Snapshot();

    private static JsonElement Payload(GatewayFrameEntry frame) => Assert.NotNull(frame.ReadPayload());

    private static void AssertTokenAbsent(FakeDiscord discord) =>
        Assert.All(Frames(discord), f =>
            Assert.DoesNotContain(discord.Token.RawToken, Encoding.UTF8.GetString(f.Json ?? []), StringComparison.Ordinal)
        );
}
