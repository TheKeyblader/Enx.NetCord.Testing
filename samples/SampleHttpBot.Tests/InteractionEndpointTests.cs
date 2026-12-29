using System.Net;
using Enx.NetCord.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace SampleHttpBot.Tests;

/// <summary>
/// The whole bot: the application of <c>Program.cs</c>, run in memory by <c>WebApplicationFactory</c> and wired to a fake
/// Discord by <c>AddFakeDiscord</c>. A test posts to its endpoint the signed requests Discord would send. No port is opened.
/// </summary>
/// <remarks>
/// The fake has no timeout: pass it the token of the test everywhere. A bot that hangs does not cancel that token, the delay of
/// <c>[Fact(Timeout = …)]</c> does: give one to every test that waits for the bot.
/// </remarks>
public sealed class InteractionEndpointTests
{
    [Fact(Timeout = 30_000)]
    public async Task Ping_SignedRequest_RepliesInTheHttpResponse()
    {
        var ct = TestContext.Current.CancellationToken;

        // A fake Discord with what the scenario needs.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

        // The application of Program.cs, started by CreateClient.
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        // Alice types /ping in #general: Discord POSTs the interaction to the endpoint.
        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, "/interactions", cancellationToken: ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact(Timeout = 30_000)]
    public async Task Members_SlowCommand_DefersThenAnswers()
    {
        // Canceled by the delay above: what ends a wait for an answer that never comes.
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));
        guild.Member("bob");
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        var deferred = await discord
            .Interactions.SlashCommand("members", alice, general.Id)
            .PostAsync(http, "/interactions", cancellationToken: ct);

        // PostAsync returns when the endpoint has responded, not when the command has finished: the answer may not be
        // there yet. Wait for what the test is about to assert, with the token of the test.
        Assert.True(deferred.Callback!.IsDeferred);
        var answered = await discord.Interactions.WaitForAsync(deferred.InteractionId, r => r.Response?.Content is { Length: > 0 }, ct);

        // Alice, bob, the owner of the guild and the bot.
        answered.ShouldHaveRespondedWithMessage(m => m.Content == "This server has 4 members.");
    }

    [Fact(Timeout = 30_000)]
    public async Task Ping_RequestSignedWithAnotherKey_IsUnauthorized()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        var forged = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, "/interactions", new() { Signature = HttpInteractionSignature.Invalid }, ct);

        Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
        forged.ShouldNotHaveResponded();
    }

    [Fact(Timeout = 30_000)]
    public async Task Endpoint_VerificationByDiscord_RepliesPong()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        // What Discord sends to check an Interactions Endpoint URL, when you save it and from time to time afterwards.
        var ping = await discord.Interactions.PingAsync(http, "/interactions", cancellationToken: ct);

        Assert.Equal(InteractionCallbackType.Pong, ping.Callback!.Type);
    }

    [Theory(Timeout = 30_000)]
    [InlineData(HttpInteractionSignature.Invalid)]
    [InlineData(HttpInteractionSignature.Missing)]
    public async Task Endpoint_VerificationWithoutTheSignatureOfDiscord_IsUnauthorized(HttpInteractionSignature signature)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        var ping = await discord.Interactions.PingAsync(http, "/interactions", new() { Signature = signature }, ct);

        Assert.Equal(HttpStatusCode.Unauthorized, ping.EndpointStatusCode);
    }

    // No [Fact(Timeout = …)] here: the test only waits for the start, which CreateBot bounds.
    [Fact]
    public async Task Startup_Application_RegistersTheCommands()
    {
        await using var discord = FakeDiscord.Create();
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
    }

    private static WebApplicationFactory<Program> CreateBot(FakeDiscord discord) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
            web.ConfigureTestServices(services =>
            {
                // CreateClient starts the application, without a token to cancel: bound the start, so that a bot that
                // never gets ready fails the test instead of hanging it.
                services.Configure<HostOptions>(options => options.StartupTimeout = TimeSpan.FromSeconds(30));
                services.AddFakeDiscord(discord); // last
            })
        );
}
