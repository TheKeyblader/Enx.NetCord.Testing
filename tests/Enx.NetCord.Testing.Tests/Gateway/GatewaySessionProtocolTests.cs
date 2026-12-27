using System.Text;
using Enx.NetCord.Testing.Recording;
using NetCord;
using NetCord.Gateway;
using Xunit;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// PAR-GW-06 and PAR-GW-08: the session protocol observed on Discord on 2026-12-06 and 2026-12-27 (UR-039, UR-095; ADR 0009, amendment 09C): the
/// order of the refusals of IDENTIFY, its badly typed fields, RESUME of a live session (transfer, own connection, connection that holds another
/// session, sequences never sent), the dispossessed connection. Through the real NetCord client when it can send the message, on a raw connection
/// otherwise. A case that extends the observation says « extrapolated » or « hypothesis ».
/// </summary>
public sealed class GatewaySessionProtocolTests
{
    private const string FirstSession = "00000000000000000000000000000001";
    private const string SecondSession = "00000000000000000000000000000002";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Version --------------------------------------------------------------------------

    [Fact, Parity("4012"), Parity("READY")]
    public async Task StartAsync_ApiVersion9_ReachesReadyWithTheVersionAsked()
    {
        // Observed (UR-039, step 13); decision: UR-073.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = discord.CreateGatewayClient(new() { Version = ApiVersion.V9 });
        ReadyEventArgs? ready = null;
        client.Ready += args =>
        {
            ready = args;
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(ApiVersion.V9, ready!.Version);
        Assert.True(client.Cache.Guilds.ContainsKey(guild.Id)); // the payloads stay those of v10
    }

    // ----- IDENTIFY -------------------------------------------------------------------------

    [Theory, Parity("4010"), Parity("op 2")]
    [InlineData("\"0\"")] // observed (UR-039, step 12.b)
    [InlineData("[0]")] // observed (step 12.d)
    [InlineData("[\"0\",1]")] // observed (step 12.e)
    [InlineData("[0,\"1\"]")] // observed (step 12.f); the next ones: extrapolated
    [InlineData("0")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("[0,1,2]")]
    [InlineData("[0.5,1]")]
    [InlineData("[0,0]")]
    [InlineData("[-1,1]")]
    [InlineData("[5,2]")] // observed (UR-039, step 1)
    public async Task Identify_InvalidShard_ClosesWith4010(string shard)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendIdentifyAsync(connection, $"\"{discord.Token.RawToken}\"", "1", shard);

        Assert.Equal(4010, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Fact, Parity("op 2")]
    public async Task Identify_NullShard_IsTreatedAsAbsent()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendIdentifyAsync(connection, $"\"{discord.Token.RawToken}\"", "1", "null");

        var ready = await DispatchTestSupport.ReceiveDispatchAsync(connection, "READY");
        Assert.False(ready.TryGetProperty("shard", out _));
    }

