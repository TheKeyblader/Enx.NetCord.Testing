using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCord.Gateway;
using NetCord.Hosting.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>
/// M5-01: the start of the host waits for the bot and fails with the reason; its stop, and the end of the fake, never block (ADR 0010, § 2). A
/// regression would block, hence the timeouts, which cancel the token of the test. No row of <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class HostLifetimeTests
{
    private const int GuardMilliseconds = 30_000;

    // ----- Start ----------------------------------------------------------------------------

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_PrivilegedIntentNotEnabled_FailsWithTheCloseCode(bool sharded)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers });
        var builder = HostingTestSupport.CreateBuilder();
        if (sharded)
        {
            builder.Services.AddDiscordShardedGateway(options => options.Intents = GatewayIntents.MessageContent);
        }
        else
        {
            builder.Services.AddDiscordGateway(options => options.Intents = GatewayIntents.MessageContent);
        }

        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(ct));

        Assert.Contains("4014 Disallowed intent(s)", error.Message, StringComparison.Ordinal);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task StartAsync_CanceledWhileTheBotIsNotReady_SaysWhatWasNotIdle()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var release = new ManualResetEventSlim();
        var signal = new StartedSignal();
        using var host = BuildBlockedHost(discord, release, signal);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var start = host.StartAsync(canceled.Token);
            await Task.WhenAny(signal.Started, start);
            Assert.False(start.IsCompleted); // every service has started; only the wait for the bot is left, which its handler holds

            await canceled.CancelAsync();

            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
            Assert.StartsWith(
                "FlushAsync was canceled before the Gateway became idle. Not idle: ",
                error.Message,
                StringComparison.Ordinal
            );
        }
        finally
        {
            release.Set();
        }
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task StartAsync_StartupTimeout_BoundsAHostStartedWithoutToken()
    {
        // The bound of a host the test does not start itself. The bot can never be ready: the test does not depend on when the timer fires.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var release = new ManualResetEventSlim();
        using var host = BuildBlockedHost(discord, release, new StartedSignal(), TimeSpan.FromMilliseconds(1));
        try
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                host.StartAsync(CancellationToken.None).WaitAsync(ct)
            );
            Assert.False(ct.IsCancellationRequested, error.Message);
        }
        finally
        {
            release.Set();
        }
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_AutoStartStopDisabled_LeavesTheClientToTheTest(bool sharded)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var builder = HostingTestSupport.CreateBuilder();
        if (sharded)
        {
            builder.Services.AddDiscordShardedGateway(options => options.AutoStartStop = false);
        }
        else
        {
            builder.Services.AddDiscordGateway(options => options.AutoStartStop = false);
        }

        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();
        await host.StartAsync(ct);
        Assert.Empty(discord.Recorded.GatewayFrames);

        if (sharded)
        {
            var client = host.Services.GetRequiredService<ShardedGatewayClient>();
            await client.StartAsync(cancellationToken: ct);
            await discord.Gateway.WaitForReadyAsync(client, ct);
        }
        else
        {
            var client = host.Services.GetRequiredService<GatewayClient>();
            await client.StartAsync(cancellationToken: ct);
            await discord.Gateway.WaitForReadyAsync(client, ct);
        }

        await host.StopAsync(ct);
    }

    // ----- Stop -----------------------------------------------------------------------------

    [Fact(Timeout = GuardMilliseconds)]
    public async Task StopAsync_ConnectedBot_ClosesItsSessionAndLeavesTheFakeUsable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var first = BuildHost(discord);
        await first.StartAsync(ct);

        await first.StopAsync(ct);
        await discord.Gateway.FlushAsync(ct);

        Assert.Equal(WebSocketStatus.Disconnected, first.Services.GetRequiredService<GatewayClient>().Status);
        Assert.Contains(discord.Recorded.GatewayFrames, frame => frame is { Direction: GatewayFrameDirection.FromClient, CloseCode: 1000 });

        // Another host may take over, on the state the first one left.
        var guild = discord.Seed.Guild("Later");
        using var second = BuildHost(discord);
        await second.StartAsync(ct);
        Assert.Equal([guild.Id], second.Services.GetRequiredService<GatewayClient>().Cache.Guilds.Keys);
    }

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopAsync_Twice_FailsAsInProduction(bool sharded)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var host = BuildHost(discord, sharded);
        await host.StartAsync(ct);
        await host.StopAsync(ct);

        // NetCord refuses to close a client that is not connected; the fake adds nothing.
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.StopAsync(ct));
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task Dispose_HostNotStopped_LeavesTheBarrierUsable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var host = BuildHost(discord);
        await host.StartAsync(ct);

        host.Dispose();
        discord.Seed.Guild("Later");

        await discord.Gateway.FlushAsync(ct);
    }

    // ----- End of the fake ------------------------------------------------------------------

    [Theory(Timeout = GuardMilliseconds)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposeAsync_FakeBeforeTheHost_DoesNotBlockTheHost(bool sharded)
    {
        var ct = TestContext.Current.CancellationToken;
        var discord = FakeDiscord.Create();
        using var host = BuildHost(discord, sharded);
        await host.StartAsync(ct);

        await discord.DisposeAsync();

        await host.StopAsync(ct);
    }

    [Fact(Timeout = GuardMilliseconds)]
    public async Task StartAsync_FakeAlreadyClosed_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var discord = FakeDiscord.Create();
        using var host = BuildHost(discord);
        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.StartAsync(ct));
    }

    // ----- Support --------------------------------------------------------------------------

    private static IHost BuildHost(FakeDiscord discord, bool sharded = false)
    {
        var builder = HostingTestSupport.CreateBuilder();
        _ = sharded ? builder.Services.AddDiscordShardedGateway() : builder.Services.AddDiscordGateway();
        builder.Services.AddFakeDiscord(discord);
        return builder.Build();
    }

    /// <summary>A bot whose Ready handler blocks the read loop of NetCord until the signal: the Gateway is not idle meanwhile.</summary>
    private static IHost BuildBlockedHost(FakeDiscord discord, ManualResetEventSlim release, StartedSignal signal, TimeSpan? timeout = null)
    {
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddSingleton<IHostedService>(signal);
        builder.Services.AddDiscordGateway();
        builder.Services.AddGatewayHandler(GatewayEvent.Ready, () => release.Wait(CancellationToken.None));
        builder.Services.AddFakeDiscord(discord);
        if (timeout is { } bound)
        {
            builder.Services.Configure<HostOptions>(options => options.StartupTimeout = bound);
        }

        return builder.Build();
    }
}
