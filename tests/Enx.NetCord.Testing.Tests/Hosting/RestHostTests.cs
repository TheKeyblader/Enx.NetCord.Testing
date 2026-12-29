using System.Net;
using System.Text;
using Enx.NetCord.Testing.Interactions.Http;
using Enx.NetCord.Testing.Rest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NetCord;
using NetCord.Gateway;
using NetCord.Hosting;
using NetCord.Hosting.AspNetCore;
using NetCord.Hosting.Rest;
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>
/// M5-01: a host without gateway, REST alone or an ASP.NET Core bot, wired by <c>AddFakeDiscord</c>. Only the wiring: the delivery of signed
/// interactions is M5-02. No row of <c>docs/parity</c>: no <c>[Parity]</c>.
/// </summary>
public sealed class RestHostTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task StartAsync_RestAlone_ReachesTheFakeAndWaitsForNothing()
    {
        await using var discord = FakeDiscord.Create();
        var properties = new RestRequestProperties { AuditLogReason = "kept" };
        var (_, general, _) = HostingTestSupport.Seed(discord);
        var builder = HostingTestSupport.CreateBuilder();
        builder.Services.AddDiscordRest(options =>
        {
            options.Hostname = "discord.com";
            options.Version = ApiVersion.V10;
            options.DefaultRequestProperties = properties;
        });
        builder.Services.AddFakeDiscord(discord);
        using var host = builder.Build();
        await host.StartAsync(Ct);

        var client = host.Services.GetRequiredService<RestClient>();
        var message = await client.SendMessageAsync(general.Id, "Hello", cancellationToken: Ct);

        Assert.Equal(discord.ApplicationId, message.Author.Id);
        Assert.Same(discord.Token, client.Token);
        discord.Recorded.ShouldHaveRequestedOnce("POST /channels/{channel_id}/messages");
        Assert.Empty(discord.Recorded.GatewayFrames);
        Assert.Null(host.Services.GetService<GatewayClient>());

        var options = host.Services.GetRequiredService<IOptions<RestClientOptions>>().Value;
        Assert.IsType<FakeRestRequestHandler>(options.RequestHandler);
        Assert.IsType<NoWaitRateLimitManager>(options.RateLimitManager);
        Assert.Equal("fake.discord.test", options.Hostname);
        Assert.Equal(ApiVersion.V10, options.Version);
        Assert.Same(properties, options.DefaultRequestProperties);
    }

    [Fact]
    public async Task StartAsync_HttpBot_RegistersItsCommandsAndVerifiesTheSignatureOfTheFake()
    {
        await using var discord = FakeDiscord.Create();
        await using var app = await StartHttpBotAsync(discord);

        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
        Assert.Equal(discord.PublicKey, app.Services.GetRequiredService<IOptions<IDiscordOptions>>().Value.PublicKey);

        // The endpoint of the bot accepts what this fake signs, and nothing else.
        using var http = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, await PingAsync(http, discord, discord.SigningKey));
        Assert.Equal(HttpStatusCode.Unauthorized, await PingAsync(http, discord, InteractionSigningKey.ForeignTo(discord.ApplicationId)));
    }

    [Fact]
    public async Task StartAsync_HttpBotsInParallel_StayApart()
    {
        await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(async _ =>
                {
                    await using var discord = FakeDiscord.Create();
                    await using var app = await StartHttpBotAsync(discord);
                    discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
                    Assert.Same(discord.Token, app.Services.GetRequiredService<RestClient>().Token);
                })
        );
    }

    private static async Task<WebApplication> StartHttpBotAsync(FakeDiscord discord)
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting().AddDiscordRest().AddHttpApplicationCommands().AddFakeDiscord(discord);
        var app = builder.Build();
        app.UseRouting();
        app.UseHttpInteractions("/interactions");
        app.AddApplicationCommandModule<HostedHttpCommandModule>();
        await app.StartAsync(Ct);
        return app;
    }

    private static async Task<HttpStatusCode> PingAsync(HttpClient http, FakeDiscord discord, InteractionSigningKey key)
    {
        const string Timestamp = "1700000000";
        var body = Encoding.UTF8.GetBytes(
            $$$"""
            {"id":"1","application_id":"{{{discord.ApplicationId}}}","type":1,"token":"t","version":1,"entitlements":[],
            "authorizing_integration_owners":{},"user":{"id":"2","username":"discord","discriminator":"0","avatar":null}}
            """
        );
        using var request = new HttpRequestMessage(HttpMethod.Post, "/interactions") { Content = new ByteArrayContent(body) };
        request.Headers.Add("X-Signature-Ed25519", key.Sign(Timestamp, body));
        request.Headers.Add("X-Signature-Timestamp", Timestamp);
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }
}
