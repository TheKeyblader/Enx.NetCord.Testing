using System.Reflection;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The REST handler of the NetCord Gateway clients (ADR 0015, amendment 15C, section 1): nothing leaves through it, and nothing it is
/// given is kept.
/// </summary>
public sealed class NetCordGuardsTests
{
    [Theory]
    [InlineData("GET", "https://discord.com/api/v10/gateway/bot")]
    [InlineData("POST", "https://discord.com/api/v10/channels/1/messages")]
    [InlineData("DELETE", "https://example.invalid/anything")]
    public async Task Send_AnyRequest_IsRefusedWithAGuardException(string method, string uri)
    {
        using var handler = new RefusingRestRequestHandler();
        using var request = new HttpRequestMessage(new HttpMethod(method), uri);

        var exception = await Assert.ThrowsAsync<ProbeGuardException>(async () =>
            await handler.SendAsync(request, TestContext.Current.CancellationToken)
        );

        Assert.Contains("REST request", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_ARequestThatCarriesAnAuthorizationHeader_IsRefusedWithoutEchoingIt()
    {
        using var handler = new RefusingRestRequestHandler();
        var secret = FakeTokens.Bot();
        handler.AddDefaultHeader("Authorization", [secret]);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://discord.com/api/v10/users/@me");
        request.Headers.TryAddWithoutValidation("Authorization", secret);

        var exception = await Assert.ThrowsAsync<ProbeGuardException>(async () =>
            await handler.SendAsync(request, TestContext.Current.CancellationToken)
        );

        Assert.DoesNotContain(secret, exception.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(secret, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddDefaultHeader_KeepsNothing_TheHandlerHasNoStateToHoldTheHeader()
    {
        using var handler = new RefusingRestRequestHandler();

        handler.AddDefaultHeader("Authorization", [FakeTokens.Bot()]);
        handler.AddDefaultHeader("User-Agent", ["probe"]);

        // The Authorization header NetCord deposits is held by no object of the tool: the type has no field and no property.
        const BindingFlags all =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Assert.Empty(typeof(RefusingRestRequestHandler).GetFields(all));
        Assert.Empty(typeof(RefusingRestRequestHandler).GetProperties(all));
    }
}
