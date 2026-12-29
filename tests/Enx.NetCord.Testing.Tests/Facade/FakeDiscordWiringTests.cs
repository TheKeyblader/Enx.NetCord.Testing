using System.Text;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// M5-01A: what <see cref="FakeDiscord"/> publishes for a client it does not create itself (ADR 0010): token, public key, REST configuration. The
/// gateway configurations are covered by <c>Gateway/ClientBuiltByTheCallerTests</c>.
/// </summary>
public sealed class FakeDiscordWiringTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Token ----------------------------------------------------------------------------

    [Fact]
    public async Task Token_ClientsOfTheFake_CarryTheSameInstance()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var gateway = discord.CreateGatewayClient();
        using var sharded = discord.CreateShardedGatewayClient();

        Assert.Same(discord.Token, discord.Token);
        Assert.Same(discord.Token, rest.Token);
        Assert.Same(discord.Token, gateway.Token);
        Assert.Same(discord.Token, gateway.Rest.Token);
        Assert.Same(discord.Token, sharded.Token);
        Assert.Equal(discord.ApplicationId, discord.Token.Id);
    }

    // ----- Public key -----------------------------------------------------------------------

    [Fact]
    public async Task PublicKey_IsTheOneNetCordVerifiesTheSignaturesOfTheFakeWith()
    {
        await using var discord = FakeDiscord.Create();
        var body = Encoding.UTF8.GetBytes("""{"type":1}""");

        var signature = discord.SigningKey.Sign("1577836800", body);

        Assert.Matches("^[0-9a-f]{64}$", discord.PublicKey);
        Assert.Equal(discord.PublicKey, discord.PublicKey);
        Assert.True(new HttpEventValidator(discord.PublicKey).Validate(signature, "1577836800", body));
    }

    [Fact]
    public async Task PublicKey_FollowsTheApplication()
    {
        await using var first = FakeDiscord.Create(new() { ApplicationId = 42 });
        await using var same = FakeDiscord.Create(new() { ApplicationId = 42 });
        await using var other = FakeDiscord.Create(new() { ApplicationId = 43 });

        Assert.Equal(first.PublicKey, same.PublicKey);
        Assert.NotEqual(first.PublicKey, other.PublicKey);
    }

    // ----- REST configuration ---------------------------------------------------------------

    [Fact]
    public async Task CreateRestClientConfiguration_SettingsOfTheBot_AreKeptAndTheTransportIsReplaced()
    {
        await using var discord = FakeDiscord.Create();
        var properties = new RestRequestProperties();
        using var handler = new RestRequestHandler();
        var caller = new RestClientConfiguration
        {
            Hostname = "discord.com",
            RequestHandler = handler,
            Version = ApiVersion.V9,
            DefaultRequestProperties = properties,
        };

        var wired = discord.CreateRestClientConfiguration(caller);
        var other = discord.CreateRestClientConfiguration(caller);

        Assert.Equal("fake.discord.test", wired.Hostname);
        Assert.Equal(ApiVersion.V9, wired.Version);
        Assert.Same(properties, wired.DefaultRequestProperties);
        Assert.NotNull(wired.RateLimitManager);
        Assert.NotSame(handler, wired.RequestHandler);
        Assert.NotSame(wired.RequestHandler, other.RequestHandler);
        Assert.NotSame(wired.RateLimitManager, other.RateLimitManager);
        Assert.Equal("discord.com", caller.Hostname);
        Assert.Same(handler, caller.RequestHandler);
    }

    [Fact]
    public async Task RestClient_FromTheConfigurationAndToken_SharesTheStateAndTheJournal()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using (var disposed = new RestClient(discord.Token, discord.CreateRestClientConfiguration()))
        {
            await disposed.GetChannelAsync(general.Id, cancellationToken: Ct);
        }

        using var rest = new RestClient(discord.Token, discord.CreateRestClientConfiguration());
        await rest.GetChannelAsync(general.Id, cancellationToken: Ct);

        Assert.Equal(2, discord.Recorded.ShouldHaveRequested($"GET /channels/{general.Id}").Count);
    }

    // ----- Lifetime -------------------------------------------------------------------------

    [Fact]
    public async Task DisposedFake_CreatesNoConfigurationButKeepsItsTokenAndKeyReadable()
    {
        var discord = FakeDiscord.Create(new() { ApplicationId = 42 });
        var token = discord.Token;
        await using var same = FakeDiscord.Create(new() { ApplicationId = 42 });
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.CreateRestClientConfiguration());
        Assert.Throws<ObjectDisposedException>(() => discord.CreateGatewayClientConfiguration());
        Assert.Throws<ObjectDisposedException>(() => discord.CreateShardedGatewayClientConfiguration());
        Assert.Same(token, discord.Token);
        Assert.Equal(same.PublicKey, discord.PublicKey); // computed after the disposal
    }
}