    [Theory, Parity("op 2")]
    [InlineData("\"OTk5.wrong.token\"", "1073741824", "[5,2]", 4010)] // observed: the shard comes before the token and the intents (step 1)
    [InlineData("BOT", "1073741824", "[5,2]", 4010)] // observed (step 1)
    [InlineData("BOT", "1073741824", "[0,1]", 4013)] // observed (step 1)
    [InlineData("1", "1", "[5,2]", 4010)] // hypothesis: the shard comes before the type of the token
    [InlineData("\"OTk5.wrong.token\"", "1073741824", "[0,1]", 4004)] // observed: the token comes before the intents (step 1.e)
    [InlineData("\"x\"", "1", "[0,1]", 4004)] // observed: any string is a wrong token (step 12.c)
    [InlineData("BOT", "131074", "[0,1]", 4013)] // hypothesis: an unknown bit (1 << 17) comes before a privileged intent (1 << 1)
    public async Task Identify_SeveralFaults_ClosesWithTheFirstRefusal(string token, string intents, string shard, int expected)
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.MessageContent });
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendIdentifyAsync(connection, token == "BOT" ? $"\"{discord.Token.RawToken}\"" : token, intents, shard);

        Assert.Equal(expected, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    [Theory, Parity("op 9"), Parity("INVALID_SESSION"), Parity("op 2")]
    [InlineData("""{"token":1,"properties":{},"intents":1}""")] // observed (UR-039, step 12.a)
    [InlineData("""{"properties":{},"intents":1}""")] // observed (UR-095; step 12.g)
    [InlineData("""{"token":null,"properties":{},"intents":1}""")] // observed (UR-095; step 12.h)
    [InlineData("1")] // observed: d is not an object (step 12.j); the next ones: extrapolated
    [InlineData("""{"token":{},"properties":{},"intents":1}""")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    public async Task Identify_WithoutATokenString_ReceivesInvalidSessionAndTheConnectionStaysOpen(string data)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(connection, $$"""{"op":2,"d":{{data}}}""");
        using var invalid = await GatewayTestSupport.ReceiveAsync(connection);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);

        AssertInvalidSession(invalid);
        Assert.Equal("READY", ready!.RootElement.GetProperty("t").GetString());
        Assert.Equal(FirstSession, ready.RootElement.GetProperty("d").GetProperty("session_id").GetString()); // the refused one created none
    }

    [Theory, Parity("op 9"), Parity("INVALID_SESSION")]
    [InlineData("""{"op":2}""")]
    [InlineData("""{"op":6}""")]
    public async Task IdentifyOrResume_WithoutD_ReceivesInvalidSession(string message)
    {
        // Extrapolated from a d that is not an object (UR-039, step 12.j).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(connection, message);

        using var invalid = await GatewayTestSupport.ReceiveAsync(connection);
        AssertInvalidSession(invalid);
    }

    [Fact, Parity("op 2")]
    public async Task Identify_IntentsWrittenAsAString_AreReadAsTheirNumber()
    {
        // Observed (UR-039, step 12.i): READY, then the GUILD_CREATE that GUILDS (1) asks for.
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendIdentifyAsync(connection, $"\"{discord.Token.RawToken}\"", "\"1\"", "[0,1]");

        Assert.Equal([null, null, "READY", "GUILD_CREATE"], Frames(discord).Select(f => f.EventName));
    }

    [Theory, Parity("4013")]
    [InlineData("null")]
    [InlineData("1.5")]
    [InlineData("-1")]
    [InlineData("true")]
    [InlineData("[1]")]
    [InlineData("\"\"")]
    [InlineData("\"x\"")]
    [InlineData("\"-1\"")]
    [InlineData("\"1073741824\"")] // an unknown bit, 1 << 30
    [InlineData("1e400")]
    public async Task Identify_IntentsThatAreNotDocumentedBits_ClosesWith4013(string intents)
    {
        // Extrapolated from absent intents (observed, UR-039, step 2).
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendIdentifyAsync(connection, $"\"{discord.Token.RawToken}\"", intents, "[0,1]");

        Assert.Equal(4013, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    // ----- RESUME on a connection without session -------------------------------------------

    [Theory, Parity("op 6"), Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    [InlineData("1.5", true)] // observed (UR-039, step 7.c); the others: extrapolated
    [InlineData("0", true)]
    [InlineData("\"1\"", true)] // like intents
    [InlineData("2.5", false)]
    [InlineData("1e400", false)] // like any sequence beyond the last s
    public async Task Resume_SequenceThatIsNotAnInteger_ReplaysWhatFollowsIt(string sequence, bool replayed)
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test"); // READY (1), GUILD_CREATE (2)
        await DetachSessionAsync(discord);
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await SendResumeAsync(connection, discord, sequence);

        string?[] expected = replayed ? ["GUILD_CREATE", "RESUMED"] : ["RESUMED"];
        Assert.Equal(expected, Frames(discord).SkipWhile(f => f.Opcode != 6).Skip(1).Select(f => f.EventName));
        Assert.Equal(3, Frames(discord)[^1].Sequence);
    }

    [Theory, Parity("op 9"), Parity("op 6"), Parity("RESUME"), Parity("INVALID_SESSION")]
    [InlineData("-1")] // observed (UR-039, step 7.d); the others: extrapolated
    [InlineData("-0.5")]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"x\"")]
    [InlineData("\"-1\"")]
    [InlineData(null)] // absent
    public async Task Resume_NegativeOrUnreadableSequence_ReceivesInvalidSessionAndLeavesTheSessionResumable(string? sequence)
    {
        await using var discord = FakeDiscord.Create();
        await DetachSessionAsync(discord);
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await SendResumeAsync(connection, discord, sequence);
        using var invalid = await GatewayTestSupport.ReceiveAsync(connection);
        await GatewayTestSupport.ResumeAsync(connection, discord, FirstSession, 1);
        using var resumed = await GatewayTestSupport.ReceiveAsync(connection);

        AssertInvalidSession(invalid);
        Assert.Equal("RESUMED", resumed!.RootElement.GetProperty("t").GetString());
    }

    [Theory, Parity("op 9"), Parity("op 6"), Parity("RESUME"), Parity("INVALID_SESSION")]
    [InlineData("\"OTk5.wrong.token\"")] // observed (UR-039, step 3)
    [InlineData("1")] // hypothesis
    [InlineData("null")] // hypothesis
    public async Task Resume_WrongToken_ReceivesInvalidSessionAndLeavesTheSessionResumable(string token)
    {
        await using var discord = FakeDiscord.Create();
        await DetachSessionAsync(discord);
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);

        await GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":6,"d":{"token":{{{token}}},"session_id":"{{{FirstSession}}}","seq":1}}"""
        );
        using var invalid = await GatewayTestSupport.ReceiveAsync(connection);
        await GatewayTestSupport.ResumeAsync(connection, discord, FirstSession, 1);
        using var resumed = await GatewayTestSupport.ReceiveAsync(connection);

        AssertInvalidSession(invalid);
        Assert.Equal("RESUMED", resumed!.RootElement.GetProperty("t").GetString());
    }

    [Fact, Parity("op 6"), Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    public async Task ResumeAsync_SequenceNeverSent_ReceivesResumedWithoutReplayAndTheSessionLives()
    {
        // Observed (UR-039, step 7): the sequence is not checked, no 4007.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        var received = Receive(client);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence + 1_000, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(sessionId, client.SessionId);
        Assert.Equal(sequence + 1, client.SequenceNumber); // the next s of the session, not of the sequence sent
        var frames = Frames(discord);
        Assert.DoesNotContain(frames, f => f.IsReplay);
        Assert.DoesNotContain(frames, f => f is { CloseCode: not null, Direction: GatewayFrameDirection.ToClient });

        await client.Rest.SendMessageAsync(general.Id, "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(["after"], received);
    }

    // ----- RESUME of a session bound to another connection ----------------------------------

    [Fact, Parity("op 6"), Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    public async Task ResumeAsync_SessionOfAnotherConnectedClient_TransfersItAndLeavesTheFirstConnectionOpen()
    {
        // Observed (UR-039, step 4).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        var receivedByFirst = Receive(first);
        var receivedBySecond = Receive(second);
        var guilds = 0;
        second.GuildCreate += _ =>
        {
            Interlocked.Increment(ref guilds);
            return default;
        };

        await second.ResumeAsync(first.SessionId!, 1, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);
        await second.Rest.SendMessageAsync(general.Id, "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct); // the dispossessed connection does not hold the barrier

        Assert.Equal(1, Volatile.Read(ref guilds)); // the GUILD_CREATE after s = 1, replayed
        Assert.Equal(["after"], receivedBySecond);
        Assert.Empty(receivedByFirst);
        Assert.Equal(first.SessionId, second.SessionId);
        Assert.Equal(WebSocketStatus.Ready, first.Status);
        await discord.Gateway.WaitForReadyAsync(first, Ct); // the documented limit: the check follows the session
        var toFirst = Frames(discord).Where(f => f.ConnectionNumber == 1).ToList();
        Assert.Equal("GUILD_CREATE", toFirst[^1].EventName); // nothing since the transfer: no dispatch, no op 9, no close
    }

    [Fact, Parity("op 6"), Parity("RESUME"), Parity("resume-replay")]
    public async Task Resume_FactCommittedButNotPumpedBeforeTheTransfer_GoesToTheFirstConnectionThenIsReplayedOnce()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        using var second = await GatewayTestSupport.OpenAsync(discord);

        // The Gateway lock keeps the background pump away: the RESUME, processed before the send returns, is what pumps the fact.
        ValueTask resume;
        lock (discord.GatewayServer.Gate)
        {
            general.Message("pending", alice);
            Assert.DoesNotContain(Frames(discord), f => f.EventName == "MESSAGE_CREATE");
            resume = GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 2);
        }

        await resume;

        (int, string?, int?, bool)[] expected = [(1, "MESSAGE_CREATE", 3, false), (2, "MESSAGE_CREATE", 3, true), (2, "RESUMED", 4, false)];
        var dispatches = Frames(discord).Where(f => f.Opcode == 0).Skip(2); // after READY (1) and GUILD_CREATE (2)
        Assert.Equal(expected, dispatches.Select(f => (f.ConnectionNumber, f.EventName, f.Sequence, f.IsReplay)));
    }

    [Fact, Parity("op 6")]
    public async Task ResumeAsync_SessionOfAnotherConnectedClient_SurvivesTheCloseOfTheFirstClient()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        var received = Receive(second);
        await second.ResumeAsync(first.SessionId!, first.SequenceNumber, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        await first.CloseAsync(cancellationToken: Ct); // 1000 ends the session a connection holds; this one holds none
        await second.Rest.SendMessageAsync(general.Id, "after", cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        Assert.Equal(["after"], received);
    }

    [Fact, Parity("op 6")]
    public async Task ResumeAsync_BackFromTheDispossessedConnection_TransfersTheSessionAgain()
    {
        // Extrapolated: a connection resumes any live session, whatever it held (UR-039, steps 4.b and 4.i).
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        await second.ResumeAsync(first.SessionId!, first.SequenceNumber, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        await first.SendMessageAsync(
            Encoding.UTF8.GetBytes(GatewayTestSupport.ResumeJson(discord, FirstSession, second.SequenceNumber)),
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var last = Frames(discord)[^1];
        Assert.Equal((1, "RESUMED", 3), (last.ConnectionNumber, last.EventName, last.Sequence)); // READY, RESUMED of the second, RESUMED of the first
    }

    [Fact, Parity("op 6"), Parity("op 1"), Parity("op 3")]
    public async Task UpdatePresenceAsync_OnADispossessedConnection_IsAcceptedAndTheHeartbeatAnswered()
    {
        // Observed (UR-039, step 4.h): no 4003.
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        await second.ResumeAsync(first.SessionId!, first.SequenceNumber, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        await first.UpdatePresenceAsync(new(UserStatusType.Online), cancellationToken: Ct);
        await first.SendMessageAsync("""{"op":1,"d":null}"""u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([10, 2, 0, 3, 1, 11], Frames(discord).Where(f => f.ConnectionNumber == 1).Select(f => f.Opcode));
        Assert.Equal(WebSocketStatus.Ready, first.Status);
    }

    [Theory, Parity("op 6")]
    [InlineData(4, """{"guild_id":"GUILD","channel_id":"VOICE","self_mute":false,"self_deaf":false}""")]
    [InlineData(8, """{"guild_id":"GUILD","query":"","limit":0}""")]
    [InlineData(31, """{"guild_ids":["GUILD"]}""")]
    [InlineData(43, """{"guild_id":"GUILD","fields":["status"]}""")]
    public async Task Message_OtherCommandOnADispossessedConnection_IsAcceptedWithoutEffect(int opcode, string data)
    {
        // Extrapolated from opcode 3 (UR-039, step 4.h).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var voice = guild.VoiceChannel("voice");
        const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildVoiceStates;
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, Intents);
        using var second = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 2);
        var before = Frames(discord).Count;

        data = data.Replace("GUILD", $"{guild.Id}", StringComparison.Ordinal).Replace("VOICE", $"{voice.Id}", StringComparison.Ordinal);
        await GatewayTestSupport.SendTextAsync(first, $$"""{"op":{{opcode}},"d":{{data}}}""");

        // Nothing but the message itself: no close, no answer, no VOICE_STATE_UPDATE on either connection.
        Assert.Equal([opcode], Frames(discord).Skip(before).Select(f => f.Opcode));
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
    }

    [Theory, Parity("4001")]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(8)]
    public async Task Message_MalformedCommandOnADispossessedConnection_ClosesWith4001AndLeavesTheTransferredSessionAlone(int opcode)
    {
        // Hypothesis (UR-144): malformed like on a bound connection.
        await using var discord = FakeDiscord.Create();
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);
        using var second = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 1);

        await GatewayTestSupport.SendTextAsync(first, $$$"""{"op":{{{opcode}}},"d":{}}""");

        var close = Frames(discord)[^1];
        Assert.Equal((1, 4001, null), (close.ConnectionNumber, close.CloseCode, close.SessionId));
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
    }

    [Fact, Parity("op 2")]
    public async Task Identify_OnADispossessedConnection_CreatesASecondSessionAndKeepsTheTransferredOne()
    {
        // Observed after the unsolicited op 9 such a connection receives (UR-136; UR-039, step 4.f), which the fake does not send; extrapolated here.
        await using var discord = FakeDiscord.Create();
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);
        using var second = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 1);
        second.Abort(); // the session is detached, and the second client is the one that left it

        await GatewayTestSupport.IdentifyAsync(first, discord);

        // « One live session per client and per shard » ends the sessions this client left, not the one another client took.
        Assert.True(discord.GatewayServer.IsSessionReady(SecondSession));
        using var third = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(third, discord, FirstSession, 1);
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
    }

    [Fact]
    public async Task StartAsync_AfterResumingTheSessionOfAnotherClient_EndsItLikeItsOwn()
    {
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        await second.ResumeAsync(first.SessionId!, first.SequenceNumber, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);
        await second.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        await second.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);
        using var third = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(third);
        await GatewayTestSupport.ResumeAsync(third, discord, FirstSession, 1);
        using var answer = await GatewayTestSupport.ReceiveAsync(third);

        Assert.Equal(SecondSession, second.SessionId);
        AssertInvalidSession(answer);
    }

    [Fact]
    public async Task FlushAsync_DispossessedConnectionRefusedByInvalidSession_IsBusyAgain()
    {
        // The mark falls with its IDENTIFY or RESUME: a client that shakes hands again is awaited like any other.
        await using var discord = FakeDiscord.Create();
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);
        using var second = discord.CreateGatewayClient();
        await second.ResumeAsync(FirstSession, 1, Ct);
        using var hello = await GatewayTestSupport.ReceiveAsync(first);
        using var ready = await GatewayTestSupport.ReceiveAsync(first);
        var pending = GatewayTestSupport.ReceiveAsync(first);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        await GatewayTestSupport.ResumeAsync(first, discord, "unknown", 1);
        using var invalid = await pending;
        var next = GatewayTestSupport.ReceiveAsync(first);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var flush = discord.Gateway.FlushAsync(cancellation.Token);
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => flush);

        AssertInvalidSession(invalid);
        Assert.Contains("connection #1: handshake in progress", error.Message, StringComparison.Ordinal);
        first.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => next);
    }

    // ----- RESUME on a bound connection -----------------------------------------------------

    [Fact, Parity("op 6"), Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    public async Task Resume_OwnSessionOnTheBoundConnection_ReplaysThenResumesWithoutClosing()
    {
        // Observed (UR-039, step 10).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);
        var received = Receive(client);
        var resumed = 0;
        client.Resume += () =>
        {
            Interlocked.Increment(ref resumed);
            return default;
        };

        await client.SendMessageAsync(
            Encoding.UTF8.GetBytes(GatewayTestSupport.ResumeJson(discord, FirstSession, 1)),
            cancellationToken: Ct
        );
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.SendMessageAsync(general.Id, "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(1, Volatile.Read(ref resumed));
        Assert.Equal(["after"], received); // still bound to the same connection
        (string?, int?, bool)[] expected =
        [
            ("READY", 1, false),
            ("GUILD_CREATE", 2, false),
            ("GUILD_CREATE", 2, true),
            ("RESUMED", 3, false),
            ("MESSAGE_CREATE", 4, false),
        ];
        var frames = Frames(discord);
        Assert.Equal(expected, frames.Where(f => f.Opcode == 0).Select(f => (f.EventName, f.Sequence, f.IsReplay)));
        Assert.All(frames, f => Assert.Equal((1, (int?)null), (f.ConnectionNumber, f.CloseCode)));
    }

    [Fact, Parity("op 6"), Parity("RESUME"), Parity("RESUMED"), Parity("resume-replay")]
    public async Task Resume_SessionOfAnotherConnectionOnABoundConnection_TransfersItWithoutClosing()
    {
        // Observed (UR-039, step 4.i): RESUMED, no 4005.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);
        var receivedByFirst = Receive(first);
        var receivedBySecond = Receive(second);

        await second.SendMessageAsync(
            Encoding.UTF8.GetBytes(GatewayTestSupport.ResumeJson(discord, FirstSession, 1)),
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);
        await second.Rest.SendMessageAsync(general.Id, "after", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(receivedByFirst);
        Assert.Equal(["after"], receivedBySecond);

        // The documented limit: NetCord takes its SessionId from READY only, and the session it still names is detached.
        Assert.Equal(SecondSession, second.SessionId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(second, Ct));

        var frames = Frames(discord);
        Assert.DoesNotContain(frames, f => f.CloseCode is not null);
        (string?, int?, string?, bool)[] expected =
        [
            ("GUILD_CREATE", 2, FirstSession, true),
            ("RESUMED", 3, FirstSession, false),
            ("MESSAGE_CREATE", 4, FirstSession, false),
        ];
        Assert.Equal(
            expected,
            frames.SkipWhile(f => f.Opcode != 6).Where(f => f.Opcode == 0).Select(f => (f.EventName, f.Sequence, f.SessionId, f.IsReplay))
        );
    }

    [Fact, Parity("op 6"), Parity("resume-replay")]
    public async Task Resume_AnotherSessionOnABoundConnection_LeavesTheSessionItHeldResumable()
    {
        // Extrapolated: UR-039 does not tell what becomes of the abandoned session.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        const GatewayIntents Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages;
        using var first = await DispatchTestSupport.IdentifyRawAsync(discord, Intents);
        using var second = await DispatchTestSupport.IdentifyRawAsync(discord, Intents);

        await GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 2);
        Assert.False(discord.GatewayServer.IsSessionReady(SecondSession));
        general.Message("missed", alice);
        using var third = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(third, discord, SecondSession, 2);

        Assert.Equal(
            [(null, false), ("MESSAGE_CREATE", true), ("RESUMED", false)],
            Frames(discord)
                .Where(f => f is { ConnectionNumber: 3, Direction: GatewayFrameDirection.ToClient })
                .Select(f => (f.EventName, f.IsReplay))
        );
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
    }

    [Theory, Parity("op 6"), Parity("op 9"), Parity("INVALID_SESSION")]
    [InlineData("""{"token":"TOKEN","session_id":"unknown","seq":1}""")]
    [InlineData("""{"token":"OTk5.wrong.token","session_id":"00000000000000000000000000000001","seq":1}""")]
    [InlineData("""{"token":"TOKEN","session_id":"00000000000000000000000000000001"}""")]
    [InlineData("null")]
    public async Task Resume_RefusedOnABoundConnection_ReceivesInvalidSessionAndNetCordIdentifiesAgain(string data)
    {
        // Extrapolated: refused like on a connection without session (UR-039, steps 3, 7.d and 9). The connection then has no session, so that it
        // accepts the IDENTIFY with which NetCord answers op 9.
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        await client.SendMessageAsync(
            Encoding.UTF8.GetBytes($$"""{"op":6,"d":{{data.Replace("TOKEN", discord.Token.RawToken, StringComparison.Ordinal)}}}"""),
            cancellationToken: Ct
        );
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal([10, 2, 0, 6, 9, 2, 0], Frames(discord).Select(f => f.Opcode)); // one connection, no close
        Assert.Equal(SecondSession, client.SessionId);
    }

    // ----- Support --------------------------------------------------------------------------

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Creates the first session of the fake and leaves it detached.</summary>
    private static async Task DetachSessionAsync(FakeDiscord discord)
    {
        using var connection = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);
    }

    private static List<string> Receive(GatewayClient client)
    {
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };
        return received;
    }

    private static ValueTask SendIdentifyAsync(
        global::NetCord.Gateway.WebSockets.IWebSocketConnection connection,
        string token,
        string intents,
        string shard
    ) =>
        GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":2,"d":{"token":{{{token}}},"properties":{},"intents":{{{intents}}},"shard":{{{shard}}}}}"""
        );

    /// <summary>Sends a RESUME of the first session with a <c>seq</c> written as is, or without it.</summary>
    private static ValueTask SendResumeAsync(
        global::NetCord.Gateway.WebSockets.IWebSocketConnection connection,
        FakeDiscord discord,
        string? sequence
    )
    {
        var seq = sequence is null ? "" : $",\"seq\":{sequence}";
        return GatewayTestSupport.SendTextAsync(
            connection,
            $$$"""{"op":6,"d":{"token":"{{{discord.Token.RawToken}}}","session_id":"{{{FirstSession}}}"{{{seq}}}}}"""
        );
    }

    private static IReadOnlyList<GatewayFrameEntry> Frames(FakeDiscord discord) => discord.GatewayServer.Frames.Snapshot();

    private static void AssertInvalidSession(System.Text.Json.JsonDocument? frame)
    {
        Assert.NotNull(frame);
        Assert.Equal(9, GatewayTestSupport.Opcode(frame));
        Assert.False(frame.RootElement.GetProperty("d").GetBoolean());
    }
}
