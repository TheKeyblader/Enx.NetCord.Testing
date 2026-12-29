using Enx.NetCord.Testing.Gateway;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M5-01A: a gateway client the test (or a host) builds from <see cref="FakeDiscord.Token"/> and a public configuration behaves like one the fake
/// created (ADR 0010, § 1 and § 2). A regression of the barrier blocks <c>FlushAsync</c>, hence the timeout of two tests, which cancels their token.
/// No row of <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class ClientBuiltByTheCallerTests
{
    private const int GuardMilliseconds = 30_000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Like a client of the fake --------------------------------------------------------

    [Fact]
    public async Task GatewayClient_FromTheConfigurationAndToken_ConnectsReconnectsAndIsAcceptedByEveryCommand()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = new GatewayClient(discord.Token, discord.CreateGatewayClientConfiguration());

        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Equal([guild.Id], client.Cache.Guilds.Keys);
        var session = client.SessionId;

        // REST through the same client: this fake's state and journal.
        Assert.Equal(discord.ApplicationId, (await client.Rest.GetCurrentUserAsync(cancellationToken: Ct)).Id);
        discord.Recorded.ShouldHaveRequestedOnce("GET /users/@me");

        // Reconnected without delay, and what was missed is replayed.
        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        var missed = guild.TextChannel("missed");
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Contains(missed.Id, client.Cache.Guilds[guild.Id].Channels.Keys);

        discord.Gateway.RequestReconnect(client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.Equal(session, client.SessionId);

        discord.Gateway.InvalidateSession(client: client);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        Assert.NotEqual(session, client.SessionId);
    }

    [Fact]
    public async Task ShardedGatewayClient_FromTheConfigurationAndToken_ConnectsEveryShardAndReconnectsOne()
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = new ShardedGatewayClient(
            discord.Token,
            discord.CreateShardedGatewayClientConfiguration(new() { TotalShardCount = 3 })
        );

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);
        Assert.Equal(3, sharded.Count);
        var sessions = sharded.Select(shard => shard.SessionId).ToList();

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.InvalidSequence, sharded[1]); // ends the session: a new one
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Assert.Equal([true, false, true], sharded.Select((shard, i) => shard.SessionId == sessions[i]));
        discord.Recorded.ShouldNotHaveRequested("GET /gateway/bot");
    }

    [Fact]
    public async Task CreateConfigurations_SettingsOfTheBot_AreKeptAndTheArgumentIsNotModified()
    {
        await using var discord = FakeDiscord.Create();
        var single = new GatewayClientConfiguration { Intents = GatewayIntents.Guilds, Hostname = "gateway.discord.gg" };
        var sharded = new ShardedGatewayClientConfiguration { TotalShardCount = 2, Hostname = "gateway.discord.gg" };

        var wiredSingle = discord.CreateGatewayClientConfiguration(single);
        var wiredSharded = discord.CreateShardedGatewayClientConfiguration(sharded);

        Assert.Equal(GatewayIntents.Guilds, wiredSingle.Intents);
        Assert.Equal((2, 2), (wiredSharded.TotalShardCount, wiredSharded.MaxConcurrency));
        Assert.Equal(("fake.discord.test", "fake.discord.test"), (wiredSingle.Hostname, wiredSharded.Hostname));
        Assert.Equal(("gateway.discord.gg", "gateway.discord.gg"), (single.Hostname, sharded.Hostname));
        Assert.Null(single.WebSocketConnectionProvider);
        Assert.Null(sharded.WebSocketConnectionProviderFactory);
    }

    // ----- A configuration of the fake given back to it -------------------------------------

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlushAsync_ClientOfAConfigurationWiredTwice_SeesItStopInItsHandler(bool sharded)
    {
        // The strategy of the first configuration reports to a provider nobody uses: kept, it would leave the barrier waiting (M3-05B).
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var single = discord.CreateGatewayClient(discord.CreateGatewayClientConfiguration());
        using var shards = discord.CreateShardedGatewayClient(discord.CreateShardedGatewayClientConfiguration());
        GatewayClient client;
        if (sharded)
        {
            await shards.StartAsync(cancellationToken: ct);
            client = shards[0];
        }
        else
        {
            await single.StartAsync(cancellationToken: ct);
            client = single;
        }

        await discord.Gateway.WaitForReadyAsync(client, ct);
        client.Disconnect += async _ => await client.CloseAsync(cancellationToken: ct);

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        await discord.Gateway.FlushAsync(ct);

        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
    }

    [Fact]
    public async Task CreateConfigurations_WiredTwice_MakeANewLatencyTimer()
    {
        await using var discord = FakeDiscord.Create();
        var single = discord.CreateGatewayClientConfiguration();
        var timer = new TimeProviderLatencyTimer(TimeProvider.System);
        var sharded = new ShardedGatewayClientConfiguration { LatencyTimerFactory = _ => timer };

        var singleAgain = discord.CreateGatewayClientConfiguration(single);
        var shardedAgain = discord.CreateShardedGatewayClientConfiguration(sharded);

        Assert.NotSame(single.LatencyTimer, singleAgain.LatencyTimer);
        Assert.IsType<TimeProviderLatencyTimer>(singleAgain.LatencyTimer);
        var ofTheShard = shardedAgain.LatencyTimerFactory!(new Shard(0, 1));
        Assert.NotSame(timer, ofTheShard); // a factory of the fake makes one per call: a fixed instance shows it is not kept
        Assert.IsType<TimeProviderLatencyTimer>(ofTheShard);
    }

    // ----- Configurations no client uses ----------------------------------------------------

    [Fact(Timeout = GuardMilliseconds)]
    public async Task FlushAsync_ConfigurationsNeverUsed_NeitherHoldTheBarrierNorAppearInItsDiagnostic()
    {
        // A host may build its options more than once (IOptionsMonitor): each time leaves a provider without client.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        CreateUnused(discord);
        Assert.True(discord.Gateway.FlushAsync(ct).IsCompletedSuccessfully);

        using var client = new GatewayClient(discord.Token, discord.CreateGatewayClientConfiguration());
        CreateUnused(discord);
        await client.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);

        // After a disconnection too: the barrier then looks at what the providers expect.
        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        CreateUnused(discord);
        await discord.Gateway.WaitForReadyAsync(client, ct);
        await client.CloseAsync(cancellationToken: ct);

        using var connection = await GatewayTestSupport.OpenAsync(discord); // Hello is never read
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            discord.Gateway.FlushAsync(new CancellationToken(canceled: true))
        );
        Assert.Equal(
            "FlushAsync was canceled before the Gateway became idle. Not idle: connection #3: 1 frame(s) not read.",
            error.Message
        );
    }

    // ----- Foreign tokens and several fakes -------------------------------------------------

    [Fact]
    public async Task Commands_ClientWithAnotherTokenOfTheSameText_AreRefusedThoughItIdentified()
    {
        await using var discord = FakeDiscord.Create();
        using var client = new GatewayClient(new BotToken(discord.Token.RawToken), discord.CreateGatewayClientConfiguration());
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal(WebSocketStatus.Ready, client.Status);

        await AssertRefusedAsync(discord, client);
    }

    [Fact]
    public async Task WaitForReadyAsync_ShardedClientWithAnotherTokenOfTheSameText_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = new ShardedGatewayClient(
            new BotToken(discord.Token.RawToken),
            discord.CreateShardedGatewayClientConfiguration()
        );
        await sharded.StartAsync(cancellationToken: Ct);

        var error = await Assert.ThrowsAsync<ArgumentException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));

        Assert.Equal("client", error.ParamName);
    }

    [Fact]
    public async Task GatewayClients_OfTwoFakes_BelongToTheirOwnFakeOnly()
    {
        // Two default fakes have the same application, hence tokens of the same text: only the instance tells them apart.
        await using var first = FakeDiscord.Create();
        await using var second = FakeDiscord.Create();
        Assert.Equal(first.Token.RawToken, second.Token.RawToken);
        using var ofFirst = new GatewayClient(first.Token, first.CreateGatewayClientConfiguration());
        using var ofSecond = new GatewayClient(second.Token, second.CreateGatewayClientConfiguration());
        await ofFirst.StartAsync(cancellationToken: Ct);
        await ofSecond.StartAsync(cancellationToken: Ct);
        await first.Gateway.WaitForReadyAsync(ofFirst, Ct);
        await second.Gateway.WaitForReadyAsync(ofSecond, Ct);

        var guild = first.Seed.Guild("Only in the first");
        await first.Gateway.FlushAsync(Ct);
        await second.Gateway.FlushAsync(Ct);

        Assert.Equal([guild.Id], ofFirst.Cache.Guilds.Keys);
        Assert.Empty(ofSecond.Cache.Guilds);
        await AssertRefusedAsync(second, ofFirst);
    }

    // ----- End of the fake ------------------------------------------------------------------

    [Fact]
    public async Task DisposeAsync_ClientsBuiltByTheCaller_AreCutAndCannotStartAgain()
    {
        var discord = FakeDiscord.Create();
        using var connected = new GatewayClient(discord.Token, discord.CreateGatewayClientConfiguration());
        using var single = new GatewayClient(discord.Token, discord.CreateGatewayClientConfiguration());
        using var sharded = new ShardedGatewayClient(discord.Token, discord.CreateShardedGatewayClientConfiguration());
        await connected.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(connected, Ct);

        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => single.StartAsync(cancellationToken: Ct).AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => sharded.StartAsync(cancellationToken: Ct).AsTask());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => connected.Rest.GetCurrentUserAsync(cancellationToken: Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => discord.Gateway.WaitForReadyAsync(connected, Ct));
    }

    // ----- Support --------------------------------------------------------------------------

    /// <summary>Makes a provider for a client that never exists, alone and behind the factories of a sharded client.</summary>
    private static void CreateUnused(FakeDiscord discord)
    {
        Assert.NotNull(discord.CreateGatewayClientConfiguration().WebSocketConnectionProvider);
        Assert.NotNull(discord.CreateShardedGatewayClientConfiguration().WebSocketConnectionProviderFactory!(new Shard(0, 1)));
    }

    private static async Task AssertRefusedAsync(FakeDiscord discord, GatewayClient client)
    {
        ArgumentException[] errors =
        [
            await Assert.ThrowsAsync<ArgumentException>(() => discord.Gateway.WaitForReadyAsync(client, Ct)),
            Assert.Throws<ArgumentException>(() => discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client)),
            Assert.Throws<ArgumentException>(() => discord.Gateway.RequestReconnect(client)),
            Assert.Throws<ArgumentException>(() => discord.Gateway.InvalidateSession(client: client)),
        ];
        Assert.All(errors, error => Assert.Equal("client", error.ParamName));
        Assert.All(errors, error => Assert.Contains("not built with the token of this fake", error.Message, StringComparison.Ordinal));
    }
}
