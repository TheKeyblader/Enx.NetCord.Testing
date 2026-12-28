using System.Globalization;
using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The token-scoped routes of an interaction (M2-03; ADR 0007, § 3 and 5; amendment 07B, § 1 to 4): followups, original response and messages
/// of the interaction, driven through the real NetCord <see cref="Interaction"/> aliases (<c>SendFollowupMessageAsync</c>,
/// <c>GetResponseAsync</c>, <c>ModifyResponseAsync</c>…), which call <c>/webhooks/{application_id}/{interaction_token}…</c>.
/// </summary>
public sealed class InteractionWebhookRouteTests
{
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetOriginalRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string DeleteOriginalRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string GetMessageRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteMessageRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (FakeDiscord Discord, SeededGuild Guild, SeededTextChannel Channel, ulong Alice) Seed(FakeDiscordOptions? options = null)
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, guild, general, alice);
    }

    // Runs a slash command whose handler sends the initial response, and keeps the NetCord interaction for the token routes.
    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionCallbackProperties callback
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(callback, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, kept);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static void AssertError(RestException exception, HttpStatusCode status, int code)
    {
        Assert.Equal(status, exception.StatusCode);
        Assert.Equal(code, exception.Error!.Code);
    }

    // ----- Followups --------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    public async Task SendFollowupMessageAsync_AfterAResponse_CreatesAChannelMessageListedInFollowups()
    {
        var (discord, guild, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        Drain(subscription);

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = $"more for <@{alice}>", Embeds = [new EmbedProperties { Title = "card" }] },
            cancellationToken: Ct
        );

        Assert.Equal($"more for <@{alice}>", followup.Content);
        Assert.Equal(discord.ApplicationId, followup.Author.Id);
        Assert.Equal(MessageType.ApplicationCommand, followup.Type);
        Assert.Equal(alice, Assert.Single(followup.MentionedUsers).Id);
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.ShouldHaveRequestedOnce(ExecuteRoute).StatusCode);

        var result = discord.Interactions.GetResult(first.InteractionId);
        Assert.Equal(followup.Id, Assert.Single(result.Followups).Id);
        Assert.Equal("card", Assert.Single(result.Followups[0].Embeds).Title);
        Assert.Equal("pong", result.Response!.Content);

        // A real message of the channel, published as MESSAGE_CREATE material.
        Assert.Equal(followup.Content, (await rest.GetMessageAsync(channel.Id, followup.Id, cancellationToken: Ct)).Content);
        var created = Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal((followup.Id, (ulong?)guild.Id), (created.Message.Id, created.Message.GuildId));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    [Parity("rule:ephemeral")]
    public async Task SendFollowupMessageAsync_EphemeralFlag_KeepsTheFollowupOutOfTheChannel()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral },
            cancellationToken: Ct
        );

        Assert.True(followup.Flags.HasFlag(MessageFlags.Ephemeral));
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel.Id, followup.Id, cancellationToken: Ct));
        AssertError(unknown, HttpStatusCode.NotFound, 10008);
        Assert.Equal(["pong"], (await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct)).Select(m => m.Content));

        // Read back through the token, and in the result, as the invoking user sees it.
        Assert.Equal("secret", (await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)).Content);
        Assert.True(Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Flags.HasFlag(MessageFlags.Ephemeral));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followup-after-defer")]
    public async Task SendFollowupMessageAsync_FirstAfterADefer_CompletesTheLoadingResponseWithoutCreatingAMessage()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (deferred, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.DeferredMessage());
        var loadingId = deferred.Response!.Id;

        // The ephemeral flag is ignored: the state of an existing message cannot change (receiving-and-responding.mdx:479).
        var completed = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "done", Flags = MessageFlags.Ephemeral },
            cancellationToken: Ct
        );
        var second = await interaction.SendFollowupMessageAsync("and more", cancellationToken: Ct);

        Assert.Equal(loadingId, completed.Id);
        Assert.Equal("done", completed.Content);
        Assert.False(completed.Flags.HasFlag(MessageFlags.Loading));
        Assert.False(completed.Flags.HasFlag(MessageFlags.Ephemeral));
        Assert.NotEqual(loadingId, second.Id);

        var result = discord.Interactions.GetResult(deferred.InteractionId);
        Assert.Equal(("done", loadingId), (result.Response!.Content, result.Response.Id));
        Assert.Equal(second.Id, Assert.Single(result.Followups).Id);
        Assert.Equal(["and more", "done"], (await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct)).Select(m => m.Content));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followup-after-defer")]
    [Parity("rule:ephemeral")]
    public async Task SendFollowupMessageAsync_FirstAfterAnEphemeralDefer_KeepsTheResponseEphemeral()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (deferred, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.DeferredMessage(MessageFlags.Ephemeral)
        );

        var completed = await interaction.SendFollowupMessageAsync("only you", cancellationToken: Ct);

        Assert.Equal(deferred.Response!.Id, completed.Id);
        Assert.Equal(MessageFlags.Ephemeral, completed.Flags);
        Assert.Empty(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:unacked-token")]
    [Parity("10015")]
    public async Task SendFollowupMessageAsync_BeforeTheInitialResponse_Returns10015()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel.Id)
            .ExecuteAsync(
                async i =>
                {
                    var early = await Assert.ThrowsAsync<RestException>(() => i.SendFollowupMessageAsync("early", cancellationToken: Ct));
                    AssertError(early, HttpStatusCode.NotFound, 10015);
                    var original = await Assert.ThrowsAsync<RestException>(() => i.GetResponseAsync(cancellationToken: Ct));
                    AssertError(original, HttpStatusCode.NotFound, 10015);
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
        Assert.Empty(result.Followups);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(GetOriginalRoute)]
    [Parity("rule:token-15min")]
    [Parity("50027")]
    public async Task SendFollowupMessageAsync_FifteenMinutesAfterTheInteraction_Returns50027()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        var (discord, _, channel, alice) = Seed(new FakeDiscordOptions { TimeProvider = clock });
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromMilliseconds(1));
        await interaction.SendFollowupMessageAsync("just in time", cancellationToken: Ct);

        // The bound is exclusive: 15 minutes exactly is too late (ADR 0007, § 5).
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var late = await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("too late", cancellationToken: Ct));
        AssertError(late, HttpStatusCode.Unauthorized, 50027);
        var read = await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct));
        AssertError(read, HttpStatusCode.Unauthorized, 50027);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50027")]
    public async Task SendInteractionFollowupMessageAsync_TokenNeverIssued_Returns50027()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", "hi", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.Unauthorized, 50027);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(GetOriginalRoute)]
    [Parity("10015")]
    public async Task TokenRoutes_WebhookIdThatIsNotTheApplication_Return10015()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        // Not the application: the ID names an incoming webhook, and none has this one.
        var send = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(424242, interaction.Token, "hi", cancellationToken: Ct)
        );
        var read = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetInteractionResponseAsync(424242, interaction.Token, cancellationToken: Ct)
        );

        AssertError(send, HttpStatusCode.NotFound, 10015);
        AssertError(read, HttpStatusCode.NotFound, 10015);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50035")]
    public async Task SendFollowupMessageAsync_ContentTooLong_Returns50035AndCreatesNothing()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync(new string('a', 2001), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "content")).Code);
        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50035")]
    public async Task SendFollowupMessage_ParseAndListOfTheSameKind_Returns50035ParseExclusive()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        using var body = Json(
            """{"content":"hi","allowed_mentions":{"parse":["users"],"users":["USER"]}}""".Replace(
                "USER",
                alice.ToString(CultureInfo.InvariantCulture),
                StringComparison.Ordinal
            )
        );

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Post,
                body,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE", Assert.Single(FieldErrors(exception, "allowed_mentions")).Code);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task SendRequest_FollowupWithANumericContent_StoresItsText()
    {
        // Extrapolated from the edit of a channel message, observed on Discord (UR-011, step 10).
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        using var body = Json("""{"content":123}""");

        await using (
            var stream = await rest.SendRequestAsync(
                HttpMethod.Post,
                body,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}",
                cancellationToken: Ct
            )
        ) { }

        Assert.Equal("123", Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Content);
    }

    [Fact]
    [Parity("POST /interactions/{interaction_id}/{interaction_token}/callback")]
    [Parity(EditOriginalRoute)]
    public async Task SendRequest_CallbackThenEditWithANumericContent_StoresItsText()
    {
        // Extrapolated from the edit of a channel message, observed on Discord (UR-011, step 10).
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        string? answered = null;

        var result = await discord
            .Interactions.SlashCommand("ping", alice, channel.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var callback = Json("""{"type":4,"data":{"content":123}}""");
                    await using (
                        var stream = await rest.SendRequestAsync(
                            HttpMethod.Post,
                            callback,
                            $"/interactions/{i.Id}/{i.Token}/callback",
                            cancellationToken: Ct
                        )
                    ) { }

                    answered = (await i.GetResponseAsync(cancellationToken: Ct)).Content;

                    using var edit = Json("""{"content":456}""");
                    await using var edited = await rest.SendRequestAsync(
                        HttpMethod.Patch,
                        edit,
                        $"/webhooks/{discord.ApplicationId}/{i.Token}/messages/@original",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal("123", answered);
        Assert.Equal("456", discord.Interactions.GetResult(result.InteractionId).Response!.Content);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [Parity("50035")]
    [InlineData("wait")]
    [InlineData("with_components")]
    public async Task SendRequest_ExecuteWebhookWithAQueryBooleanThatIsNotABoolean_Returns50035BooleanTypeConvert(string parameter)
    {
        // Extrapolated from GET /guilds/{id}?with_counts=maybe, observed on Discord on 2026-12-03 (UR-004, second run).
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        using var body = Json("""{"content":"hi"}""");

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Post,
                body,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}",
                $"?{parameter}=maybe",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var error = Assert.Single(FieldErrors(exception, parameter));
        Assert.Equal(("BOOLEAN_TYPE_CONVERT", "Must be either true or false."), (error.Code, error.Message));
        Assert.Empty(discord.Interactions.GetResult(interaction.Id).Followups);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    public async Task SendFollowupMessage_UnsupportedWebhookFieldsOutOfBounds_AreIgnoredNotRefused()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var json = """{"content":"hi","username":"NAME","avatar_url":"","thread_name":"THREAD","applied_tags":["1","2","3","4","5","6"]}"""
            .Replace("NAME", new string('n', 200), StringComparison.Ordinal)
            .Replace("THREAD", new string('t', 200), StringComparison.Ordinal);
        using var body = Json(json);

        // wait=false and thread_id are not supported by followups either: the message is still returned (wait is always true, l. 477).
        await using (
            var stream = await rest.SendRequestAsync(
                HttpMethod.Post,
                body,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}",
                "?wait=false&thread_id=1",
                cancellationToken: Ct
            )
        ) { }

        Assert.Equal(HttpStatusCode.OK, discord.Recorded.ShouldHaveRequestedOnce(ExecuteRoute).StatusCode);
        var followup = Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups);
        Assert.Equal(("hi", channel.Id, discord.ApplicationId), (followup.Content, followup.ChannelId, followup.Author.Id));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50006")]
    public async Task SendFollowupMessageAsync_NothingToShow_Returns50006()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.SendFollowupMessageAsync(new InteractionMessageProperties(), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task SendInteractionFollowupMessageAsync_AnonymousCaller_IsAccepted()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var anonymous = discord.CreateAnonymousRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var followup = await anonymous.SendInteractionFollowupMessageAsync(
            discord.ApplicationId,
            interaction.Token,
            "no bot token",
            cancellationToken: Ct
        );

        Assert.Equal(followup.Id, Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Id);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    public async Task SendFollowupMessageAsync_BotRemovedFromTheGuildBySeed_IsStillAccepted()
    {
        var (discord, guild, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        // Amendment 04F: the token routes act in the scope of the interaction and do not check the bot's membership.
        guild.RemoveMember(discord.ApplicationId);
        var hidden = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetMessageAsync(channel.Id, first.Response!.Id, cancellationToken: Ct)
        );
        AssertError(hidden, HttpStatusCode.Forbidden, 50001);

        var followup = await interaction.SendFollowupMessageAsync("still here", cancellationToken: Ct);

        Assert.Equal("still here", followup.Content);
        Assert.Equal("pong", (await interaction.GetResponseAsync(cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(GetOriginalRoute)]
    [Parity(GetMessageRoute)]
    [Parity("rule:ephemeral")]
    [Parity("10003")]
    [Parity("10008")]
    public async Task TokenRoutes_AfterTheChannelWasDeleted_Return10008ForMessagesAnd10003ForAFollowup()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "closing", Flags = MessageFlags.Ephemeral })
        );
        var followup = await interaction.SendFollowupMessageAsync("bye", cancellationToken: Ct);

        await rest.DeleteChannelAsync(channel.Id, cancellationToken: Ct);

        // Hypotheses UR-043 (amendment 07B, § 4): the messages left with their channel.
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.ModifyResponseAsync(m => m.Content = "x", cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("late", cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10003
        );

        var after = discord.Interactions.GetResult(first.InteractionId);
        Assert.NotNull(after.Callback);
        Assert.Null(after.Response);
        Assert.Empty(after.Followups);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followup-after-defer")]
    [Parity("10003")]
    public async Task SendFollowupMessageAsync_AfterADeferWhoseChannelWasDeleted_Returns10003()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.DeferredMessage());

        await rest.DeleteChannelAsync(channel.Id, cancellationToken: Ct);

        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.SendFollowupMessageAsync("done", cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10003
        );
    }

    // ----- Original response ------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(GetOriginalRoute)]
    [Parity("rule:original-response")]
    [Parity("rule:ephemeral")]
    public async Task GetResponseAsync_EphemeralResponse_ReadsItThroughTheToken()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral })
        );

        var response = await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal((first.Response!.Id, "secret"), (response.Id, response.Content));
        Assert.True(response.Flags.HasFlag(MessageFlags.Ephemeral));
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.ShouldHaveRequestedOnce(GetOriginalRoute).StatusCode);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("rule:original-response")]
    [Parity("rule:followup-after-defer")]
    public async Task ModifyResponseAsync_AfterADefer_FillsTheMessageAndRemovesLoading()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        var (deferred, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.DeferredMessage());
        Drain(subscription);

        var edited = await interaction.ModifyResponseAsync(
            m =>
            {
                m.Content = "ready";
                m.Embeds = [new EmbedProperties { Title = "report" }];
            },
            cancellationToken: Ct
        );

        Assert.Equal((deferred.Response!.Id, "ready"), (edited.Id, edited.Content));
        Assert.Equal(default, edited.Flags);
        Assert.NotNull(edited.EditedAt);
        Assert.Equal("report", Assert.Single(edited.Embeds).Title);
        Assert.Equal("ready", discord.Interactions.GetResult(deferred.InteractionId).Response!.Content);
        Assert.Equal(edited.Id, Assert.IsType<MessageEdited>(Assert.Single(Drain(subscription))).Message.Id);

        // Completed: the next followup creates a message.
        var followup = await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct);
        Assert.NotEqual(edited.Id, followup.Id);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("rule:ephemeral")]
    public async Task ModifyResponseAsync_EphemeralFlagRequested_DoesNotChangeTheEphemeralState()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("public"));

        var edited = await interaction.ModifyResponseAsync(
            m =>
            {
                m.Content = "still public";
                m.Flags = MessageFlags.Ephemeral | MessageFlags.SuppressEmbeds;
            },
            cancellationToken: Ct
        );

        Assert.Equal(MessageFlags.SuppressEmbeds, edited.Flags);
        Assert.Equal("still public", (await rest.GetMessageAsync(channel.Id, edited.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("50006")]
    public async Task ModifyResponseAsync_EmptiesTheMessage_Returns50006AndChangesNothing()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("keep me"));

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyResponseAsync(m => m.Content = string.Empty, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
        Assert.Equal("keep me", discord.Interactions.GetResult(first.InteractionId).Response!.Content);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("50035")]
    public async Task ModifyResponseAsync_ContentTooLong_Returns50035()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyResponseAsync(m => m.Content = new string('a', 2001), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "content")).Code);
    }

    [Theory]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [Parity("50035")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendRequest_EditListingAnUnknownAttachmentId_Returns50035AttachmentNotFoundAndChangesNothing(bool original)
    {
        // Extrapolated from the edit of a channel message, observed on Discord (UR-011, step 4.d).
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var target = original
            ? "@original"
            : (await interaction.SendFollowupMessageAsync("more", cancellationToken: Ct)).Id.ToString(CultureInfo.InvariantCulture);
        using var body = Json("""{"content":"changed","attachments":[{"id":"424242"}]}""");

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Patch,
                body,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{target}",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        var error = Assert.Single(FieldErrors(exception, "attachments", "0"));
        Assert.Equal(("ATTACHMENT_NOT_FOUND", "Attachment data not found"), (error.Code, error.Message));
        var result = discord.Interactions.GetResult(first.InteractionId);
        Assert.Equal("pong", result.Response!.Content);
        Assert.All(result.Followups, followup => Assert.Equal("more", followup.Content));
    }

    [Fact]
    [Parity(DeleteOriginalRoute)]
    [Parity("rule:original-response")]
    public async Task DeleteResponseAsync_PublicResponse_RemovesItFromTheChannelAndTheResult()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        Drain(subscription);

        await interaction.DeleteResponseAsync(cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.ShouldHaveRequestedOnce(DeleteOriginalRoute).StatusCode);
        var after = discord.Interactions.GetResult(first.InteractionId);
        Assert.NotNull(after.Callback);
        Assert.Null(after.Response);
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        Assert.Empty(await rest.GetMessagesAsync(channel.Id).ToListAsync(Ct));
        var deleted = Assert.IsType<MessageDeleted>(Assert.Single(Drain(subscription)));
        Assert.Equal((first.Response!.Id, false), (deleted.MessageId, deleted.IsEphemeral));
    }

    [Fact]
    [Parity(DeleteOriginalRoute)]
    [Parity("GET /channels/{channel_id}")]
    public async Task DeleteResponseAsync_PinnedResponse_KeepsTheLastPinOfTheChannel()
    {
        // UR-143 (extrapolated from the single deletion), as for the other ways to delete a pinned message.
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        // The response to a command cannot be pinned here (type 20): a press on a button answers with a default message.
        var (panel, _) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = "panel",
                    Components =
                    [
                        new ActionRowProperties([new ButtonProperties("confirm", "Confirm", global::NetCord.ButtonStyle.Success)]),
                    ],
                }
            )
        );
        Interaction interaction = null!;
        var pressed = await discord
            .Interactions.Button("confirm", alice, panel.Response!.Id)
            .ExecuteAsync(
                i =>
                {
                    interaction = i;
                    return i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        await rest.PinMessageAsync(channel.Id, pressed.Response!.Id, cancellationToken: Ct);
        var pinnedAt = discord.State.FindChannel(channel.Id)?.LastPinTimestamp;
        Assert.NotNull(pinnedAt);
        using var subscription = discord.State.SubscribeGateway();

        await interaction.DeleteResponseAsync(cancellationToken: Ct);

        Assert.Equal(pinnedAt, discord.State.FindChannel(channel.Id)?.LastPinTimestamp);
        Assert.Empty(Drain(subscription).OfType<ChannelPinsUpdated>());
    }

    [Fact]
    [Parity(DeleteOriginalRoute)]
    [Parity("rule:ephemeral")]
    public async Task DeleteResponseAsync_EphemeralResponse_PublishesADeletionMarkedEphemeral()
    {
        var (discord, guild, channel, alice) = Seed();
        await using var _ = discord;
        using var subscription = discord.State.SubscribeGateway();
        var (first, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Message(new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral })
        );
        Drain(subscription);

        await interaction.DeleteResponseAsync(cancellationToken: Ct);

        var deleted = Assert.IsType<MessageDeleted>(Assert.Single(Drain(subscription)));
        Assert.Equal(
            (first.Response!.Id, channel.Id, (ulong?)guild.Id, true),
            (deleted.MessageId, deleted.ChannelId, deleted.GuildId, deleted.IsEphemeral)
        );
        Assert.Null(discord.Interactions.GetResult(first.InteractionId).Response);
    }

    [Fact]
    [Parity(GetOriginalRoute)]
    [Parity("10008")]
    public async Task GetResponseAsync_AfterAModalCallback_Returns10008()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(
            discord,
            alice,
            channel.Id,
            InteractionCallback.Modal(
                new ModalProperties(
                    "feedback",
                    "Your feedback",
                    [new LabelProperties("Name", new TextInputProperties("name", TextInputStyle.Short))]
                )
            )
        );

        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
    }

    // ----- Messages of the interaction ---------------------------------------------------------------------------------------------

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity(EditMessageRoute)]
    [Parity(DeleteMessageRoute)]
    [Parity("rule:followups")]
    public async Task FollowupMessageRoutes_GetModifyDelete_ActOnTheFollowup()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));
        var followup = await interaction.SendFollowupMessageAsync("draft", cancellationToken: Ct);

        Assert.Equal("draft", (await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)).Content);
        var edited = await interaction.ModifyFollowupMessageAsync(followup.Id, m => m.Content = "final", cancellationToken: Ct);
        Assert.Equal(("final", followup.Id), (edited.Content, edited.Id));
        Assert.Equal("final", Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Content);

        await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);

        Assert.Empty(discord.Interactions.GetResult(first.InteractionId).Followups);
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channel.Id, followup.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.ShouldHaveRequestedOnce(DeleteMessageRoute).StatusCode);
    }

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity("rule:original-response")]
    public async Task GetFollowupMessageAsync_IdOfTheOriginalResponse_ReadsIt()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var original = await interaction.GetFollowupMessageAsync(first.Response!.Id, cancellationToken: Ct);

        Assert.Equal("pong", original.Content);
    }

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity(EditMessageRoute)]
    [Parity(DeleteMessageRoute)]
    [Parity("10008")]
    public async Task FollowupMessageRoutes_MessageOfAnotherInteractionOrOfTheChannel_Return10008()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        var (_, mine) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("mine"));
        var (_, other) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("other"));
        var othersFollowup = await other.SendFollowupMessageAsync("not yours", cancellationToken: Ct);
        var channelMessage = channel.Message("hello", alice);

        foreach (var messageId in new[] { othersFollowup.Id, channelMessage })
        {
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => mine.GetFollowupMessageAsync(messageId, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10008
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() =>
                    mine.ModifyFollowupMessageAsync(messageId, m => m.Content = "x", cancellationToken: Ct)
                ),
                HttpStatusCode.NotFound,
                10008
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => mine.DeleteFollowupMessageAsync(messageId, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10008
            );
        }

        Assert.Equal("not yours", (await other.GetFollowupMessageAsync(othersFollowup.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity("50035")]
    public async Task GetWebhookMessage_MessageIdNotASnowflake_Returns50035()
    {
        var (discord, _, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (_, interaction) = await RespondAsync(discord, alice, channel.Id, InteractionCallback.Message("pong"));

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Get,
                $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/{"abc"}",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Single(FieldErrors(exception, "message_id"));
    }
}
