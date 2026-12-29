using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.Http.HttpBotTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions.Http;

/// <summary>
/// The signed HTTP path (M5-02; ADR 0010, § 3): <c>PostAsync</c> and <c>PingAsync</c> against a bot of ASP.NET Core, whose endpoint verifies the
/// signature with libsodium, or against an endpoint written by hand. What the bot does after its response is in
/// <see cref="HttpInteractionHoldTests"/>.
/// </summary>
public sealed class HttpInteractionTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpInteractionOptions Signed(HttpInteractionSignature signature) => new() { Signature = signature };

    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("harness:direct-http-transport")]
    [Parity("callback:4")]
    public async Task PostAsync_SlashCommandOfAModule_AppliesTheInlineResponse()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartModulesAsync(discord);
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        // "Pong!" also says that Interaction.Guild is null, as in production.
        Assert.Equal("Pong!", result.Response!.Content);
        Assert.Equal((InteractionCallbackType.Message, InteractionCallbackEntry.Inline), (result.Callback!.Type, result.Callback.Entry));
        Assert.Equal(HttpStatusCode.OK, result.EndpointStatusCode);
        Assert.Empty(result.RejectedCallbacks);
        Assert.Empty(result.Requests);
        discord.Recorded.ShouldNotHaveRequested(CallbackRoute);

        // A message of the channel like any other, and the status stays with the interaction.
        using var rest = discord.CreateRestClient();
        Assert.Equal("Pong!", (await rest.GetMessageAsync(general.Id, result.Response.Id, cancellationToken: Ct)).Content);
        Assert.Equal(HttpStatusCode.OK, discord.Interactions.GetResult(result.InteractionId).EndpointStatusCode);
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("interaction:2/user")]
    [Parity("interaction:2/message")]
    [Parity("interaction:3/button")]
    [Parity("interaction:4")]
    [Parity("interaction:5")]
    public async Task PostAsync_EveryFamily_IsReadByNetCordAndAnsweredInline()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, interaction =>
            interaction switch
            {
                AutocompleteInteraction => interaction.SendResponseAsync(InteractionCallback.Autocomplete([new("Horn", "horn")])),
                ButtonInteraction { Data.CustomId: "open" } => interaction.SendResponseAsync(
                    InteractionCallback.Modal(
                        new ModalProperties(
                            "form",
                            "Form",
                            [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                        )
                    )
                ),
                UserCommandInteraction user => interaction.SendResponseAsync(InteractionCallback.Message(user.Data.TargetUser.Username)),
                MessageCommandInteraction message => interaction.SendResponseAsync(
                    InteractionCallback.Message($"{message.Data.TargetMessage.Id}")
                ),
                ModalInteraction { Data.CustomId: "form" } => interaction.SendResponseAsync(InteractionCallback.Message("Thanks")),
                _ => interaction.SendResponseAsync(
                    InteractionCallback.Message(
                        new InteractionMessageProperties
                        {
                            Content = "Panel",
                            Components = [new ActionRowProperties([new ButtonProperties("open", "Open", ButtonStyle.Primary)])],
                            Attachments = [new AttachmentProperties("notes.txt", new MemoryStream("notes"u8.ToArray()))],
                        }
                    )
                ),
            }
        );
        using var http = app.GetTestClient();

        // A multipart response, then a click on it, then the modal it opened.
        var panel = await discord.Interactions.SlashCommand("panel", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal("notes.txt", Assert.Single(panel.Response!.Attachments).FileName);
        var opened = await discord
            .Interactions.Button("open", alice, panel.Response.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal("form", opened.Modal!.CustomId);
        var submitted = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("name", "Alice")
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal("Thanks", submitted.Response!.Content);
        var typed = await discord
            .Interactions.SlashCommand("airhorn", alice, general.Id)
            .Autocomplete("variant", "h")
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal("Horn", Assert.Single(typed.AutocompleteChoices!).Name);

        var onUser = await discord
            .Interactions.UserCommand("Who", alice, general.Id, alice)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal("alice", onUser.Response!.Content);
        var onMessage = await discord
            .Interactions.MessageCommand("Which", alice, panel.Response.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        Assert.Equal($"{panel.Response.Id}", onMessage.Response!.Content);

        InteractionResult[] results = [panel, opened, submitted, typed, onUser, onMessage];
        Assert.All(results, result => Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry));
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory]
    [Parity("hosting:http-interactions")]
    [InlineData(200)]
    [InlineData(202)]
    [InlineData(204)]
    public async Task PostAsync_SuccessWithoutABody_LeavesTheResponseToTheCallbackRoute(int status)
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartHandwrittenAsync(discord, async (context, rest) =>
        {
            using var json = JsonDocument.Parse(await ReadBodyAsync(context));
            await rest.SendInteractionResponseAsync(
                ulong.Parse(json.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture),
                json.RootElement.GetProperty("token").GetString()!,
                InteractionCallback.Message("through REST"),
                cancellationToken: Ct
            );
            context.Response.StatusCode = status;
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal(("through REST", InteractionCallbackEntry.Rest), (result.Response!.Content, result.Callback!.Entry));
        Assert.Equal((HttpStatusCode)status, result.EndpointStatusCode);
        Assert.Empty(result.RejectedCallbacks);
        Assert.Single(result.Requests);
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_NoResponseAtAll_ReturnsAnUnansweredInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, _ => Task.CompletedTask);
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        result.ShouldNotHaveResponded();
        Assert.Equal(HttpStatusCode.OK, result.EndpointStatusCode);
    }

    // The hypotheses H4 and H5 of docs/technical/hosting.md (UR-220) are fixed here, with what the docs do say.
    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_Request_HasTheHeadersOfDiscordAndASignatureThatNeverChanges()
    {
        var signatures = new List<string>();
        for (var run = 0; run < 2; run++)
        {
            await using var discord = FakeDiscord.Create();
            var (_, general, alice) = HostingTestSupport.Seed(discord);
            await using var app = await StartAsync(discord, i => i.SendResponseAsync(InteractionCallback.Message("ok")));
            using var probe = new ClientProbe(app.GetTestServer().CreateHandler());
            using var http = probe.CreateClient();

            await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

            Assert.Equal("application/json", probe.Headers["Content-Type"]);
            Assert.Equal(probe.Body.Length.ToString(CultureInfo.InvariantCulture), probe.Headers["Content-Length"]);
            Assert.Equal("Discord-Interactions/1.0 (+https://discord.com)", probe.Headers["User-Agent"]);
            Assert.Equal(
                VirtualTimeProvider.DefaultNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
                probe.Headers["X-Signature-Timestamp"]
            );
            Assert.Matches("^[0-9a-f]{128}$", probe.Headers["X-Signature-Ed25519"]);
            signatures.Add(probe.Headers["X-Signature-Ed25519"]);
        }

        Assert.Single(signatures.Distinct());
    }

    [Theory]
    [Parity("hosting:http-interactions")]
    [Parity("interaction:1")]
    [InlineData(HttpInteractionSignature.Invalid)]
    [InlineData(HttpInteractionSignature.Missing)]
    public async Task PostAsync_BadSignature_IsRefusedWith401AndNothingIsApplied(HttpInteractionSignature signature)
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var handled = 0;
        await using var app = await StartAsync(discord, i =>
        {
            handled++;
            return i.SendResponseAsync(InteractionCallback.Message("never"));
        });
        using var probe = new ClientProbe(app.GetTestServer().CreateHandler());
        using var http = probe.CreateClient();

        var command = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, Signed(signature), Ct);
        var ping = await discord.Interactions.PingAsync(http, EndpointUri, Signed(signature), Ct);

        InteractionResult[] results = [command, ping];
        Assert.All(results, result =>
        {
            Assert.Equal(HttpStatusCode.Unauthorized, result.EndpointStatusCode);
            result.ShouldNotHaveResponded();
        });
        Assert.Equal(0, handled);
        var carries = signature != HttpInteractionSignature.Missing;
        Assert.Equal(carries, probe.Headers.ContainsKey("X-Signature-Ed25519"));
        Assert.Equal(carries, probe.Headers.ContainsKey("X-Signature-Timestamp"));
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_EndpointThatAcceptsABadSignature_ShowsItsStatusAndIgnoresItsBody()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartHandwrittenAsync(discord, (context, _) =>
            WriteAsync(context, """{"type":4,"data":{"content":"?"}}""")
        );
        using var http = app.GetTestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, Signed(HttpInteractionSignature.Invalid), Ct);

        Assert.Equal(HttpStatusCode.OK, result.EndpointStatusCode);
        result.ShouldNotHaveResponded();
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_HostWiredToAnotherFake_ThrowsAndNamesThePublicKey()
    {
        await using var discord = FakeDiscord.Create();
        await using var other = FakeDiscord.Create(new FakeDiscordOptions { ApplicationId = discord.ApplicationId + 1 });
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(other, _ => Task.CompletedTask);
        using var http = app.GetTestClient();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct)
        );

        Assert.Matches(
            @"^The interactions endpoint answered 401 to the validly signed interaction \d+\. The host does not verify signatures with the public "
                + @"key of this fake: call AddFakeDiscord\(discord\), or give the bot discord\.PublicKey\.$",
            refused.Message
        );
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_UnknownRoute_ThrowsAndKeepsTheStatusWithTheInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, _ => Task.CompletedTask);
        using var http = app.GetTestClient();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, "/elsewhere", cancellationToken: Ct)
        );

        var id = ulong.Parse(refused.Message.Split(' ')[^1].TrimEnd('.'), CultureInfo.InvariantCulture);
        Assert.Equal($"The interactions endpoint answered 404 to the validly signed interaction {id}.", refused.Message);
        Assert.Equal(HttpStatusCode.NotFound, discord.Interactions.GetResult(id).EndpointStatusCode);
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("10062")]
    public async Task PostAsync_ResponseThreeSecondsLate_IsRefusedWithoutTellingTheBot()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        await using var app = await StartAsync(discord, i =>
        {
            clock.Advance(TimeSpan.FromSeconds(3));
            return i.SendResponseAsync(InteractionCallback.Message("late"));
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (10062, InteractionCallbackEntry.Inline, TimeSpan.FromSeconds(3)),
            (rejected.ErrorCode, rejected.Entry, rejected.Elapsed)
        );
        Assert.Equal(HttpStatusCode.OK, result.EndpointStatusCode);
    }

    // A bot without NetCord.Hosting.AspNetCore: the public validator and factory of NetCord alone.
    [Fact]
    [Parity("hosting:http-interactions")]
    [Parity("interaction:1")]
    public async Task PostAsync_EndpointWrittenByHand_FollowsTheSameProtocol()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var validator = new HttpEventValidator(discord.PublicKey);
        await using var app = await StartHandwrittenAsync(discord, async (context, rest) =>
        {
            var body = await ReadBodyAsync(context);
            var headers = context.Request.Headers;
            if (!validator.Validate(headers["X-Signature-Ed25519"].ToString(), headers["X-Signature-Timestamp"].ToString(), body))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            var interaction = HttpInteractionFactory.Create(
                body,
                async (_, callback, _, _, cancellationToken) =>
                {
                    using var content = callback.Serialize();
                    context.Response.ContentType = content.Headers.ContentType!.ToString();
                    await content.CopyToAsync(context.Response.Body, cancellationToken);
                    return null;
                },
                rest
            );
            await (
                interaction switch
                {
                    PingInteraction ping => ping.SendResponseAsync(InteractionCallback.Pong, cancellationToken: Ct),
                    Interaction command => command.SendResponseAsync(InteractionCallback.Message("by hand"), cancellationToken: Ct),
                    _ => throw new NotSupportedException(),
                }
            );
        });
        using var http = app.GetTestClient();

        var command = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);
        var ping = await discord.Interactions.PingAsync(http, EndpointUri, cancellationToken: Ct);
        var forged = await discord.Interactions.PingAsync(http, EndpointUri, Signed(HttpInteractionSignature.Invalid), Ct);

        Assert.Equal("by hand", command.Response!.Content);
        Assert.Equal(InteractionCallbackType.Pong, ping.Callback!.Type);
        Assert.Equal(HttpStatusCode.Unauthorized, forged.EndpointStatusCode);
    }

    [Fact]
    [Parity("interaction:1")]
    [Parity("callback:1")]
    [Parity("hosting:http-interactions")]
    public async Task PingAsync_EndpointOfNetCord_AnswersPongByItself()
    {
        await using var discord = FakeDiscord.Create();
        await using var app = await StartAsync(discord, _ => throw new InvalidOperationException("A ping reaches no handler."));
        using var http = app.GetTestClient();

        var pong = await discord.Interactions.PingAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal((InteractionCallbackType.Pong, InteractionCallbackEntry.Inline), (pong.Callback!.Type, pong.Callback.Entry));
        Assert.Null(pong.Response);
        Assert.Equal(HttpStatusCode.OK, pong.EndpointStatusCode);
        Assert.Empty(discord.Recorded.Requests);
    }

    // H6 of docs/technical/hosting.md (UR-220): the docs only show the type.
    [Fact]
    [Parity("interaction:1")]
    public async Task PingAsync_Payload_IsReadWholeByNetCord()
    {
        await using var discord = FakeDiscord.Create();
        PingInteraction? received = null;
        await using var app = await StartHandwrittenAsync(discord, async (context, rest) =>
        {
            received = (PingInteraction)
                HttpInteractionFactory.Create(await ReadBodyAsync(context), (_, _, _, _, _) => throw new NotSupportedException(), rest);
            await WriteAsync(context, """{"type":1}""");
        });
        using var probe = new ClientProbe(app.GetTestServer().CreateHandler());
        using var http = probe.CreateClient();

        var result = await discord.Interactions.PingAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal((result.InteractionId, discord.ApplicationId, 1), (received!.Id, received.ApplicationId, received.Version));
        Assert.Equal(("discord", true, true), (received.User.Username, received.User.IsBot, received.User.IsSystemUser));
        Assert.Empty(received.Entitlements);
        using var json = JsonDocument.Parse(probe.Body);
        Assert.Equal(
            [
                "app_permissions",
                "application_id",
                "attachment_size_limit",
                "authorizing_integration_owners",
                "entitlements",
                "id",
                "token",
                "type",
                "user",
                "version",
            ],
            json.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
        );
        Assert.Equal(1, json.RootElement.GetProperty("type").GetInt32());
    }

    [Theory]
    [Parity("interaction:1")]
    [Parity("callback:1")]
    [Parity("rule:callback-type")]
    [InlineData(4, """{"type":4,"data":{"content":"hi"}}""")]
    [InlineData(5, """{"type":5}""")]
    public async Task PingAsync_EndpointThatAnswersSomethingElse_IsRefused(int type, string body)
    {
        await using var discord = FakeDiscord.Create();
        await using var app = await StartHandwrittenAsync(discord, (context, _) => WriteAsync(context, body));
        using var http = app.GetTestClient();

        var result = await discord.Interactions.PingAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            ((InteractionCallbackType?)type, HttpStatusCode.BadRequest, 50035, InteractionCallbackEntry.Inline),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
    }

    [Fact]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_ApplicationThatThrows_RethrowsItsExceptionUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        var failure = new NotSupportedException("from the application");
        await using var app = await StartHandwrittenAsync(discord, (_, _) => throw failure);
        using var http = app.GetTestClient();

        var thrown = await Assert.ThrowsAsync<NotSupportedException>(() =>
            discord.Interactions.SlashCommand("ping", alice, general.Id).PostAsync(http, EndpointUri, cancellationToken: Ct)
        );

        Assert.Same(failure, thrown);
    }

    [Fact]
    [Parity("harness:direct-http-transport")]
    public async Task PostAsync_FaultyArguments_AreRefusedBeforeAnythingIsCreatedOrSent()
    {
        var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);
        using var probe = new ClientProbe(new ThrowingHandler());
        using var http = probe.CreateClient();
        var request = discord.Interactions.SlashCommand("ping", alice, general.Id);
        using var subscription = discord.State.SubscribeGateway();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAsync<ArgumentNullException>("client", () => request.PostAsync(null!, EndpointUri, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("requestUri", () => request.PostAsync(http, null!, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>("requestUri", () => request.PostAsync(http, "", cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("client", () =>
            discord.Interactions.PingAsync(null!, EndpointUri, cancellationToken: Ct)
        );
        await Assert.ThrowsAsync<ArgumentException>("requestUri", () => discord.Interactions.PingAsync(http, "", cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("options", () =>
            request.PostAsync(http, EndpointUri, Signed((HttpInteractionSignature)3), Ct)
        );
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            request.PostAsync(http, EndpointUri, cancellationToken: canceled.Token)
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.SlashCommand("ping", alice, 1).PostAsync(http, EndpointUri, cancellationToken: Ct)
        );
        Assert.Empty(Tests.State.StateTestSupport.Drain(subscription));
        Assert.Empty(probe.Body);

        await discord.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => request.PostAsync(http, EndpointUri, cancellationToken: Ct));
    }

    [Fact]
    [Parity("harness:interaction-result")]
    public async Task EndpointStatusCode_OtherPaths_IsNull()
    {
        await using var discord = FakeDiscord.Create();
        var (_, general, alice) = HostingTestSupport.Seed(discord);

        var direct = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct),
                new() { Transport = InteractionTransport.Http },
                Ct
            );

        Assert.Null(direct.EndpointStatusCode);
    }

    private static async Task WriteAsync(HttpContext context, string json)
    {
        context.Response.ContentType = "application/json";
        await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json), Ct);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Nothing must be sent.");
    }
}
