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
public sealed class InteractionEndpointTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ping_SignedRequest_RepliesInTheHttpResponse()
    {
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
            .PostAsync(http, "/interactions", cancellationToken: Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    [Fact]
    public async Task Members_SlowCommand_DefersThenAnswers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));
        guild.Member("bob");
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        var deferred = await discord
            .Interactions.SlashCommand("members", alice, general.Id)
            .PostAsync(http, "/interactions", cancellationToken: Ct);

        // PostAsync returns when the endpoint has responded, not when the command has finished: the answer may not be
        // there yet. Wait for what the test is about to assert, with the token of the test.
        Assert.True(deferred.Callback!.IsDeferred);
        var answered = await discord.Interactions.WaitForAsync(deferred.InteractionId, r => r.Response?.Content is { Length: > 0 }, Ct);

        // Alice, bob, the owner of the guild and the bot.
        answered.ShouldHaveRespondedWithMessage(m => m.Content == "This server has 4 members.");
    }

    [Fact]
    public async Task Ping_RequestSignedWithAnotherKey_IsUnauthorized()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        var forged = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, "/interactions", new() { Signature = HttpInteractionSignature.Invalid }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
        forged.ShouldNotHaveResponded();
    }

    [Theory]
    [InlineData(HttpInteractionSignature.Valid, HttpStatusCode.OK)]
    [InlineData(HttpInteractionSignature.Invalid, HttpStatusCode.Unauthorized)]
    [InlineData(HttpInteractionSignature.Missing, HttpStatusCode.Unauthorized)]
    public async Task Endpoint_VerificationByDiscord_AcceptsOnlyItsSignature(HttpInteractionSignature signature, HttpStatusCode expected)
    {
        await using var discord = FakeDiscord.Create();
        await using var app = CreateBot(discord);
        using var http = app.CreateClient();

        // What Discord sends to check an Interactions Endpoint URL, when you save it and from time to time afterwards.
        var ping = await discord.Interactions.PingAsync(http, "/interactions", new() { Signature = signature }, Ct);

        Assert.Equal(expected, ping.EndpointStatusCode);
    }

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
                // The factory starts the application itself, without a token to cancel: bound the start, so that a bot
                // that never gets ready fails the test instead of hanging it.
                services.Configure<HostOptions>(options => options.StartupTimeout = TimeSpan.FromSeconds(30));
                services.AddFakeDiscord(discord); // last
            })
        );
}
