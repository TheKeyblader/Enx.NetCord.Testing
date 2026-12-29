using System.Text.Json;
using Enx.NetCord.Testing.Tests.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Hosting;
using NetCord.Hosting.AspNetCore;
using NetCord.Hosting.Rest;
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Interactions.Http;

/// <summary>What the tests of the HTTP path share: bots of ASP.NET Core on a <c>TestServer</c>, wired by <c>AddFakeDiscord</c>; no port is opened.</summary>
internal static class HttpBotTestSupport
{
    /// <summary>The route of the interactions endpoint of these bots.</summary>
    public const string EndpointUri = "/interactions";

    /// <summary>Bounds a wait that a regression would leave pending forever; no outcome depends on it.</summary>
    public static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts a bot whose endpoint is the one of NetCord.Hosting.AspNetCore, with one handler for every interaction.</summary>
    public static Task<WebApplication> StartAsync(FakeDiscord discord, Func<Interaction, Task> handler) =>
        StartAsync(
            discord,
            services => services.AddHttpInteractionHandler<DelegateHandler>(_ => new DelegateHandler(handler)),
            app => app.UseHttpInteractions(EndpointUri)
        );

    /// <summary>Starts a bot with the modules of <see cref="HttpBotModule"/> and <see cref="HttpBotAutocomplete"/>, its commands registered.</summary>
    public static async Task<WebApplication> StartModulesAsync(FakeDiscord discord)
    {
        var app = await StartAsync(
            discord,
            services => services.AddHttpApplicationCommands(),
            app =>
            {
                app.UseHttpInteractions(EndpointUri);
                app.AddApplicationCommandModule<HttpBotModule>();
            }
        );
        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
        return app;
    }

    /// <summary>Starts a bot whose endpoint is written by hand: neither NetCord.Hosting.AspNetCore nor a verification unless it does one.</summary>
    public static Task<WebApplication> StartHandwrittenAsync(FakeDiscord discord, Func<HttpContext, RestClient, Task> endpoint) =>
        StartAsync(
            discord,
            _ => { },
            app => app.MapPost(EndpointUri, (HttpContext context) => endpoint(context, app.Services.GetRequiredService<RestClient>()))
        );

    /// <summary>Waits until the state shows held requests for an interaction, woken by the signal their registration raises.</summary>
    public static async Task<IReadOnlyList<string>> WaitForHeldAsync(FakeDiscord discord, ulong interactionId, int count = 1)
    {
        while (true)
        {
            var held = discord.State.GetHeldInteractionRequests(interactionId, out var changed);
            if (held.Length >= count)
            {
                return held;
            }

            await changed.WaitAsync(Guard, Ct);
        }
    }

    /// <summary>Reads the body of a request whole.</summary>
    public static async Task<byte[]> ReadBodyAsync(HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, Ct);
        return body.ToArray();
    }

    private static async Task<WebApplication> StartAsync(
        FakeDiscord discord,
        Action<IServiceCollection> configure,
        Action<WebApplication> map
    )
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseTestServer();
        builder.Services.AddRouting().AddDiscordRest();
        configure(builder.Services);
        builder.Services.AddFakeDiscord(discord);
        var app = builder.Build();
        app.UseRouting();
        map(app);
        await app.StartAsync(Ct);
        return app;
    }

    private sealed class DelegateHandler(Func<Interaction, Task> handler) : IHttpInteractionHandler
    {
        public ValueTask HandleAsync(Interaction interaction) => new(handler(interaction));
    }
}

/// <summary>The commands of an HTTP bot, written as a developer writes them: nothing in them knows how the fake orders the requests.</summary>
public sealed class HttpBotModule : ApplicationCommandModule<HttpApplicationCommandContext>
{
    [SlashCommand("ping", "Replies.")]
    public string Ping() => Context.Interaction.Guild is null ? "Pong!" : "A guild over HTTP?";

    [SlashCommand("report", "Defers, then follows up.")]
    public async Task ReportAsync()
    {
        await RespondAsync(InteractionCallback.DeferredMessage());
        await FollowupAsync("Done");
        await FollowupAsync("And more");
    }

    [SlashCommand("count", "Responds, then edits.")]
    public async Task CountAsync()
    {
        await RespondAsync(InteractionCallback.Message("1"));
        await ModifyResponseAsync(message => message.Content = "2");
    }
}

/// <summary>Keeps what the client of the test sent, and may hold the response before the test reads it.</summary>
internal sealed class ClientProbe(HttpMessageHandler inner, Func<ulong, Task>? beforeTheTestReads = null) : DelegatingHandler(inner)
{
    /// <summary>Gets the headers of the last request, those of its content included.</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the body of the last request.</summary>
    public byte[] Body { get; private set; } = [];

    /// <summary>Creates the client of a test over this probe.</summary>
    public HttpClient CreateClient() => new(this) { BaseAddress = new Uri("http://localhost") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Headers.Clear();
        foreach (var (name, values) in request.Headers.NonValidated.Concat(request.Content!.Headers.NonValidated))
        {
            Headers[name] = values.ToString();
        }

        Body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (beforeTheTestReads is not null)
        {
            using var interaction = JsonDocument.Parse(Body);
            await beforeTheTestReads(ulong.Parse(interaction.RootElement.GetProperty("id").GetString()!, null));
        }

        return response;
    }
}
