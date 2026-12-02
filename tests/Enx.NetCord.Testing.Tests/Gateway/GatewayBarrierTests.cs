using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>M3-01: <c>FlushAsync</c> (ADR 0009, § 7), its diagnostics and its guards. No row of <c>docs/parity</c>: no <c>[Parity]</c>.</summary>
public sealed class GatewayBarrierTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FlushAsync_WithoutConnection_CompletesAtOnce()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test").TextChannel("general");

        var flush = discord.Gateway.FlushAsync(Ct);

        Assert.True(flush.IsCompletedSuccessfully);
        await flush;
    }

    [Fact]
    public async Task FlushAsync_Canceled_ListsWhatIsNotIdle()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord); // Hello is never read
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var flush = discord.Gateway.FlushAsync(cancellation.Token);
        Assert.False(flush.IsCompleted);
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => flush);

        Assert.Contains($"connection #", error.Message, StringComparison.Ordinal);
        Assert.Contains("1 frame(s) not read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FlushAsync_AlreadyCanceledTokenAndBusyGateway_ThrowsOperationCanceledException()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discord.Gateway.FlushAsync(new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task FlushAsync_HandshakeInProgress_WaitsForTheIdentify()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        var pendingRead = connection.ReceiveAsync(new byte[8192], Ct).AsTask(); // the client is back, but not identified
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var flush = discord.Gateway.FlushAsync(cancellation.Token);
        await cancellation.CancelAsync();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => flush);

        Assert.Contains("handshake in progress", error.Message, StringComparison.Ordinal);
        connection.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => pendingRead);
    }

    [Fact]
    public async Task FlushAsync_PendingWhenTheFakeIsDisposed_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        var flush = discord.Gateway.FlushAsync(Ct);

        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => flush);
    }

    [Fact]
    public async Task FlushAsync_AfterTheFakeIsDisposed_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => discord.Gateway.FlushAsync(Ct));
    }

    [Fact]
    public async Task FlushAsync_MoreThan10000ChangesCommittedMeanwhile_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord); // subscribes the Gateway; Hello and READY stay unread
        var flush = discord.Gateway.FlushAsync(Ct);

        for (var i = 0; i <= 10_000; i++)
        {
            discord.Seed.User($"user{i}");
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => flush.WaitAsync(Ct));
        Assert.Contains("does not settle", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FlushAsync_ClientReadsEverything_Completes()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        var flush = discord.Gateway.FlushAsync(Ct);

        using var hello = await GatewayTestSupport.ReceiveAsync(connection);
        using var ready = await GatewayTestSupport.ReceiveAsync(connection);
        Assert.False(flush.IsCompleted);
        var next = connection.ReceiveAsync(new byte[64], Ct).AsTask(); // back to wait: idle

        await flush.WaitAsync(Ct);
        connection.Dispose();
        await Assert.ThrowsAnyAsync<Exception>(() => next);
    }
}
