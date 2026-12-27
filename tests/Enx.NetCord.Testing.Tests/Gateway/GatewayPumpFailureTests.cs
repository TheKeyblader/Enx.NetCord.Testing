using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Rest;
using NetCord.Gateway;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-01: a failure of the fact pump is kept and rethrown by the barriers instead of being swallowed by the background task.
/// The failure is injected through the internal translation seam of <see cref="FakeGatewayServer"/>. No row of <c>docs/parity</c>.
/// </summary>
public sealed class GatewayPumpFailureTests
{
    // Read by the pump's thread, written by the test's: a volatile flag (xUnit creates one instance per test).
    private volatile bool _failNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FlushAsync_TranslationThrows_FailsWithTheCauseAndKeepsFailing()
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
            await GatewayTestSupport.IdentifyAsync(connection, discord); // subscribes; Hello and READY stay unread

            discord.Seed.User("alice"); // the next fact makes the translation throw

            var first = await Assert.ThrowsAsync<InvalidOperationException>(() => server.FlushAsync(Ct));
            var second = await Assert.ThrowsAsync<InvalidOperationException>(() => server.FlushAsync(Ct));

            Assert.IsType<FormatException>(first.InnerException);
            Assert.Same(first.InnerException, second.InnerException);
        }
        finally
        {
            server.Close();
        }
    }

    [Fact]
    public async Task FlushAsync_PendingWhenTheBackgroundPumpFails_FailsWithTheCause()
    {
        await using var discord = FakeDiscord.Create();
        var server = new FakeGatewayServer(
            discord.State,
            discord.Token.RawToken,
            discord.ApplicationId,
            RestPipelineContext.DefaultHostname,
            TimeSpan.FromSeconds(45),
            GatewayIntents.MessageContent,
            translate: _ => _failNow ? throw new FormatException("translation bug") : []
        );
        try
        {
            using var connection = server.CreateProvider().CreateConnection();
            await connection.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
            await GatewayTestSupport.IdentifyAsync(connection, discord);
            var flush = server.FlushAsync(Ct); // pending: Hello and READY are unread

            _failNow = true;
            discord.Seed.User("alice"); // read by the background pump (or a later barrier)

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => flush.WaitAsync(Ct));
            Assert.IsType<FormatException>(error.InnerException);
        }
        finally
        {
            server.Close();
        }
    }

    [Fact]
    public async Task FlushAsync_TokenAlreadyCanceledAndGatewayBusy_KeepsTheDiagnostic()
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            discord.Gateway.FlushAsync(new CancellationToken(canceled: true))
        );

        Assert.Contains("1 frame(s) not read", error.Message, StringComparison.Ordinal);
    }
}
