using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// <c>GET /gateway</c> and <c>GET /gateway/bot</c> (M3-06) driven through the real NetCord <see cref="RestClient"/>, with every response checked
/// against the OpenAPI contract in strict mode.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class GatewayConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /gateway")]
    public async Task GetGatewayAsync_ReturnsAWebSocketUrlAndConformsToGatewayResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var url = await rest.GetGatewayAsync(cancellationToken: Ct);

        Assert.Equal(Uri.UriSchemeWss, new Uri(url).Scheme);
        ContractAssert.Conforms(discord, "GET /gateway");
    }

    [Fact]
    [Parity("GET /gateway/bot")]
    public async Task GetGatewayBotAsync_ReturnsTheSessionStartLimitAndConformsToGatewayBotResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var gateway = await rest.GetGatewayBotAsync(cancellationToken: Ct);

        Assert.Equal((1, 1), (gateway.ShardCount, gateway.SessionStartLimit.MaxConcurrency));
        ContractAssert.Conforms(discord, "GET /gateway/bot");
    }

    [Fact]
    [Parity("GET /gateway/bot")]
    [Parity("http:401")]
    public async Task GetGatewayBotAsync_WithoutToken_Returns401WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var anonymous = discord.CreateAnonymousRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => anonymous.GetGatewayBotAsync(cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /gateway/bot");
    }
}
