using System.Collections.Concurrent;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>M3-01: the real NetCord <see cref="ShardedGatewayClient"/> against the fake; <c>READY.guilds</c> filtered by shard (ADR 0009, § 6).</summary>
public sealed class ShardedGatewayClientTests
{
    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact, Parity("READY"), Parity("shard-routing")]
    public async Task StartAsync_TwoShards_EachReadyListsOnlyTheGuildsOfItsShard()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Even", id: EvenGuildId);
        discord.Seed.Guild("Odd", id: OddGuildId);
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var readies = new ConcurrentDictionary<int, ReadyEventArgs>();
        sharded.Ready += (shard, args) =>
        {
            readies[shard.Shard!.Value.Id] = args;
            return default;
        };

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        Assert.Equal(2, sharded.Count);
        Assert.Equal([EvenGuildId], readies[0].GuildIds);
        Assert.Equal([OddGuildId], readies[1].GuildIds);
        Assert.Equal(0, readies[0].Shard!.Value.Id);
        Assert.Equal(2, readies[0].Shard!.Value.Count);
        Assert.Equal(1, readies[1].Shard!.Value.Id);
        Assert.NotEqual(sharded[0].SessionId, sharded[1].SessionId);
    }

    [Fact, Parity("READY")]
    public async Task StartAsync_NoConfiguration_StartsOneShardWithoutAskingGatewayBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var sharded = discord.CreateShardedGatewayClient();

        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var shard = Assert.Single(sharded);
        Assert.Equal(WebSocketStatus.Ready, shard.Status);
        Assert.Equal(new Shard(0, 1).Count, shard.Shard!.Value.Count);
        discord.Recorded.ShouldNotHaveRequested("GET /gateway/bot");
    }

    [Fact]
    public async Task WaitForReadyAsync_ShardedClientNotStarted_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));
    }

    [Fact]
    public async Task WaitForReadyAsync_ShardedClientOfAnotherFake_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        await using var other = FakeDiscord.Create();
        using var sharded = other.CreateShardedGatewayClient();

        await Assert.ThrowsAsync<ArgumentException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));
    }

    [Fact, Parity("privileged-4014")]
    public async Task WaitForReadyAsync_ShardRefused_ListsTheCloseCode()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = default });
        using var sharded = discord.CreateShardedGatewayClient(new()
        {
            TotalShardCount = 2,
            IntentsFactory = shard => shard.Id == 1 ? GatewayIntents.Guilds | GatewayIntents.GuildPresences : GatewayIntents.Guilds,
        });

        await sharded.StartAsync(cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Gateway.WaitForReadyAsync(sharded, Ct));

        Assert.Contains("Shard 1 is not ready", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Shard 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("4014", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateShardedGatewayClient_AfterDispose_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.CreateShardedGatewayClient());
    }
}
