using Enx.NetCord.Testing.Gateway;
using NetCord.Gateway;
using NetCord.Gateway.ReconnectStrategies;
using NetCord.Gateway.WebSockets;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-05B: the barrier when a client stops while NetCord handles a disconnection (condition 5, ADR 0009, § 7), and what must not change: a
/// reconnection that is coming is still awaited. A regression blocks <c>FlushAsync</c>, hence the timeout, which cancels the token of the test. No row of
/// <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class GatewayReconnectBarrierTests
{
    private const int GuardMilliseconds = 30_000;
    private const string FirstSession = "00000000000000000000000000000001";

    // ----- A client that stops --------------------------------------------------------------

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect", "Disconnect", false)]
    [InlineData("Disconnect", "Disconnect", true)]
    [InlineData("Disconnect", "Connecting", false)]
    [InlineData("Disconnect", "Connecting", true)]
    [InlineData("RequestReconnect", "Close", false)]
    [InlineData("RequestReconnect", "Close", true)]
    [InlineData("RequestReconnect", "Connecting", false)]
    [InlineData("RequestReconnect", "Connecting", true)]
    public async Task FlushAsync_ClientStoppedInAHandlerOfTheDisconnection_Completes(string command, string handler, bool abort)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var stopped = 0;
        On(client, handler, async () =>
        {
            if (Interlocked.Increment(ref stopped) > 1)
            {
                return; // aborting or closing raises Close again
            }

            if (abort)
            {
                client.Abort();
            }
            else
            {
                await client.CloseAsync(cancellationToken: ct);
            }
        });

        Run(discord, command);
        await discord.Gateway.FlushAsync(ct);

        Assert.NotEqual(0, Volatile.Read(ref stopped));
        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
        Assert.DoesNotContain(discord.GatewayServer.Frames.Snapshot(), f => f.ConnectionNumber > 1); // NetCord gave up
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(client, ct));
        Assert.Contains("status Disconnected", error.Message, StringComparison.Ordinal);
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect", "Disconnect")]
    [InlineData("RequestReconnect", "Close")]
    public async Task FlushAsync_ClientClosedInAHandler_CanBeStartedAgain(string command, string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var stopped = 0;
        On(client, handler, async () =>
        {
            if (Interlocked.Increment(ref stopped) == 1)
            {
                await client.CloseAsync(cancellationToken: ct);
            }
        });
        Run(discord, command);
        await discord.Gateway.FlushAsync(ct);

        await client.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);
        Run(discord, command); // the handler does nothing any more: an ordinary reconnection
        await discord.Gateway.WaitForReadyAsync(client, ct);

        Assert.Equal(2, Volatile.Read(ref stopped));
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect", "Disconnect")]
    [InlineData("RequestReconnect", "Close")]
    public async Task FlushAsync_ClientDisposedInAHandler_CompletesAfterTheReconnectionNetCordStillMakes(string command, string handler)
    {
        // Disposing without closing does not cancel the token of NetCord's reconnection: it connects again and resumes. The barrier waits for it.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var client = await StartAsync(discord);
        On(client, handler, () =>
        {
            client.Dispose();
            return default;
        });

        Run(discord, command);
        await discord.Gateway.FlushAsync(ct);

        Assert.Equal(WebSocketStatus.Disconnected, client.Status);
        Assert.True(discord.GatewayServer.IsSessionReady(FirstSession));
        Assert.Single(discord.GatewayServer.Frames.Snapshot(), f => f.EventName == "RESUMED");
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect", "Disconnect")]
    [InlineData("RequestReconnect", "Close")]
    public async Task FlushAsync_OneShardClosedInItsHandler_CompletesWithTheOthersReconnected(string command, string handler)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 3 });
        await sharded.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(sharded, ct);
        var sessions = sharded.Select(shard => shard.SessionId).ToList();
        var stopped = 0;
        On(sharded[1], handler, async () =>
        {
            if (Interlocked.Increment(ref stopped) == 1)
            {
                await sharded[1].CloseAsync(cancellationToken: ct);
            }
        });

        Run(discord, command); // every shard
        await discord.Gateway.FlushAsync(ct);

        Assert.Equal([WebSocketStatus.Ready, WebSocketStatus.Disconnected, WebSocketStatus.Ready], sharded.Select(shard => shard.Status));
        await discord.Gateway.WaitForReadyAsync(sharded[0], ct);
        await discord.Gateway.WaitForReadyAsync(sharded[2], ct);
        Assert.Equal(sessions, sharded.Select(shard => shard.SessionId));
        Assert.Equal(2, discord.GatewayServer.Frames.Snapshot().Count(f => f.EventName == "RESUMED"));
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect")]
    [InlineData("InvalidSequence")]
    [InlineData("RequestReconnect")]
    public async Task FlushAsync_ClientClosedRightAfterACommand_Completes(string command)
    {
        // Without barrier in between: the close meets NetCord anywhere in its reconnection, also after a refused RESUME (4007 ends the session).
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        for (var i = 0; i < 100; i++)
        {
            using var client = await StartAsync(discord);
            Run(discord, command, client);

            await client.CloseAsync(cancellationToken: ct);
            await discord.Gateway.FlushAsync(ct);

            Assert.Equal(WebSocketStatus.Disconnected, client.Status);
        }
    }

    // ----- A client that reconnects ---------------------------------------------------------

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect")]
    [InlineData("InvalidSequence")]
    [InlineData("RequestReconnect")]
    public async Task FlushAsync_ReconnectionsInARow_WaitsForEachOne(string command)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        for (var i = 0; i < 100; i++)
        {
            Run(discord, command, client);
            await discord.Gateway.FlushAsync(ct);

            Assert.Equal(WebSocketStatus.Ready, client.Status);
            Assert.True(discord.GatewayServer.IsSessionReady(client.SessionId));
        }
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData("Disconnect", "Disconnect")]
    [InlineData("Disconnect", "RequestReconnect")]
    [InlineData("RequestReconnect", "Disconnect")]
    [InlineData("RequestReconnect", "RequestReconnect")]
    public async Task FlushAsync_SecondCommandInTheResumeHandler_WaitsForBothReconnections(string first, string second)
    {
        // The second disconnection begins while NetCord may still be finishing the first reconnection.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var resumed = 0;
        client.Resume += () =>
        {
            if (Interlocked.Increment(ref resumed) == 1)
            {
                Run(discord, second, client);
            }

            return default;
        };

        Run(discord, first, client);
        await discord.Gateway.WaitForReadyAsync(client, ct);

        Assert.Equal(2, Volatile.Read(ref resumed));
        Assert.Equal(FirstSession, client.SessionId);
    }

    // ----- The strategy, step by step -------------------------------------------------------

    [Fact(Timeout = GuardMilliseconds)]
    public async Task EndReconnect_NoConnectionOpened_ForgetsTheReconnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        using var first = await IdentifyAsync(discord, provider);
        var attempt = await DropAsync(discord, provider, first);
        var flush = discord.Gateway.FlushAsync(ct);
        Assert.False(flush.IsCompleted);

        attempt.Dispose();

        await flush.WaitAsync(ct);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task EndReconnect_AnotherDisconnectionMeanwhile_KeepsTheNewReconnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        using var first = await IdentifyAsync(discord, provider);
        using var firstAttempt = await DropAsync(discord, provider, first);
        using var second = await OpenAsync(provider);
        await GatewayTestSupport.ResumeAsync(second, discord, FirstSession, 1); // bound: the first reconnection is done
        using var secondAttempt = await DropAsync(discord, provider, second);

        firstAttempt.Dispose();

        Assert.Contains(
            "reconnection expected after the close 4000 Unknown error on connection #2",
            await BusyAsync(discord),
            StringComparison.Ordinal
        );
        secondAttempt.Dispose();
        Assert.True(discord.Gateway.FlushAsync(ct).IsCompletedSuccessfully);
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndReconnect_ConnectionOpenedButNotBound_IsStillAwaitedUntilTheClientLeavesIt(bool abort)
    {
        // NetCord sent RESUME, was refused, and has not identified yet when it stops enumerating.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var provider = discord.GatewayServer.CreateProvider();
        using var first = await IdentifyAsync(discord, provider);
        var attempt = await DropAsync(discord, provider, first);
        using var second = await OpenAsync(provider);
        await GatewayTestSupport.ResumeAsync(second, discord, "unknown", 1);

        attempt.Dispose();
        Assert.Contains("reconnection expected after the close 4000", await BusyAsync(discord), StringComparison.Ordinal);

        if (abort)
        {
            second.Abort();
        }
        else
        {
            second.Dispose();
        }

        Assert.True(discord.Gateway.FlushAsync(ct).IsCompletedSuccessfully);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task FlushAsync_StrategyOfTheCaller_KeepsWaitingForAClientClosedInItsHandler()
    {
        // The documented limit: the fake does not see a strategy of the caller give up. It would block; an already canceled token tells why.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { ReconnectStrategy = new CallerStrategy() });
        await client.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Disconnect += async _ =>
        {
            await client.CloseAsync(cancellationToken: ct);
            closed.TrySetResult();
        };

        Run(discord, "Disconnect");
        await closed.Task.WaitAsync(ct);

        Assert.Contains("reconnection expected after the close 4000", await BusyAsync(discord), StringComparison.Ordinal);
    }

    // ----- Support --------------------------------------------------------------------------

    private static void Run(FakeDiscord discord, string command, GatewayClient? client = null)
    {
        switch (command)
        {
            case "Disconnect":
                discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
                break;
            case "InvalidSequence":
                discord.Gateway.Disconnect(DiscordGatewayCloseCode.InvalidSequence, client);
                break;
            case "RequestReconnect":
                discord.Gateway.RequestReconnect(client);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(command), command, null);
        }
    }

    private static void On(GatewayClient client, string handler, Func<ValueTask> action)
    {
        switch (handler)
        {
            case "Disconnect":
                client.Disconnect += _ => action();
                break;
            case "Close":
                client.Close += action;
                break;
            case "Connecting":
                client.Connecting += action;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(handler), handler, null);
        }
    }

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord)
    {
        var ct = TestContext.Current.CancellationToken;
        var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);
        return client;
    }

    private static async Task<IWebSocketConnection> OpenAsync(FakeWebSocketConnectionProvider provider)
    {
        var connection = provider.CreateConnection();
        await connection.OpenAsync(GatewayTestSupport.DefaultUri, TestContext.Current.CancellationToken);
        return connection;
    }

    private static async Task<IWebSocketConnection> IdentifyAsync(FakeDiscord discord, FakeWebSocketConnectionProvider provider)
    {
        var connection = await OpenAsync(provider);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        return connection;
    }

    /// <summary>Closes a connection with 4000, then does what NetCord does: reads the close, releases the connection, starts enumerating the delays.</summary>
    private static async Task<IEnumerator<TimeSpan>> DropAsync(
        FakeDiscord discord,
        FakeWebSocketConnectionProvider provider,
        IWebSocketConnection connection
    )
    {
        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError);
        Assert.Equal(4000, await GatewayTestSupport.ReceiveCloseAsync(connection));
        connection.Dispose();
        var attempt = new ImmediateReconnectStrategy(provider).GetDelays().GetEnumerator();
        Assert.True(attempt.MoveNext());
        return attempt;
    }

    /// <summary>Gets what keeps the Gateway busy.</summary>
    private static async Task<string> BusyAsync(FakeDiscord discord) =>
        (
            await Assert.ThrowsAsync<OperationCanceledException>(() => discord.Gateway.FlushAsync(new CancellationToken(canceled: true)))
        ).Message;

    private sealed class CallerStrategy : IReconnectStrategy
    {
        public IEnumerable<TimeSpan> GetDelays() => [TimeSpan.Zero];
    }
}
