using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>M3-01: connection, HELLO, IDENTIFY and READY with the real NetCord <see cref="GatewayClient"/> (ADR 0009, § 1, § 2, § 7).</summary>
public sealed class GatewayHandshakeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("op 2"), Parity("op 0"), Parity("READY"), Parity("IDENTIFY"), Parity("ready-guild-create")]
    public async Task StartAsync_DefaultConfiguration_ReachesReadyWithTheBotAndItsGuilds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false);
        using var client = discord.CreateGatewayClient();
        ReadyEventArgs? ready = null;
        client.Ready += args =>
        {
            ready = args;
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(WebSocketStatus.Ready, client.Status);
        Assert.NotNull(ready);
        Assert.Equal(discord.ApplicationId, ready.User.Id);
        Assert.True(ready.User.IsBot);
        Assert.Equal(discord.ApplicationId, ready.ApplicationId);
        Assert.Equal([guild.Id], ready.GuildIds);
        Assert.DoesNotContain(hidden.Id, ready.GuildIds);
        Assert.Equal(ApiVersion.V10, ready.Version);
        Assert.Null(ready.Shard);
        Assert.Equal("wss://fake.discord.test", ready.ResumeGatewayUrl);
        Assert.Equal(ready.SessionId, client.SessionId);
        Assert.Equal(2, client.SequenceNumber); // READY (1), then the GUILD_CREATE of the one guild (2)
        Assert.Equal(discord.ApplicationId, client.Cache.User?.Id);
    }

    [Fact, Parity("READY")]
    public async Task StartAsync_SessionIds_AreTheOrderOfTheSessionInTheFake()
    {
        // Two fakes created in any order produce the same identifiers (ADR 0009, § 2).
        await using var second = FakeDiscord.Create();
        await using var first = FakeDiscord.Create();
        using var a = first.CreateGatewayClient();
        using var b = first.CreateGatewayClient();
        using var c = second.CreateGatewayClient();

        await a.StartAsync(cancellationToken: Ct);
        await b.StartAsync(cancellationToken: Ct);
        await c.StartAsync(cancellationToken: Ct);
        await first.Gateway.WaitForReadyAsync(a, Ct);
        await first.Gateway.WaitForReadyAsync(b, Ct);
        await second.Gateway.WaitForReadyAsync(c, Ct);

        Assert.Equal("00000000000000000000000000000001", a.SessionId);
        Assert.Equal("00000000000000000000000000000002", b.SessionId);
        Assert.Equal("00000000000000000000000000000001", c.SessionId);
    }

    [Fact, Parity("op 10"), Parity("HELLO")]
    public async Task StartAsync_Hello_AnnouncesTheConfiguredHeartbeatInterval()
    {
        await using var discord = FakeDiscord.Create(new() { GatewayHeartbeatInterval = TimeSpan.FromSeconds(45) });
        using var client = discord.CreateGatewayClient();
        var hello = 0;
        client.Connect += () =>
        {
            Interlocked.Increment(ref hello);
            return default;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        // NetCord does not expose the interval; the frame itself is checked by FakeWebSocketConnectionTests.
        Assert.Equal(1, Volatile.Read(ref hello));
    }

    [Fact, Parity("op 1"), Parity("op 11"), Parity("HEARTBEAT")]
    public async Task Heartbeat_SentByTheClient_IsAcknowledged()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var acknowledgements = 0;

        // LatencyUpdate is raised at READY too: subscribe after it, to count only the acknowledgement of a heartbeat.
        client.LatencyUpdate += _ =>
        {
            Interlocked.Increment(ref acknowledgements);
            return default;
        };
        await client.SendMessageAsync("""{"op":1,"d":1}"""u8.ToArray(), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(1, Volatile.Read(ref acknowledgements));
        Assert.Equal(TimeSpan.Zero, client.Latency); // read on the fake's frozen clock
    }

    [Fact, Parity("op 1"), Parity("op 11")]
    public async Task Heartbeat_ShortIntervalWithTheRealTimer_IsAcknowledged()
    {
        // The only test that involves real time: NetCord's heartbeat runs on a PeriodicTimer (ADR 0009, § 4). It waits for a
        // signal, never sleeps.
        await using var discord = FakeDiscord.Create(new() { GatewayHeartbeatInterval = TimeSpan.FromMilliseconds(5) });
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.LatencyUpdate += _ =>
        {
            acknowledged.TrySetResult();
            return default;
        };

        await acknowledged.Task.WaitAsync(Ct);
    }

    [Fact, Parity("READY")]
    public async Task ReadyHandler_ThatCallsTheFakeRest_HasCompletedWhenTheBarrierReturns()
    {
        // Invariant of the REST pipeline (ADR 0009, § 7): a call to the fake completes without suspending, so a handler that
        // only awaits the fake has completed when the barrier returns.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient();
        var completed = false;
        client.Ready += async _ =>
        {
            var message = await client.Rest.SendMessageAsync(general.Id, new MessageProperties { Content = "first" });
            await client.Rest.ModifyMessageAsync(general.Id, message.Id, m => m.Content = "second");
            completed = true;
        };

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.True(completed);
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
        discord.Recorded.ShouldHaveRequestedOnce($"PATCH /channels/{general.Id}/messages/{{message_id}}");
    }

    [Fact]
    public async Task WaitForReadyAsync_ClientOfAnotherFake_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        await using var other = FakeDiscord.Create();
        using var client = other.CreateGatewayClient();

        await Assert.ThrowsAsync<ArgumentException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));
    }

    [Fact]
    public async Task WaitForReadyAsync_ClientNotStarted_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, Ct));

        Assert.Contains("not ready", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispose_ConnectedClientWithoutCloseAsync_NeitherReconnectsNorBlocksTheBarrier()
    {
        // A guard on NetCord 670c3a8, not a contract (ADR 0009, § 1 and § 9): if NetCord starts reconnecting after Dispose,
        // the barrier below waits for that reconnection and the test fails.
        await using var discord = FakeDiscord.Create();
        var client = discord.CreateGatewayClient();
        var connecting = 0;
        client.Connecting += () =>
        {
            Interlocked.Increment(ref connecting);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        client.Dispose();
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(1, Volatile.Read(ref connecting));
    }

    [Fact]
    public async Task CloseAsync_NormalClosure_LeavesNothingToWaitFor()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.CloseAsync(cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
    }

    [Fact]
    public async Task DisposeAsync_FakeWithAConnectedClient_CutsTheConnectionAndRefusesTheReconnection()
    {
        var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient();
        var disconnected = new TaskCompletionSource<DisconnectEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnect += args =>
        {
            disconnected.TrySetResult(args);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await discord.DisposeAsync();
        var args = await disconnected.Task.WaitAsync(Ct);

        Assert.Null(args.CloseStatus);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => discord.Gateway.FlushAsync(Ct));
    }
}
