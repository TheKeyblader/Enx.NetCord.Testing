using System.Text.Json;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.Rest;
using NetCord.Gateway;
using Xunit;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-05: the commands of <c>discord.Gateway</c> (ADR 0009, § 8): <c>Disconnect</c>, <c>RequestReconnect</c>, <c>InvalidateSession</c>, their targets
/// and refusals, and the resumption that follows them. Through the real NetCord client; the journal shows the frames it does not expose, and a raw
/// connection plays the clients NetCord is not.
/// </summary>
public sealed class GatewayCommandTests
{
    private const string FirstSession = "00000000000000000000000000000001";
    private const string SecondSession = "00000000000000000000000000000002";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Gets the three commands, for what they share.</summary>
    public static TheoryData<string> Commands => ["Disconnect", "RequestReconnect", "InvalidateSession"];

    // ----- Disconnect: close codes ----------------------------------------------------------

    [Theory, Parity("4000"), Parity("4008"), Parity("RESUME"), Parity("RESUMED"), Parity("op 6")]
    [InlineData(DiscordGatewayCloseCode.UnknownError, "Unknown error")]
    [InlineData(DiscordGatewayCloseCode.UnknownOpcode, "Unknown opcode")]
    [InlineData(DiscordGatewayCloseCode.DecodeError, "Decode error")]
    [InlineData(DiscordGatewayCloseCode.NotAuthenticated, "Not authenticated")]
    [InlineData(DiscordGatewayCloseCode.RateLimited, "Rate limited")]
    [InlineData((DiscordGatewayCloseCode)1000, null)] // hypothesis: the docs only speak of a 1000 or 1001 sent by the client (UR-136)
    [InlineData((DiscordGatewayCloseCode)1001, null)] // same hypothesis (UR-136)
    public async Task Disconnect_CodeThatKeepsTheSession_NetCordReconnectsAndResumes(DiscordGatewayCloseCode code, string? reason)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);
        var resumed = 0;
        client.Resume += () =>
        {
            Interlocked.Increment(ref resumed);
            return default;
        };

        discord.Gateway.Disconnect(code);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var args = await disconnected.Task.WaitAsync(Ct);
        Assert.Equal(((int)code, reason, true), ((int)args.CloseStatus!.Value, args.CloseStatusDescription, args.Reconnect));
        Assert.Equal(1, Volatile.Read(ref resumed));
        Assert.Equal(FirstSession, client.SessionId);
        (int?, string?)[] expected = [(10, null), (6, null), (0, "RESUMED")];
        Assert.Equal(expected, On(discord, 2).Select(f => (f.Opcode, f.EventName)));
    }

    [Theory, Parity("4007"), Parity("4009"), Parity("4005"), Parity("op 9"), Parity("INVALID_SESSION")]
    [InlineData(DiscordGatewayCloseCode.AlreadyAuthenticated)]
    [InlineData(DiscordGatewayCloseCode.InvalidSequence)]
    [InlineData(DiscordGatewayCloseCode.SessionTimedOut)]
    public async Task Disconnect_CodeThatEndsTheSession_NetCordReconnectsAndIdentifiesAgain(DiscordGatewayCloseCode code)
    {
        // « Reconnect and start a new session » (4007, 4009): NetCord always tries to resume first, and the refusal makes it identify.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        discord.Gateway.Disconnect(code, client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var args = await disconnected.Task.WaitAsync(Ct);
        Assert.Equal(((int)code, true), ((int)args.CloseStatus!.Value, args.Reconnect));
        Assert.Equal(SecondSession, client.SessionId);
        (int?, string?)[] expected = [(10, null), (6, null), (9, null), (2, null), (0, "READY"), (0, "GUILD_CREATE")];
        Assert.Equal(expected, On(discord, 2).Select(f => (f.Opcode, f.EventName)));
        Assert.True(client.Cache.Guilds.ContainsKey(guild.Id));
    }

    [Theory, Parity("4004"), Parity("4010"), Parity("4011"), Parity("4012"), Parity("4013"), Parity("4014")]
    [InlineData(DiscordGatewayCloseCode.AuthenticationFailed)]
    [InlineData(DiscordGatewayCloseCode.InvalidShard)]
    [InlineData(DiscordGatewayCloseCode.ShardingRequired)]
    [InlineData(DiscordGatewayCloseCode.InvalidApiVersion)]
    [InlineData(DiscordGatewayCloseCode.InvalidIntents)]
    [InlineData(DiscordGatewayCloseCode.DisallowedIntents)]
    public async Task Disconnect_CodeWithoutReconnection_NetCordStopsAndCanBeStartedAgain(DiscordGatewayCloseCode code)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var disconnected = GatewayTestSupport.ObserveDisconnect(client);

        discord.Gateway.Disconnect(code);
        await discord.Gateway.FlushAsync(Ct);

        var args = await disconnected.Task.WaitAsync(Ct);
        Assert.Equal(((int)code, false), ((int)args.CloseStatus!.Value, args.Reconnect));
        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
        Assert.Empty(On(discord, 2));
        Assert.Throws<InvalidOperationException>(() => discord.Gateway.Disconnect(code, client)); // the session is over

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Equal(SecondSession, client.SessionId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    [InlineData(5000)]
    public async Task Disconnect_NotAWebSocketCloseCode_ThrowsArgumentOutOfRangeException(int code)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        Assert.Throws<ArgumentOutOfRangeException>("closeCode", () => discord.Gateway.Disconnect((DiscordGatewayCloseCode)code));
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
    }

    [Fact, Parity("4000")]
    public async Task Disconnect_ThenASendBeforeTheCloseIsRead_IsIgnoredWithoutException()
    {
        // In a handler, NetCord does not read: the close stays queued, and the heartbeat crosses it.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        Exception? failure = null;
        var sent = 0;
        client.MessageCreate += async _ =>
        {
            discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
            failure = await Record.ExceptionAsync(() =>
                client.SendMessageAsync("""{"op":1,"d":3}"""u8.ToArray(), cancellationToken: Ct).AsTask()
            );
            Interlocked.Increment(ref sent);
        };

        general.Message("hello", alice);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(1, Volatile.Read(ref sent));
        Assert.Null(failure);
        (int?, int?)[] expected = [(0, null), (null, 4000), (1, null)]; // the message, the close, the ignored heartbeat: no op 11
        Assert.Equal(expected, On(discord, 1).TakeLast(3).Select(f => (f.Opcode, f.CloseCode)));
        Assert.Equal(FirstSession, client.SessionId);
    }

    // ----- Missed events --------------------------------------------------------------------

    [Fact, Parity("resume-replay"), Parity("RESUME"), Parity("RESUMED"), Parity("op 6")]
    public async Task ResumeAsync_AfterMessagesMissedWhileClosed_ReceivesThemOnceInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var received = Receive(client);
        general.Message("before", alice);
        await discord.Gateway.FlushAsync(Ct);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        general.Message("missed 1", alice);
        general.Message("missed 2", alice);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(["before"], received);

        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        general.Message("after", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["before", "missed 1", "missed 2", "after"], received);
        (string?, int?, bool)[] expected =
        [
            ("MESSAGE_CREATE", sequence + 1, true),
            ("MESSAGE_CREATE", sequence + 2, true),
            ("RESUMED", sequence + 3, false),
            ("MESSAGE_CREATE", sequence + 4, false),
        ];
        Assert.Equal(expected, On(discord, 2).Where(f => f.Opcode == 0).Select(f => (f.EventName, f.Sequence, f.IsReplay)));
    }

    [Theory, Parity("resume-replay"), Parity("4000"), Parity("op 7"), Parity("RECONNECT")]
    [InlineData("Disconnect")]
    [InlineData("RequestReconnect")]
    public async Task Command_BetweenTwoMessages_DispatchesTheFirstBeforeActingAndReplaysTheSecond(string command)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var received = Receive(client);
        var sequence = client.SequenceNumber;

        // The Gateway lock keeps the background pump and NetCord away: only the command can pump the first message, only the RESUME the second.
        lock (discord.GatewayServer.Gate)
        {
            general.Message("before", alice);
            Run(discord, command, client);
            general.Message("missed", alice);
        }

        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(["before", "missed"], received);
        var beforeTheCommand = On(discord, 1).TakeWhile(f => f.Opcode != 7 && f.CloseCode is null).Last();
        Assert.Equal(("MESSAGE_CREATE", sequence + 1), (beforeTheCommand.EventName, beforeTheCommand.Sequence));

        // After an op 7 the session stays bound: the second message may be written there too, but NetCord reads nothing more and it is replayed.
        (string?, int?, bool)[] expected = [("MESSAGE_CREATE", sequence + 2, true), ("RESUMED", sequence + 3, false)];
        Assert.Equal(expected, On(discord, 2).Where(f => f.Opcode == 0).Select(f => (f.EventName, f.Sequence, f.IsReplay)));
    }

    // ----- RequestReconnect -----------------------------------------------------------------

    [Fact, Parity("op 7"), Parity("RECONNECT"), Parity("RESUME"), Parity("op 6")]
    public async Task RequestReconnect_ConnectedClient_DropsTheConnectionAndResumesTheSession()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var events = new List<string>();
        client.Disconnect += _ => Add("Disconnect");
        client.Close += () => Add("Close");
        client.Resume += () => Add("Resume");

        discord.Gateway.RequestReconnect(client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(["Close", "Resume"], events);
        Assert.Equal(FirstSession, client.SessionId);
        var reconnect = On(discord, 1)[^1]; // no close follows, from either side
        Assert.Equal((7, FirstSession), (reconnect.Opcode, reconnect.SessionId));
        var payload = reconnect.ReadPayload()!.Value;
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("d").ValueKind);
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("s").ValueKind);
        (int?, string?)[] expected = [(10, null), (6, null), (0, "RESUMED")];
        Assert.Equal(expected, On(discord, 2).Select(f => (f.Opcode, f.EventName)));

        ValueTask Add(string name)
        {
            events.Add(name);
            return default;
        }
    }

    [Fact]
    public async Task FlushAsync_ConnectionAbortedAfterReadingAReconnect_WaitsForTheNewConnection()
    {
        // NetCord aborts, then connects again: between the two there is no connection at all, and the Gateway is not idle.
        await using var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        using var connection = await IdentifyAsync(discord, provider);
        discord.Gateway.RequestReconnect();
        using var reconnect = await GatewayTestSupport.ReceiveAsync(connection);

        connection.Abort();

        var flush = discord.Gateway.FlushAsync(Ct);
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            discord.Gateway.FlushAsync(new CancellationToken(canceled: true))
        );
        Assert.Equal(7, GatewayTestSupport.Opcode(reconnect!));
        Assert.Contains("reconnection expected after the Reconnect (opcode 7) on connection #1", error.Message, StringComparison.Ordinal);
        Assert.False(flush.IsCompleted);

        using var next = provider.CreateConnection();
        await next.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
        await GatewayTestSupport.ResumeAsync(next, discord, FirstSession, 1);
        using var hello = await GatewayTestSupport.ReceiveAsync(next);
        using var resumed = await GatewayTestSupport.ReceiveAsync(next);
        var pending = GatewayTestSupport.ReceiveAsync(next);
        await flush.WaitAsync(Ct);
        next.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => pending);
    }

    [Theory]
    [InlineData("Disconnect", true)]
    [InlineData("Disconnect", false)]
    [InlineData("RequestReconnect", true)]
    [InlineData("RequestReconnect", false)]
    public async Task FlushAsync_ClientClosedInsteadOfReconnecting_Completes(string command, bool read)
    {
        // The client closes itself, whether it has read the close or the Reconnect or not: nothing will come back.
        await using var discord = FakeDiscord.Create();
        using var connection = await IdentifyAsync(discord, discord.GatewayServer.CreateProvider());
        Run(discord, command);
        if (read)
        {
            using var frame = await GatewayTestSupport.ReceiveAsync(connection);
        }

        await connection.CloseAsync(1000, null, Ct);

        Assert.True(discord.Gateway.FlushAsync(Ct).IsCompletedSuccessfully);
    }

    [Fact]
    public async Task FlushAsync_NewConnectionClosedBeforeItIsBound_Completes()
    {
        // The client reconnects after the op 7, then stops before resuming: the expectation set by connection #1 must not outlive it.
        await using var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        using var connection = await IdentifyAsync(discord, provider);
        discord.Gateway.RequestReconnect();
        using var reconnect = await GatewayTestSupport.ReceiveAsync(connection);
        connection.Abort();
        using var next = provider.CreateConnection();
        await next.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
        Assert.NotNull(provider.ExpectedReconnect);

        await next.CloseAsync(1000, null, Ct);

        Assert.True(discord.Gateway.FlushAsync(Ct).IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData("Disconnect")]
    [InlineData("RequestReconnect")]
    public async Task FlushAsync_ClientClosedInItsConnectHandlerWhileReconnecting_Completes(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Connect += async () =>
        {
            await client.CloseAsync(cancellationToken: Ct);
            closed.TrySetResult();
        };

        Run(discord, command, client);
        await closed.Task.WaitAsync(Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
        Assert.Equal(1000, On(discord, 2)[^1].CloseCode);
    }

    // ----- InvalidateSession ----------------------------------------------------------------

    [Theory, Parity("op 9"), Parity("INVALID_SESSION")]
    [InlineData(false)]
    [InlineData(true)] // NetCord does not read d (UR-038): same reaction
    public async Task InvalidateSession_ConnectedClient_IdentifiesAgainOnTheSameConnection(bool resumable)
    {
        // Discord accepts this IDENTIFY after an unsolicited op 9 with d false, on the same connection (observed, UR-136; UR-039, step 4.f); with
        // d true, it is a hypothesis.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var received = Receive(client);

        discord.Gateway.InvalidateSession(resumable, client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        general.Message("after", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(SecondSession, client.SessionId);
        Assert.Equal(["after"], received);
        var frames = Frames(discord);
        Assert.All(frames, f => Assert.Equal((1, (int?)null), (f.ConnectionNumber, f.CloseCode)));
        var invalid = Assert.Single(frames, f => f.Opcode == 9);
        Assert.Equal((FirstSession, resumable), (invalid.SessionId, invalid.ReadPayload()!.Value.GetProperty("d").GetBoolean()));

        // Either way the first session is over: ended by the command, or by the IDENTIFY of the client that had left it.
        using var other = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.ResumeAsync(other, discord, FirstSession, 1);
        Assert.Equal(9, Frames(discord)[^1].Opcode);
    }

    [Theory, Parity("op 9"), Parity("INVALID_SESSION")]
    [InlineData(true, 0)]
    [InlineData(false, 9)]
    public async Task InvalidateSession_ClientThatResumesOnTheSameConnection_SucceedsOnlyWhenResumable(bool resumable, int expected)
    {
        // NetCord identifies instead: a raw client. That Discord accepts this RESUME without a new connection is a hypothesis (UR-136).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var connection = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        discord.Gateway.InvalidateSession(resumable);
        general.Message("missed", alice);
        await GatewayTestSupport.ResumeAsync(connection, discord, FirstSession, 2);

        var answer = Frames(discord).SkipWhile(f => f.Opcode != 6).Skip(1).ToList();
        Assert.Equal(expected, answer[^1].Opcode);
        string?[] events = resumable ? ["MESSAGE_CREATE", "RESUMED"] : [null];
        Assert.Equal(events, answer.Select(f => f.EventName));
    }

    [Theory, Parity("4003")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidateSession_ThenASendThatNeedsASession_ClosesWith4003(bool resumable)
    {
        // « or this session has been invalidated » (opcodes-and-status-codes.mdx, 4003).
        await using var discord = FakeDiscord.Create();
        using var connection = await DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.Guilds);

        discord.Gateway.InvalidateSession(resumable);
        await GatewayTestSupport.SendTextAsync(connection, """{"op":3,"d":{}}""");

        Assert.Equal(4003, await GatewayTestSupport.ReceiveCloseAsync(connection));
    }

    // ----- Targets --------------------------------------------------------------------------

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_WithAClient_LeavesTheOthersAlone(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);

        Run(discord, command, second);
        await discord.Gateway.WaitForReadyAsync(second, Ct);
        await discord.Gateway.WaitForReadyAsync(first, Ct);

        Assert.Equal([10, 2, 0], On(discord, 1).Select(f => f.Opcode));
        AssertCommanded(command, On(discord, 2)[3]);
        Assert.Equal(FirstSession, first.SessionId);
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_WithoutClient_ReachesEveryReadySession(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);

        Run(discord, command);
        await discord.Gateway.WaitForReadyAsync(first, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        AssertCommanded(command, On(discord, 1)[3]);
        AssertCommanded(command, On(discord, 2)[3]);
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_OnAClientWhoseSessionWasTransferred_ReachesTheConnectionThatResumedIt(string command)
    {
        // The documented limit of a transfer (ADR 0009, amendment 09C): a client is found by its session.
        await using var discord = FakeDiscord.Create();
        using var first = await StartAsync(discord);
        using var second = discord.CreateGatewayClient();
        await second.ResumeAsync(first.SessionId!, first.SequenceNumber, Ct);
        await discord.Gateway.WaitForReadyAsync(second, Ct);
        var before = (First: On(discord, 1).Count, Second: On(discord, 2).Count);

        Run(discord, command, first);
        await discord.Gateway.WaitForReadyAsync(second, Ct);

        Assert.Equal(before.First, On(discord, 1).Count); // the dispossessed connection is told nothing and stays open
        AssertCommanded(command, On(discord, 2)[before.Second]);
        Assert.Equal(WebSocketStatus.Ready, first.Status);
        Assert.Equal(command == "InvalidateSession" ? SecondSession : FirstSession, second.SessionId);
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_WithOneShard_LeavesTheOtherShardAlone(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);
        var (target, other) = (sharded[1].SessionId, sharded[0].SessionId);

        Run(discord, command, sharded[1]);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var commanded = Assert.Single(Frames(discord), f => f.Opcode is 7 or 9 || f.CloseCode is not null);
        AssertCommanded(command, commanded);
        Assert.Equal(target, commanded.SessionId);
        Assert.Equal(other, sharded[0].SessionId);
    }

    [Fact, Parity("4000")]
    public async Task Disconnect_WithoutClient_ReconnectsEveryShard()
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);
        var sessions = sharded.Select(s => s.SessionId).ToList();

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Assert.Equal(sessions, sharded.Select(s => s.SessionId));
        Assert.Equal(2, Frames(discord).Count(f => f.CloseCode == 4000));
        Assert.Equal(2, Frames(discord).Count(f => f.EventName == "RESUMED"));
    }

    // ----- Refusals -------------------------------------------------------------------------

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_ClientOfAnotherFake_ThrowsArgumentException(string command)
    {
        await using var discord = FakeDiscord.Create();
        await using var other = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        using var foreign = await StartAsync(other); // same session ID, another token instance

        Assert.Throws<ArgumentException>("client", () => Run(discord, command, foreign));
        Assert.Equal(3, Frames(discord).Count); // nothing was sent to the client of this fake
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_NoReadyClient_ThrowsInvalidOperationException(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();

        var none = Assert.Throws<InvalidOperationException>(() => Run(discord, command));
        var notStarted = Assert.Throws<InvalidOperationException>(() => Run(discord, command, client));

        Assert.Contains("No gateway client is ready", none.Message, StringComparison.Ordinal);
        Assert.Contains("status Disconnected, session none", notStarted.Message, StringComparison.Ordinal);
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_ClientWithoutReadySession_ThrowsEvenWhenAnotherIsReady(string command)
    {
        await using var discord = FakeDiscord.Create();
        using var closed = await StartAsync(discord);
        using var ready = await StartAsync(discord);
        await closed.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct); // detached, still resumable

        var error = Assert.Throws<InvalidOperationException>(() => Run(discord, command, closed));

        Assert.Contains($"session {FirstSession}", error.Message, StringComparison.Ordinal);
        Assert.True(discord.GatewayServer.IsSessionReady(SecondSession));
    }

    [Theory, MemberData(nameof(Commands))]
    public async Task Command_AfterTheFakeIsDisposed_ThrowsObjectDisposedException(string command)
    {
        var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => Run(discord, command));
        Assert.Throws<ObjectDisposedException>(() => Run(discord, command, client));
    }

    [Fact]
    public async Task Disconnect_AfterThePumpFailed_ThrowsWithTheCause()
    {
        await using var discord = FakeDiscord.Create();
        var server = new FakeGatewayServer(
            discord.State,
            discord.Token.RawToken,
            discord.ApplicationId,
            RestPipelineContext.DefaultHostname,
            TimeSpan.FromSeconds(45),
            GatewayIntents.MessageContent,
            translate: _ => throw new FormatException("translation bug")
        );
        try
        {
            using var connection = server.CreateProvider().CreateConnection();
            await connection.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
            await GatewayTestSupport.IdentifyAsync(connection, discord);
            discord.Seed.User("alice");

            var error = Assert.Throws<InvalidOperationException>(() =>
                new FakeDiscordGateway(server, discord.Token).Disconnect(DiscordGatewayCloseCode.UnknownError)
            );

            Assert.IsType<FormatException>(error.InnerException);
        }
        finally
        {
            server.Close();
        }
    }

    // ----- Support --------------------------------------------------------------------------

    private static void Run(FakeDiscord discord, string command, GatewayClient? client = null)
    {
        switch (command)
        {
            case "Disconnect":
                discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
                break;
            case "RequestReconnect":
                discord.Gateway.RequestReconnect(client);
                break;
            case "InvalidateSession":
                discord.Gateway.InvalidateSession(client: client);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, null);
        }
    }

    private static void AssertCommanded(string command, GatewayFrameEntry frame)
    {
        (int?, int?) expected = command switch
        {
            "Disconnect" => (null, 4000),
            "RequestReconnect" => (7, null),
            _ => (9, null),
        };
        Assert.Equal(expected, (frame.Opcode, frame.CloseCode));
        Assert.Equal(GatewayFrameDirection.ToClient, frame.Direction);
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Opens a raw connection of a provider, identifies and reads HELLO and READY.</summary>
    private static async Task<global::NetCord.Gateway.WebSockets.IWebSocketConnection> IdentifyAsync(
        FakeDiscord discord,
        FakeWebSocketConnectionProvider provider
    )
    {
        var connection = provider.CreateConnection();
        await connection.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);
        return connection;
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

    private static IReadOnlyList<GatewayFrameEntry> Frames(FakeDiscord discord) => discord.GatewayServer.Frames.Snapshot();

    private static List<GatewayFrameEntry> On(FakeDiscord discord, int connection) =>
        [.. Frames(discord).Where(f => f.ConnectionNumber == connection)];
}
