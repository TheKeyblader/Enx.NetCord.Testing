using System.Net;
using Enx.NetCord.Testing.Tests.Rest.Polls;
using Microsoft.AspNetCore.TestHost;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.Http.HttpBotTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Polls.PollTestContext;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The polls an interaction creates, and the refusal to modify a message with a poll through an interaction (M4-REST-06C, ADR 0021, § 2 and
/// § 3). The refusal of an ephemeral poll, the poll an edit ignores and the scope of <c>520003</c> are hypotheses, to confirm with UR-233.
/// </summary>
public sealed class InteractionPollTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string FollowupRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private const string PollJson = """{"question":{"text":"Best?"},"answers":[{"poll_media":{"text":"A"}}],"duration":1}""";

    // What @everyone needs for the answer of an application of the user, in a guild that does not have it, to be forced ephemeral.
    private const Permissions WithoutExternalApps = (Permissions)1126971605503553 & ~Permissions.UseExternalApplications;

    private static InteractionMessageProperties PollMessage(MessageFlags? flags = null) => new() { Poll = Poll(), Flags = flags };

    private static Task<InteractionResult> SlashAsync(
        PollTestContext f,
        Func<Interaction, Task> handler,
        InteractionTransport transport = InteractionTransport.Gateway
    ) =>
        f
            .Discord.Interactions.SlashCommand("poll", f.Alice, f.General.Id)
            .ExecuteAsync(handler, new InteractionExecutionOptions { Transport = transport }, Ct);

    // Answers with a poll and returns the interaction, whose token still works.
    private static async Task<(Interaction Interaction, InteractionResult Result)> RespondAsync(
        PollTestContext f,
        InteractionCallbackProperties callback
    )
    {
        Interaction kept = null!;
        var result = await SlashAsync(f, i =>
        {
            kept = i;
            return i.SendResponseAsync(callback, cancellationToken: Ct);
        });
        return (kept, result);
    }

    private static Task<InteractionResult> ClickAsync(PollTestContext f, ulong messageId, Func<Interaction, Task> handler) =>
        f.Discord.Interactions.Button("close", f.Alice, messageId).ExecuteAsync(handler, cancellationToken: Ct);

    // A poll of the bot with a button, sent through the channel.
    private static Task<RestMessage> SendPanelAsync(PollTestContext f, ulong? channelId = null) =>
        f.Rest.SendMessageAsync(
            channelId ?? f.General.Id,
            new MessageProperties
            {
                Content = "Vote",
                Poll = Poll(),
                Components = [new ActionRowProperties([new ButtonProperties("close", "Close", ButtonStyle.Primary)])],
            },
            cancellationToken: Ct
        );

    [Theory]
    [Parity("callback:4")]
    [Parity(CallbackRoute)]
    [Parity("harness:direct-http-transport")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_MessageCallbackWithAPoll_CreatesAnOpenPollOfTheBot(InteractionTransport transport)
    {
        await using var f = PollTestContext.Create();

        var result = await SlashAsync(
            f,
            i => i.SendResponseAsync(InteractionCallback.Message(PollMessage()), cancellationToken: Ct),
            transport
        );

        var poll = result.Response!.Poll!;
        Assert.Equal("Best?", poll.Question.Text);
        Assert.Equal([1, 2], poll.Answers.Select(answer => answer.AnswerId));
        Assert.Equal(Start.AddHours(1), poll.ExpiresAt);
        Assert.False(poll.Results!.IsFinalized);
        Assert.Equal(f.BotId, result.Response.Author.Id);
        Assert.NotNull((await f.GetAsync(result.Response.Id)).Poll);
        Assert.Equal([result.Response.Id], f.Discord.State.FindOpenPolls());
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("harness:gateway-dispatch")]
    public async Task DispatchAsync_MessageCallbackWithAPoll_CreatesIt()
    {
        await using var f = PollTestContext.Create();
        var client = await f.ConnectAsync();
        client.InteractionCreate += async i => await i.SendResponseAsync(InteractionCallback.Message(PollMessage()), cancellationToken: Ct);

        var dispatched = await f.Discord.Interactions.SlashCommand("poll", f.Alice, f.General.Id).DispatchAsync(Ct);
        var result = await f.Discord.Interactions.WaitForAsync(dispatched.InteractionId, r => r.Response is not null, Ct);

        Assert.NotNull(result.Response!.Poll);
        Assert.Equal([result.Response.Id], f.Discord.State.FindOpenPolls());
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("hosting:http-interactions")]
    public async Task PostAsync_InlineResponseWithAPoll_CreatesIt()
    {
        await using var f = PollTestContext.Create();
        await using var app = await StartAsync(f.Discord, i => i.SendResponseAsync(InteractionCallback.Message(PollMessage())));
        using var http = app.GetTestClient();

        var result = await f
            .Discord.Interactions.SlashCommand("poll", f.Alice, f.General.Id)
            .PostAsync(http, EndpointUri, cancellationToken: Ct);

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        Assert.NotNull(result.Response!.Poll);
        Assert.Equal([result.Response.Id], f.Discord.State.FindOpenPolls());
    }

    [Theory]
    [Parity("callback:5")]
    [Parity("rule:followups")]
    [Parity("rule:followup-after-defer")]
    [Parity(FollowupRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendFollowupMessageAsync_WithAPoll_CreatesIt(bool deferred)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(
            f,
            deferred ? InteractionCallback.DeferredMessage() : InteractionCallback.Message("pong")
        );
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        var followup = await interaction.SendFollowupMessageAsync(PollMessage(), cancellationToken: Ct);

        // The poll starts when it is written, not when the interaction was answered.
        Assert.Equal(Start.AddMinutes(5).AddHours(1), followup.Poll!.ExpiresAt);
        Assert.Equal([followup.Id], f.Discord.State.FindOpenPolls());
        var result = f.Discord.Interactions.GetResult(interaction.Id);
        Assert.NotNull((deferred ? result.Response! : Assert.Single(result.Followups)).Poll);
    }

    [Fact]
    [Parity("callback:5")]
    [Parity(EditOriginalRoute)]
    public async Task ModifyOriginal_OfADeferredResponseWithAPoll_AddsIt()
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(f, InteractionCallback.DeferredMessage());

        // NetCord's MessageOptions has no poll: the body is written raw.
        using var edited = await SendRawAsync(
            f.Rest,
            HttpMethod.Patch,
            $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
            $$"""{"poll":{{PollJson}}}"""
        );

        Assert.Equal("Best?", edited.RootElement.GetProperty("poll").GetProperty("question").GetProperty("text").GetString());
        var response = f.Discord.Interactions.GetResult(interaction.Id).Response!;
        Assert.NotNull(response.Poll);
        Assert.False(response.Flags.HasFlag(MessageFlags.Loading));
        Assert.Equal([response.Id], f.Discord.State.FindOpenPolls());
    }

    // An edit through the channel does not answer the interaction: the response is still loading, so still a deferred one (webhook.mdx).
    [Theory]
    [Parity("callback:5")]
    [Parity("rule:followup-after-defer")]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteADeferredResponse_EditedThroughTheChannelBefore_StillAddsThePoll(bool original)
    {
        await using var f = PollTestContext.Create();
        var (interaction, deferred) = await RespondAsync(f, InteractionCallback.DeferredMessage());
        await f.Rest.ModifyMessageAsync(f.General.Id, deferred.Response!.Id, m => m.Content = "Thinking", cancellationToken: Ct);

        var json = $$"""{"poll":{{PollJson}}}""";
        using var _ = original
            ? await SendRawAsync(f.Rest, HttpMethod.Patch, $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original", json)
            : await SendRawAsync(f.Rest, HttpMethod.Post, $"/webhooks/{f.BotId}/{interaction.Token}", json);

        var completed = await f.GetAsync(deferred.Response.Id);
        Assert.NotNull(completed.Poll);
        Assert.False(completed.Flags.HasFlag(MessageFlags.Loading));
        Assert.Equal([completed.Id], f.Discord.State.FindOpenPolls());
    }

    // The body does not say that the message is Components V2: only the state knows.
    [Theory]
    [Parity("callback:5")]
    [Parity("component:validation")]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteADeferredResponse_MadeComponentsV2ThroughTheChannel_RefusesThePoll(bool original)
    {
        await using var f = PollTestContext.Create();
        var (interaction, deferred) = await RespondAsync(f, InteractionCallback.DeferredMessage());
        await f.Rest.ModifyMessageAsync(
            f.General.Id,
            deferred.Response!.Id,
            m =>
            {
                m.Flags = MessageFlags.IsComponentsV2;
                m.Components = [new TextDisplayProperties("v2")];
            },
            cancellationToken: Ct
        );
        var json = $$"""{"poll":{{PollJson}}}""";

        var error = original
            ? await SendRawFailingAsync(f.Rest, HttpMethod.Patch, $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original", json)
            : await SendRawFailingAsync(f.Rest, HttpMethod.Post, $"/webhooks/{f.BotId}/{interaction.Token}", json);

        AssertError(error, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2", Assert.Single(FieldErrors(error, "poll")).Code);
        var pending = await f.GetAsync(deferred.Response.Id);
        Assert.Null(pending.Poll);
        Assert.Single(pending.Components);
        Assert.True(pending.Flags.HasFlag(MessageFlags.Loading));
    }

    // The followup edits the pending message, so its content is judged against the flag that only the state knows.
    [Fact]
    [Parity("callback:5")]
    [Parity("component:validation")]
    [Parity(FollowupRoute)]
    public async Task CompleteADeferredResponse_MadeComponentsV2ThroughTheChannel_RefusesTheContentOfAFollowup()
    {
        await using var f = PollTestContext.Create();
        var (interaction, deferred) = await RespondAsync(f, InteractionCallback.DeferredMessage());
        var before = await f.Rest.ModifyMessageAsync(
            f.General.Id,
            deferred.Response!.Id,
            m =>
            {
                m.Flags = MessageFlags.IsComponentsV2;
                m.Components = [new TextDisplayProperties("v2")];
            },
            cancellationToken: Ct
        );

        var error = await SendRawFailingAsync(f.Rest, HttpMethod.Post, $"/webhooks/{f.BotId}/{interaction.Token}", """{"content":"x"}""");

        AssertError(error, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2", Assert.Single(FieldErrors(error, "content")).Code);
        var pending = Assert.Single(await f.MessagesAsync());
        Assert.Empty(pending.Content);
        Assert.Single(pending.Components);
        Assert.Equal(before.EditedAt, pending.EditedAt);
        Assert.True(pending.Flags.HasFlag(MessageFlags.Loading));
        Assert.Empty(f.Discord.Interactions.GetResult(interaction.Id).Followups);
    }

    // Hypothesis P4 (UR-233): "Polls can only be added when editing a deferred interaction response"; the refusal of the others is not described.
    [Theory]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyOriginal_OfAShownResponseWithAPoll_IgnoresIt(bool deferred)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(
            f,
            deferred ? InteractionCallback.DeferredMessage() : InteractionCallback.Message("pong")
        );
        if (deferred)
        {
            await interaction.ModifyResponseAsync(m => m.Content = "loaded", cancellationToken: Ct);
        }

        using var edited = await SendRawAsync(
            f.Rest,
            HttpMethod.Patch,
            $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
            $$"""{"content":"new","poll":{{PollJson}}}"""
        );

        Assert.Equal("new", edited.RootElement.GetProperty("content").GetString());
        Assert.False(edited.RootElement.TryGetProperty("poll", out _));
        Assert.Empty(f.Discord.State.FindOpenPolls());
    }

    // An ignored poll shows nothing: it does not save the message from being empty.
    [Fact]
    [Parity(EditOriginalRoute)]
    public async Task ModifyOriginal_EmptyingAShownResponseWithAnIgnoredPoll_Is50006()
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(f, InteractionCallback.Message("pong"));

        var error = await SendRawFailingAsync(
            f.Rest,
            HttpMethod.Patch,
            $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
            $$"""{"content":"","poll":{{PollJson}}}"""
        );

        AssertError(error, HttpStatusCode.BadRequest, 50006);
    }

    [Fact]
    [Parity("callback:7")]
    public async Task UpdateMessage_WithAPoll_NeverAddsIt()
    {
        await using var f = PollTestContext.Create();
        var (_, panel) = await RespondAsync(
            f,
            InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = "Panel",
                    Components = [new ActionRowProperties([new ButtonProperties("close", "Close", ButtonStyle.Primary)])],
                }
            )
        );

        // The poll of the body is not even read: it has no answers.
        await ClickAsync(f, panel.Response!.Id, async i =>
        {
            using var content = Json("""{"type":7,"data":{"content":"new","poll":{"question":{"text":"Q"}}}}""");
            await using var _ = await f.Rest.SendRequestAsync(
                HttpMethod.Post,
                content,
                $"/interactions/{i.Id}/{i.Token}/callback",
                cancellationToken: Ct
            );
        });

        var message = await f.GetAsync(panel.Response.Id);
        Assert.Equal("new", message.Content);
        Assert.Null(message.Poll);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("50035")]
    public async Task SendResponseAsync_InvalidPoll_Is50035UnderData()
    {
        await using var f = PollTestContext.Create();
        RestException? error = null;

        var result = await SlashAsync(f, async i =>
            error = await Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(
                    InteractionCallback.Message(
                        new InteractionMessageProperties { Poll = new(new MessagePollMediaProperties { Text = "Q" }, []) }
                    ),
                    cancellationToken: Ct
                )
            )
        );

        AssertError(error!, HttpStatusCode.BadRequest, 50035);
        Assert.NotEmpty(FieldErrors(error!, "data", "poll", "answers"));
        Assert.Equal(50035, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [Parity("50035")]
    public async Task TokenRoutes_InvalidPoll_Is50035()
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(f, InteractionCallback.DeferredMessage());

        var followup = await SendRawFailingAsync(
            f.Rest,
            HttpMethod.Post,
            $"/webhooks/{f.BotId}/{interaction.Token}",
            """{"poll":{"question":{"text":"Q"},"answers":[]}}"""
        );
        var edit = await SendRawFailingAsync(
            f.Rest,
            HttpMethod.Patch,
            $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
            """{"poll":{"question":{"text":"Q"},"answers":[]}}"""
        );

        Assert.All([followup, edit], error =>
        {
            AssertError(error, HttpStatusCode.BadRequest, 50035);
            Assert.NotEmpty(FieldErrors(error, "poll", "answers"));
        });
        Assert.True(f.Discord.Interactions.GetResult(interaction.Id).Response!.Flags.HasFlag(MessageFlags.Loading));
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    [Parity("component:validation")]
    public async Task ModifyOriginal_ComponentsV2WithAPoll_Is50035AtThePoll()
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(f, InteractionCallback.DeferredMessage());

        var error = await SendRawFailingAsync(
            f.Rest,
            HttpMethod.Patch,
            $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
            $$"""{"flags":32768,"components":[{"type":10,"content":"v2"}],"poll":{{PollJson}}}"""
        );

        AssertError(error, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2", Assert.Single(FieldErrors(error, "poll")).Code);
        Assert.Empty(f.Discord.State.FindOpenPolls());
    }

    // Hypothesis P5 (UR-233): the refusal is reported by third parties; the field code is made up.
    [Theory]
    [Parity("callback:4")]
    [Parity("rule:ephemeral")]
    [InlineData(InteractionTransport.Gateway)]
    [InlineData(InteractionTransport.Http)]
    public async Task ExecuteAsync_EphemeralResponseWithAPoll_Is50035AndKept(InteractionTransport transport)
    {
        await using var f = PollTestContext.Create();
        RestException? error = null;

        var result = await SlashAsync(
            f,
            async i =>
            {
                try
                {
                    await i.SendResponseAsync(InteractionCallback.Message(PollMessage(MessageFlags.Ephemeral)), cancellationToken: Ct);
                }
                catch (RestException exception)
                {
                    error = exception;
                }
            },
            transport
        );

        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((HttpStatusCode.BadRequest, 50035), (rejected.StatusCode, rejected.ErrorCode));
        Assert.Null(result.Response);
        Assert.Empty(f.Discord.State.FindOpenPolls());
        if (transport == InteractionTransport.Gateway)
        {
            Assert.Equal("POLL_EPHEMERAL_NOT_ALLOWED", Assert.Single(FieldErrors(error!, "data", "poll")).Code);
        }
    }

    [Theory]
    [Parity("rule:ephemeral")]
    [Parity(FollowupRoute)]
    [Parity(EditOriginalRoute)]
    [InlineData("followup")]
    [InlineData("completing followup")]
    [InlineData("@original")]
    public async Task TokenRoutes_EphemeralMessageWithAPoll_Is50035AndWritesNothing(string way)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(
            f,
            way == "followup" ? InteractionCallback.Message("pong") : InteractionCallback.DeferredMessage(MessageFlags.Ephemeral)
        );

        var error =
            way == "@original"
                ? await SendRawFailingAsync(
                    f.Rest,
                    HttpMethod.Patch,
                    $"/webhooks/{f.BotId}/{interaction.Token}/messages/@original",
                    $$"""{"poll":{{PollJson}}}"""
                )
                : await Assert.ThrowsAsync<RestException>(() =>
                    interaction.SendFollowupMessageAsync(
                        PollMessage(way == "followup" ? MessageFlags.Ephemeral : null),
                        cancellationToken: Ct
                    )
                );

        AssertError(error, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("POLL_EPHEMERAL_NOT_ALLOWED", Assert.Single(FieldErrors(error, "poll")).Code);
        var result = f.Discord.Interactions.GetResult(interaction.Id);
        Assert.Empty(result.Followups);
        Assert.Equal(way != "followup", result.Response!.Flags.HasFlag(MessageFlags.Loading));
        Assert.Empty(f.Discord.State.FindOpenPolls());
    }

    // The state makes the answer ephemeral (M2-13E): the body cannot tell, so the refusal is that of the state.
    [Theory]
    [Parity("rule:ephemeral")]
    [Parity("callback:4")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ForcedEphemeralAnswerWithAPoll_Is50035(bool followup)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", ownerId: discord.Seed.User("bob"), withBot: false);
        guild.SetRolePermissions(guild.Id, WithoutExternalApps);
        var lobby = guild.TextChannel("lobby");
        RestException? error = null;

        var result = await discord
            .Interactions.SlashCommand("poll", guild.Member("alice"), lobby.Id)
            .WithUserInstall()
            .ExecuteAsync(
                async i =>
                {
                    if (followup)
                    {
                        await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                        error = await Assert.ThrowsAsync<RestException>(() =>
                            i.SendFollowupMessageAsync(PollMessage(), cancellationToken: Ct)
                        );
                        return;
                    }

                    error = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.Message(PollMessage()), cancellationToken: Ct)
                    );
                },
                cancellationToken: Ct
            );

        AssertError(error!, HttpStatusCode.BadRequest, 50035);
        string[] path = followup ? ["poll"] : ["data", "poll"];
        Assert.Equal("POLL_EPHEMERAL_NOT_ALLOWED", Assert.Single(FieldErrors(error!, path)).Code);
        Assert.Equal(followup ? 0 : 1, result.RejectedCallbacks.Count);
        Assert.Empty(result.Followups);
    }

    [Theory]
    [Parity("520003")]
    [Parity("rule:original-response")]
    [Parity(EditOriginalRoute)]
    [Parity(EditMessageRoute)]
    [InlineData("response")]
    [InlineData("completed response")]
    [InlineData("followup")]
    public async Task ModifyThroughTheToken_MessageWithAPoll_Is520003(string way)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(
            f,
            way switch
            {
                "response" => InteractionCallback.Message(PollMessage()),
                "completed response" => InteractionCallback.DeferredMessage(),
                _ => InteractionCallback.Message("pong"),
            }
        );
        var followup = way == "response" ? null : await interaction.SendFollowupMessageAsync(PollMessage(), cancellationToken: Ct);

        void Rename(MessageOptions message) => message.Content = "new";
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            way == "followup"
                ? interaction.ModifyFollowupMessageAsync(followup!.Id, Rename, cancellationToken: Ct)
                : interaction.ModifyResponseAsync(Rename, cancellationToken: Ct)
        );
        AssertError(refused, HttpStatusCode.BadRequest, 520003);

        // Any body: nothing, an unknown attachment (50035 on another message), an emptied message (50006), the same poll.
        var id = way == "followup" ? $"{followup!.Id}" : "@original";
        foreach (var json in new[] { "{}", """{"attachments":[{"id":"123"}]}""", """{"content":""}""", $$"""{"poll":{{PollJson}}}""" })
        {
            var error = await SendRawFailingAsync(f.Rest, HttpMethod.Patch, $"/webhooks/{f.BotId}/{interaction.Token}/messages/{id}", json);
            AssertError(error, HttpStatusCode.BadRequest, 520003);
        }
    }

    [Fact]
    [Parity("520003")]
    [Parity("callback:7")]
    [Parity(CallbackRoute)]
    public async Task UpdateMessage_MessageWithAPoll_Is520003AndTheInteractionCanStillBeAnswered()
    {
        await using var f = PollTestContext.Create();
        var panel = await SendPanelAsync(f);

        var result = await ClickAsync(f, panel.Id, async i =>
        {
            var error = await Assert.ThrowsAsync<RestException>(() =>
                i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "new"), cancellationToken: Ct)
            );
            AssertError(error, HttpStatusCode.BadRequest, 520003);
            await i.SendResponseAsync(InteractionCallback.Message("closed"), cancellationToken: Ct);
        });

        Assert.Equal(520003, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Equal("closed", result.Response!.Content);
        Assert.Equal("Vote", (await f.GetAsync(panel.Id)).Content);
    }

    // NetCord always sends data with a 7: the body is written raw.
    [Fact]
    [Parity("520003")]
    [Parity("callback:7")]
    [Parity(CallbackRoute)]
    public async Task UpdateMessage_WithoutDataOnAMessageWithAPoll_Is520003()
    {
        await using var f = PollTestContext.Create();
        var panel = await SendPanelAsync(f);

        var result = await ClickAsync(f, panel.Id, async i =>
        {
            var error = await SendRawFailingAsync(f.Rest, HttpMethod.Post, $"/interactions/{i.Id}/{i.Token}/callback", """{"type":7}""");
            AssertError(error, HttpStatusCode.BadRequest, 520003);
        });

        Assert.Equal(520003, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Null(result.Callback);
    }

    [Fact]
    [Parity("520003")]
    [Parity("callback:7")]
    [Parity("harness:direct-http-transport")]
    public async Task UpdateMessage_InlineOnAMessageWithAPoll_IsKeptAs520003()
    {
        await using var f = PollTestContext.Create();
        var panel = await SendPanelAsync(f);

        var result = await f
            .Discord.Interactions.Button("close", f.Alice, panel.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "new"), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = InteractionTransport.Http },
                Ct
            );

        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal((InteractionCallbackEntry.Inline, 520003), (rejected.Entry, rejected.ErrorCode));
        Assert.Null((await f.GetAsync(panel.Id)).EditedAt);
    }

    // A callback 6 modifies nothing: it is the edit that follows it which is refused.
    [Fact]
    [Parity("callback:6")]
    [Parity("520003")]
    [Parity("rule:original-response")]
    public async Task DeferredUpdateMessage_MessageWithAPoll_IsAcceptedThenItsEditIs520003()
    {
        await using var f = PollTestContext.Create();
        var panel = await SendPanelAsync(f);

        var result = await ClickAsync(f, panel.Id, async i =>
        {
            await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
            var error = await Assert.ThrowsAsync<RestException>(() => i.ModifyResponseAsync(m => m.Content = "new", cancellationToken: Ct));
            AssertError(error, HttpStatusCode.BadRequest, 520003);
        });

        Assert.Equal(InteractionCallbackType.DeferredModifyMessage, result.Callback!.Type);
        Assert.Empty(result.RejectedCallbacks);
        Assert.Equal(panel.Id, result.Response!.Id);
    }

    // Hypothesis P2 (UR-233): the refusal belongs to the message, whatever became of its thread (50083 for any other message).
    [Theory]
    [Parity("520003")]
    [Parity("callback:7")]
    [Parity(EditOriginalRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyMessage_WithAPollInAnArchivedThread_Is520003(bool throughTheToken)
    {
        await using var f = PollTestContext.Create();
        var thread = f.General.Thread("talk", f.Alice);
        var panel = await SendPanelAsync(f, thread.Id);
        RestException? error = null;

        await ClickAsync(f, panel.Id, async i =>
        {
            if (throughTheToken)
            {
                await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
            }

            await f.Rest.ModifyGuildChannelAsync(thread.Id, options => options.Archived = true, cancellationToken: Ct);
            error = await Assert.ThrowsAsync<RestException>(() =>
                throughTheToken
                    ? i.ModifyResponseAsync(m => m.Content = "new", cancellationToken: Ct)
                    : i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "new"), cancellationToken: Ct)
            );
        });

        AssertError(error!, HttpStatusCode.BadRequest, 520003);
    }

    [Theory]
    [Parity(ExpireKey)]
    [Parity("callback:4")]
    [Parity("rule:followups")]
    [InlineData("expire", false)]
    [InlineData("expire", true)]
    [InlineData("EndPoll", false)]
    [InlineData("due", false)]
    [InlineData("due", true)]
    public async Task EndOfAnInteractionPoll_AnyWay_ShowsItEndedAndAddsAnOrdinaryResultMessage(string way, bool followup)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(f, InteractionCallback.Message(followup ? "pong" : PollMessage()));
        var poll = followup
            ? (await interaction.SendFollowupMessageAsync(PollMessage(), cancellationToken: Ct)).Id
            : f.Discord.Interactions.GetResult(interaction.Id).Response!.Id;
        f.General.Vote(poll, 1, f.Alice);

        switch (way)
        {
            case "expire":
                await f.Rest.EndMessagePollAsync(f.General.Id, poll, cancellationToken: Ct);
                break;
            case "EndPoll":
                f.General.EndPoll(poll);
                break;
            default:
                f.Expire();
                break;
        }

        // Reading the interaction is enough to end a due poll.
        var result = f.Discord.Interactions.GetResult(interaction.Id);
        var ended = followup ? Assert.Single(result.Followups) : result.Response!;
        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Equal(1, Assert.Single(ended.Poll.Results.Answers).Count);
        Assert.Null(ended.EditedAt);
        Assert.Empty(f.Discord.State.FindOpenPolls());

        // An ordinary message of the bot, which is no part of the interaction (hypothesis P15, UR-233).
        var announced = (await f.MessagesAsync())[0];
        Assert.Equal((MessageType.PollResult, f.BotId), (announced.Type, announced.Author.Id));
        Assert.Equal(poll, announced.MessageReference!.MessageId);
        Assert.Null(announced.WebhookId);
        Assert.Null(announced.InteractionMetadata);
        Assert.Equal(followup ? 1 : 0, result.Followups.Count);
    }

    // DeleteInteractionWebhookMessage is the only removal of a message PollStateTests.OpenPolls_RemovedMessage_LeavesTheIndex does not cover.
    [Theory]
    [Parity("rule:original-response")]
    [Parity("rule:followups")]
    [InlineData("response")]
    [InlineData("completed response")]
    [InlineData("followup")]
    public async Task DeleteThroughTheToken_MessageWithAnOpenPoll_LeavesNothingToEnd(string way)
    {
        await using var f = PollTestContext.Create();
        var (interaction, _) = await RespondAsync(
            f,
            way switch
            {
                "response" => InteractionCallback.Message(PollMessage()),
                "completed response" => InteractionCallback.DeferredMessage(),
                _ => InteractionCallback.Message("pong"),
            }
        );
        if (way == "response")
        {
            await interaction.DeleteResponseAsync(cancellationToken: Ct);
        }
        else
        {
            var sent = await interaction.SendFollowupMessageAsync(PollMessage(), cancellationToken: Ct);
            Assert.Equal([sent.Id], f.Discord.State.FindOpenPolls());
            await (
                way == "followup"
                    ? interaction.DeleteFollowupMessageAsync(sent.Id, cancellationToken: Ct)
                    : interaction.DeleteResponseAsync(cancellationToken: Ct)
            );
        }

        Assert.Empty(f.Discord.State.FindOpenPolls());
        f.Expire();
        Assert.DoesNotContain(await f.MessagesAsync(), message => message.Type == MessageType.PollResult);
    }

    [Fact]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task ButtonClick_OnAMessageWithADuePoll_CarriesTheEndedPoll()
    {
        await using var f = PollTestContext.Create();
        var panel = await SendPanelAsync(f);
        f.Expire();
        MessagePoll? seen = null;

        await ClickAsync(f, panel.Id, i =>
        {
            seen = ((ButtonInteraction)i).Message.Poll;
            return i.SendResponseAsync(InteractionCallback.Message("too late"), cancellationToken: Ct);
        });

        Assert.True(seen!.Results!.IsFinalized);
    }
}
