using System.Globalization;
using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Interactions;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Interactions.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.ComponentInteractionTests;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// <c>POST /interactions/{interaction_id}/{interaction_token}/callback</c> (M2-02, ADR 0007, § 3 to 6): the <c>Gateway</c> transport sends the
/// initial response with the real NetCord <see cref="RestClient"/>. The structural reader, the state mutation and the refusals are the ones
/// of the inline entry (see <c>InteractionCallbackTests</c>).
/// </summary>
public sealed class InteractionCallbackRouteTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, ulong Guild, ulong Channel, ulong Alice) Seed(FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, guild.Id, general.Id, alice);
    }

    private static Task<InteractionResult> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties callback,
        bool withResponse = false
    ) =>
        discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                async i => Assert.Equal(withResponse, await i.SendResponseAsync(callback, withResponse, cancellationToken: Ct) is not null),
                cancellationToken: Ct
            );

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendResponseAsync_MessageCallback_AnswersNoContentAndCreatesAChannelMessageAuthoredByTheBot()
    {
        var (discord, guild, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Message(
                new InteractionMessageProperties { Content = $"hi <@{alice}>", Embeds = [new EmbedProperties { Title = "card" }] }
            )
        );

        var request = discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute);
        Assert.Equal(HttpStatusCode.NoContent, request.StatusCode);
        Assert.Equal(result.InteractionId.ToString(CultureInfo.InvariantCulture), request.RouteParameters["interaction_id"]);
        var callback = result.Callback!;
        Assert.Equal(
            (InteractionCallbackType.Message, false, false, InteractionCallbackEntry.Rest),
            (callback.Type, callback.IsDeferred, callback.IsEphemeral, callback.Entry)
        );
        var response = result.Response!;
        Assert.Equal($"hi <@{alice}>", response.Content);
        Assert.Equal(discord.ApplicationId, response.Author.Id);
        Assert.Equal("card", Assert.Single(response.Embeds).Title);
        Assert.Equal(MessageType.ApplicationCommand, response.Type);
        Assert.Empty(result.RejectedCallbacks);

        // A real message of the channel, read back by GET, and published as MESSAGE_CREATE material.
        Assert.Equal(response.Content, (await rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct)).Content);
        var created = Assert.IsType<MessageCreated>(Drain(subscription).Last());
        Assert.Equal((response.Id, guild), (created.Message.Id, created.Message.GuildId));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("rule:ephemeral")]
    public async Task SendResponseAsync_EphemeralMessageCallback_KeepsTheMessageOutOfTheChannel()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral })
        );

        Assert.True(result.Callback!.IsEphemeral);
        Assert.True(result.Response!.Flags.HasFlag(MessageFlags.Ephemeral));
        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetMessageAsync(channel, result.Response.Id, cancellationToken: Ct)
        );
        Assert.Equal(10008, unknown.Error!.Code);
        Assert.Empty(await rest.GetMessagesAsync(channel).ToListAsync(Ct));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:5")]
    public async Task SendResponseAsync_DeferredMessageCallback_CreatesALoadingMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(discord, alice, channel, InteractionCallback.DeferredMessage());

        Assert.True(result.Callback!.IsDeferred);
        Assert.Equal(MessageFlags.Loading, result.Response!.Flags);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute).StatusCode);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:9")]
    public async Task SendResponseAsync_ModalCallback_ShowsTheModalWithoutAMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await RespondAsync(
            discord,
            alice,
            channel,
            InteractionCallback.Modal(
                new ModalProperties(
                    "feedback",
                    "Your feedback",
                    [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                )
            )
        );

        Assert.Equal(("feedback", "Your feedback"), (result.Modal!.CustomId, result.Modal.Title));
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:with_response")]
    public async Task SendResponseAsync_MessageCallbackWithResponse_AnswersTheInteractionCallbackResponse()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        InteractionCallbackResponse? received = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                    received = await i.SendResponseAsync(InteractionCallback.Message("pong"), withResponse: true, cancellationToken: Ct),
                cancellationToken: Ct
            );

        var request = discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute);
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        Assert.Equal("True", Assert.Single(request.Query, pair => pair.Key == "with_response").Value);
        var interaction = received!.Interaction;
        Assert.Equal(result.InteractionId, interaction.Id);
        Assert.Equal(result.Response!.Id, interaction.ResponseMessageId);
        Assert.False(interaction.ResponseMessageLoading);
        Assert.False(interaction.ResponseMessageEphemeral);
        var resource = received.Resource!;
        Assert.Equal(InteractionCallbackType.Message, resource.Type);
        Assert.Equal("pong", resource.Message!.Content);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:with_response")]
    public async Task SendRequestAsync_DeferredMessageWithResponse_AnswersTheLoadingStateWithoutAResource()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    // NetCord would dereference the missing resource: the body is sent by hand, as the spec gives no resource to a defer.
                    using var body = Json("""{"type":5,"data":{"flags":64}}""");
                    await (
                        await rest.SendRequestAsync(
                            HttpMethod.Post,
                            body,
                            $"/interactions/{i.Id}/{i.Token}/callback",
                            "?with_response=true",
                            cancellationToken: Ct
                        )
                    ).DisposeAsync();
                },
                cancellationToken: Ct
            );

        var request = discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute);
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        var body = request.ResponseBody!.Value;
        var interaction = body.GetProperty("interaction");
        Assert.Equal(
            result.Response!.Id.ToString(CultureInfo.InvariantCulture),
            interaction.GetProperty("response_message_id").GetString()
        );
        Assert.True(interaction.GetProperty("response_message_loading").GetBoolean());
        Assert.True(interaction.GetProperty("response_message_ephemeral").GetBoolean());
        Assert.False(body.TryGetProperty("resource", out var resource), $"Unexpected resource: {resource}");
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40060")]
    public async Task SendResponseAsync_SecondResponse_Throws40060AndKeepsTheFirst()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        RestException? second = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("first"), cancellationToken: Ct);
                    second = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("second"), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.BadRequest, 40060), (second!.StatusCode, second.Error!.Code));
        Assert.Equal("Interaction has already been acknowledged.", second.Error.Message);
        Assert.Equal("first", result.Response!.Content);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (InteractionCallbackType.Message, HttpStatusCode.BadRequest, 40060, InteractionCallbackEntry.Rest),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
        discord.Recorded.ShouldHaveRequested(CallbackRoute);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("40060")]
    public async Task ExecuteAsync_RestResponseThenInlineBody_RefusesTheInlineOneAndKeepsTheRestOne()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var http = new InteractionExecutionOptions { Transport = InteractionTransport.Http };
        using var rest = discord.CreateRestClient();

        // The Http transport answers inline: a REST callback sent first through another client takes the acknowledgement.
        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    Assert.Null(
                        await rest.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message("by rest"),
                            cancellationToken: Ct
                        )
                    );
                    await i.SendResponseAsync(InteractionCallback.Message("inline"), cancellationToken: Ct);
                },
                http,
                Ct
            );

        Assert.Equal("by rest", result.Response!.Content);
        Assert.Equal(InteractionCallbackEntry.Rest, result.Callback!.Entry);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((InteractionCallbackEntry.Inline, 40060), (rejected.Entry, rejected.ErrorCode));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("10062")]
    public async Task SendInteractionResponseAsync_UnknownInteraction_Throws10062()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionResponseAsync(424242, "no-such-token", InteractionCallback.Message("hi"), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10062), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Unknown interaction", exception.Error.Message);
        discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("10062")]
    public async Task SendInteractionResponseAsync_ForeignToken_Throws10062AndLeavesTheInteractionOpen()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendInteractionResponseAsync(i.Id, i.Token + "x", InteractionCallback.Message("hi"), cancellationToken: Ct)
                    );
                    Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("right token"), cancellationToken: Ct));
                },
                cancellationToken: Ct
            );

        Assert.Equal(10062, refused!.Error!.Code);
        Assert.Equal("right token", result.Response!.Content);
        Assert.Equal(10062, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("rule:3s-deadline")]
    [Parity("10062")]
    public async Task SendResponseAsync_ThreeSecondsAfterTheCreation_Throws10062WithTheElapsedTime()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;
        RestException? late = null;

        var result = await discord
            .Interactions.SlashCommand("slow", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(3));
                    late = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("too late"), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.NotFound, 10062), (late!.StatusCode, late.Error!.Code));
        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        var missed = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (10062, InteractionCallbackEntry.Rest, InteractionCallbackType.Message),
            (missed.ErrorCode, missed.Entry, missed.Type)
        );
        Assert.Equal(TimeSpan.FromSeconds(3), missed.Elapsed);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("rule:3s-deadline")]
    public async Task SendResponseAsync_JustBeforeTheDeadline_IsAccepted()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("slow", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromTicks(1));
                    return i.SendResponseAsync(InteractionCallback.Message("just in time"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal("just in time", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:1")]
    [Parity("callback:6")]
    [Parity("callback:7")]
    [Parity("rule:callback-type")]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(7)]
    public async Task SendResponseAsync_CallbackTypeNotAllowedForASlashCommand_Throws50035OnType(int type)
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var callback = type switch
        {
            1 => InteractionCallback.Pong,
            6 => InteractionCallback.DeferredModifyMessage,
            _ => (InteractionCallbackProperties)InteractionCallback.ModifyMessage(m => m.Content = "edited"),
        };
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i => refused = await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(callback, cancellationToken: Ct)),
                cancellationToken: Ct
            );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(refused!, "type")).Code);
        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(((InteractionCallbackType?)type, 50035), (rejected.Type, rejected.ErrorCode));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    [Parity("rule:callback-type")]
    public async Task SendResponseAsync_AutocompleteResultToAButton_Throws50035ListingTheComponentTypes()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var panel = await PanelAsync(
            discord,
            alice,
            channel,
            new ActionRowProperties([new ButtonProperties("ok", "OK", ButtonStyle.Primary)])
        );
        RestException? refused = null;

        var result = await discord
            .Interactions.Button("ok", alice, panel)
            .ExecuteAsync(
                async i =>
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Autocomplete([new("one", "1")]), cancellationToken: Ct)
                    ),
                cancellationToken: Ct
            );

        var error = Assert.Single(FieldErrors(refused!, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (4, 5, 6, 7, 9, 12)."), (error.Code, error.Message));
        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((InteractionCallbackType.Autocomplete, 50035), (rejected.Type, rejected.ErrorCode));
    }

    // M2-T-04: a list of one value is printed as a tuple with a trailing comma (FormValidation.FormatChoices, M1-03C; hypothesis, UR-041).
    [Theory]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    [Parity("rule:autocomplete")]
    [Parity("rule:callback-type")]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(9)]
    public async Task SendResponseAsync_CallbackOtherThan8ToAnAutocompletion_Throws50035ListingTheSingleType8(int type)
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        InteractionCallbackProperties callback = type switch
        {
            4 => InteractionCallback.Message("hi"),
            5 => InteractionCallback.DeferredMessage(),
            _ => InteractionCallback.Modal(
                new ModalProperties("form", "Form", [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))])
            ),
        };
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("airhorn", alice, channel)
            .Autocomplete("variant", "h")
            .ExecuteAsync(
                async i => refused = await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(callback, cancellationToken: Ct)),
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (refused!.StatusCode, refused.Error!.Code));
        var error = Assert.Single(FieldErrors(refused, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (8,)."), (error.Code, error.Message));
    }

    // M2-T-04: only PingAsync creates a ping (M5-02), so the endpoint that received it answers through the callback route, then with a PONG.
    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    [Parity("callback:1")]
    [Parity("rule:callback-type")]
    public async Task SendInteractionResponseAsync_MessageForAPing_Throws50035ListingTheSingleType1()
    {
        await using var discord = FakeDiscord.Create();
        RestException? refused = null;
        await using var app = await HttpBotTestSupport.StartHandwrittenAsync(discord, async (context, rest) =>
        {
            var body = await HttpBotTestSupport.ReadBodyAsync(context);
            var ping = (PingInteraction)HttpInteractionFactory.Create(body, (_, _, _, _, _) => throw new NotSupportedException(), rest);
            refused = await Assert.ThrowsAsync<RestException>(() =>
                rest.SendInteractionResponseAsync(ping.Id, ping.Token, InteractionCallback.Message("hi"), cancellationToken: Ct)
            );
            await rest.SendInteractionResponseAsync(ping.Id, ping.Token, InteractionCallback.Pong, cancellationToken: Ct);
            context.Response.StatusCode = StatusCodes.Status202Accepted;
        });
        using var http = app.GetTestClient();

        var result = await discord.Interactions.PingAsync(http, HttpBotTestSupport.EndpointUri, cancellationToken: Ct);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (refused!.StatusCode, refused.Error!.Code));
        var error = Assert.Single(FieldErrors(refused, "type"));
        Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (1,)."), (error.Code, error.Message));
        Assert.Equal((InteractionCallbackType.Pong, InteractionCallbackEntry.Rest), (result.Callback!.Type, result.Callback.Entry));
        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    public async Task SendResponseAsync_ContentLongerThan2000_Throws50035AndLeavesTheInteractionOpen()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message(new string('a', 2001)), cancellationToken: Ct)
                    );
                    Assert.Null(await i.SendResponseAsync(InteractionCallback.Message("short"), cancellationToken: Ct));
                },
                cancellationToken: Ct
            );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(refused!, "data", "content")).Code);

        // A structural refusal never reaches the state: the interaction is still open for the next response.
        Assert.Equal("short", result.Response!.Content);
        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50006")]
    public async Task SendResponseAsync_EmptyMessageCallback_Throws50006()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message(new InteractionMessageProperties()), cancellationToken: Ct)
                    ),
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.BadRequest, 50006), (refused!.StatusCode, refused.Error!.Code));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50109")]
    public async Task SendRequestAsync_BodyIsNotJson_Answers50109()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        RestException? refused = null;

        await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json("{not json");
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/{i.Id}/{i.Token}/callback", cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.BadRequest, 50109), (refused!.StatusCode, refused.Error!.Code));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    public async Task SendRequestAsync_InteractionIdIsNotASnowflake_Answers50035OnInteractionId()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var body = Json("""{"type":1}""");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/abc/token/callback", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "interaction_id")).Code);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    public async Task SendRequestAsync_TypeIsMissing_Answers50035OnType()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var body = Json("{}");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/1/token/callback", cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "type")).Code);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendResponseAsync_InterceptedCallbackRoute_IsReportedAsARejectedCallbackTimedAtTheRecording()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;
        using var interception = discord.Rest.Intercept(CallbackRoute, RestEffect.Error(HttpStatusCode.BadGateway));
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct)
                    );

                    // The refusal was recorded one second after the creation: the time that passes afterwards does not move it.
                    clock.Advance(TimeSpan.FromSeconds(10));
                },
                cancellationToken: Ct
            );

        Assert.Equal(HttpStatusCode.BadGateway, refused!.StatusCode);
        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            (InteractionCallbackType.Message, HttpStatusCode.BadGateway, InteractionCallbackEntry.Rest),
            (rejected.Type, rejected.StatusCode, rejected.Entry)
        );
        Assert.Equal(TimeSpan.FromSeconds(1), rejected.Elapsed);
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("rule:3s-deadline")]
    [Parity("10062")]
    public async Task SendResponseAsync_RefusedByTheStateThenTimePasses_KeepsTheElapsedTimeOfTheRule()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("slow", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    clock.Advance(TimeSpan.FromSeconds(3));
                    await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message("too late"), cancellationToken: Ct)
                    );
                    clock.Advance(TimeSpan.FromSeconds(10));
                },
                cancellationToken: Ct
            );

        // The elapsed time is paired with the attempt by its key, not read again when the picture is taken (here 13 s after the creation).
        var missed = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(10062, missed.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(3), missed.Elapsed);

        // A second picture, taken later still, gives the same value.
        using var rest = discord.CreateRestClient();
        Assert.Equal(
            TimeSpan.FromSeconds(3),
            Assert.Single(discord.Interactions.TakeResult(result.InteractionId, rest).RejectedCallbacks).Elapsed
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-gateway-transport")]
    public async Task SendInteractionResponseAsync_ClientWithoutToken_IsAccepted()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var anonymous = discord.CreateAnonymousRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                    Assert.Null(
                        await anonymous.SendInteractionResponseAsync(
                            i.Id,
                            i.Token,
                            InteractionCallback.Message("anonymous"),
                            cancellationToken: Ct
                        )
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.ShouldHaveRequestedOnce(CallbackRoute).StatusCode);
        Assert.Equal("anonymous", result.Response!.Content);
        Assert.Empty(result.RejectedCallbacks);
    }

    [Theory]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    [Parity("callback:5")]
    [Parity("10003")]
    [InlineData(4)]
    [InlineData(5)]
    public async Task SendResponseAsync_ChannelDeletedBeforeTheResponse_Throws10003AndCreatesNothing(int type)
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var callback = type == 4 ? InteractionCallback.Message("hi") : InteractionCallback.DeferredMessage();
        RestException? refused = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                async i =>
                {
                    await rest.DeleteChannelAsync(channel, cancellationToken: Ct);
                    refused = await Assert.ThrowsAsync<RestException>(() => i.SendResponseAsync(callback, cancellationToken: Ct));
                },
                cancellationToken: Ct
            );

        Assert.Equal((HttpStatusCode.NotFound, 10003), (refused!.StatusCode, refused.Error!.Code));
        Assert.Null(result.Callback);
        Assert.Null(result.Response);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(
            ((InteractionCallbackType?)type, HttpStatusCode.NotFound, 10003, InteractionCallbackEntry.Rest),
            (rejected.Type, rejected.StatusCode, rejected.ErrorCode, rejected.Entry)
        );
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("50035")]
    public async Task SendRequestAsync_WithResponseIsNotABoolean_Answers50035OnWithResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var body = Json("""{"type":1}""");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, body, $"/interactions/1/token/callback", "?with_response=maybe", cancellationToken: Ct)
        );

        // Extrapolated from GET /guilds/{id}?with_counts=maybe, observed on Discord on 2026-12-03 (UR-004, second run).
        Assert.Equal("BOOLEAN_TYPE_CONVERT", Assert.Single(FieldErrors(exception, "with_response")).Code);
    }
}
