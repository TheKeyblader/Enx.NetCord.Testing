using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The token-scoped routes of an interaction (<c>/webhooks/{webhook_id}/{webhook_token}…</c> with the application ID, M2-03) driven through
/// the real NetCord <see cref="Interaction"/> aliases, after an initial response sent by the <c>Gateway</c> transport (a REST call), with every
/// request and response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class InteractionWebhookConformanceTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetOriginalRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string DeleteOriginalRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string GetMessageRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteMessageRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(FakeDiscord Discord, Interaction Interaction)> RespondAsync(InteractionCallbackProperties callback)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        Interaction kept = null!;
        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(callback, cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (discord, kept);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task SendFollowupMessageAsync_AfterAResponse_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Content = "more", Embeds = [new EmbedProperties { Title = "card" }] },
            cancellationToken: Ct
        );

        Assert.Equal("more", followup.Content);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute);
    }

    // M2-05: the followup keeps its components, normalized as Discord answers them, and the edit replaces them; strict schema check.
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(EditMessageRoute)]
    public async Task SendFollowupMessageAsync_WithComponents_ConformsWithItsComponents()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties
            {
                Content = "pick",
                Components =
                [
                    new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)]),
                    new UserMenuProperties("who"),
                ],
            },
            cancellationToken: Ct
        );
        var edited = await interaction.ModifyFollowupMessageAsync(
            followup.Id,
            m => m.Components = [new ActionRowProperties([new ButtonProperties("b", "B", ButtonStyle.Danger) { Disabled = true }])],
            cancellationToken: Ct
        );

        Assert.Equal(2, followup.Components.Count);
        Assert.Single(edited.Components);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, EditMessageRoute);
    }

    // M4-REST-06C: the polls of a response, of a followup and of the result of either, and the refusal to edit one.
    [Fact]
    [Parity(CallbackRoute)]
    [Parity(ExecuteRoute)]
    [Parity(EditOriginalRoute)]
    [Parity("520003")]
    public async Task SendResponseAsync_AndFollowupWithAPoll_ConformAndRefuseAnEdit()
    {
        var poll = new MessagePollProperties(
            new MessagePollMediaProperties { Text = "Best?" },
            [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
        );
        var (discord, interaction) = await RespondAsync(
            InteractionCallback.Message(new InteractionMessageProperties { Content = "Vote", Poll = poll })
        );
        await using var _ = discord;

        var followup = await interaction.SendFollowupMessageAsync(new InteractionMessageProperties { Poll = poll }, cancellationToken: Ct);
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            interaction.ModifyResponseAsync(m => m.Content = "new", cancellationToken: Ct)
        );

        Assert.NotNull(followup.Poll);
        Assert.Equal(520003, refused.Error!.Code);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, EditOriginalRoute);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("10015")]
    public async Task SendFollowupMessageAsync_BeforeTheInitialResponse_Returns10015WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    var early = await Assert.ThrowsAsync<RestException>(() => i.SendFollowupMessageAsync("early", cancellationToken: Ct));
                    Assert.Equal(10015, early.Error!.Code);
                },
                cancellationToken: Ct
            );

        ContractAssert.Conforms(discord, ExecuteRoute);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50027")]
    public async Task SendInteractionFollowupMessageAsync_TokenNeverIssued_Returns50027WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendInteractionFollowupMessageAsync(discord.ApplicationId, "no-such-token", "hi", cancellationToken: Ct)
        );

        Assert.Equal(50027, exception.Error!.Code);
        ContractAssert.Conforms(discord, ExecuteRoute);
    }

    [Fact]
    [Parity(GetOriginalRoute)]
    public async Task GetResponseAsync_AfterAResponse_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        var response = await interaction.GetResponseAsync(cancellationToken: Ct);

        Assert.Equal("pong", response.Content);
        ContractAssert.Conforms(discord, CallbackRoute, GetOriginalRoute);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    public async Task ModifyResponseAsync_AfterADefer_ConformsToMessageResponse()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.DeferredMessage());
        await using var _ = discord;

        var edited = await interaction.ModifyResponseAsync(m => m.Content = "ready", cancellationToken: Ct);

        Assert.Equal("ready", edited.Content);
        ContractAssert.Conforms(discord, CallbackRoute, EditOriginalRoute);
    }

    [Fact]
    [Parity(DeleteOriginalRoute)]
    [Parity(GetOriginalRoute)]
    [Parity("10008")]
    public async Task DeleteResponseAsync_ThenRead_Returns204Then10008()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;

        await interaction.DeleteResponseAsync(cancellationToken: Ct);
        var gone = await Assert.ThrowsAsync<RestException>(() => interaction.GetResponseAsync(cancellationToken: Ct));

        Assert.Equal(10008, gone.Error!.Code);
        ContractAssert.Conforms(discord, CallbackRoute, DeleteOriginalRoute, GetOriginalRoute);
    }

    [Fact]
    [Parity(GetMessageRoute)]
    [Parity(EditMessageRoute)]
    [Parity(DeleteMessageRoute)]
    public async Task FollowupMessageRoutes_GetModifyDelete_ConformToTheContract()
    {
        var (discord, interaction) = await RespondAsync(InteractionCallback.Message("pong"));
        await using var _ = discord;
        var followup = await interaction.SendFollowupMessageAsync("draft", cancellationToken: Ct);

        Assert.Equal("draft", (await interaction.GetFollowupMessageAsync(followup.Id, cancellationToken: Ct)).Content);
        Assert.Equal(
            "final",
            (await interaction.ModifyFollowupMessageAsync(followup.Id, m => m.Content = "final", cancellationToken: Ct)).Content
        );
        await interaction.DeleteFollowupMessageAsync(followup.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, GetMessageRoute, EditMessageRoute, DeleteMessageRoute);
    }

    // M2-15: the three shapes of `interaction_metadata` (application command with its target user, message component, modal submit with its
    // triggering metadata) and the deprecated `interaction`, checked against the strict schema of every message route they appear on.
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(GetOriginalRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task MessageOfAnInteraction_AllThreeMetadataShapes_ConformToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        // Application command: a user command writes target_user, a command's response also writes the deprecated object.
        var command = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, bob)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("again", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        Assert.Equal(
            command.InteractionId,
            (await rest.GetMessageAsync(general.Id, command.Response!.Id, cancellationToken: Ct)).InteractionMetadata!.Id
        );

        // Message component, then the modal it opens (triggering_interaction_metadata).
        var panel = await discord
            .Interactions.SlashCommand("panel", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Panel",
                                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var opened = await discord
            .Interactions.Button("go", alice, panel.Response!.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "why",
                                "Why?",
                                [new LabelProperties("Reason", new TextInputProperties("reason", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var clicked = await discord
            .Interactions.Button("go", alice, panel.Response.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("clicked"), cancellationToken: Ct), cancellationToken: Ct);
        var submitted = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("reason", "x")
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("thanks"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("really", cancellationToken: Ct);
                    await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(InteractionType.MessageComponent, clicked.Response!.InteractionMetadata!.Type);
        Assert.Equal(opened.InteractionId, submitted.Response!.InteractionMetadata!.TriggeringInteractionMetadata!.Id);
        ContractAssert.Conforms(discord, CallbackRoute, ExecuteRoute, GetOriginalRoute, "GET /channels/{channel_id}/messages/{message_id}");
    }

    // M2-15B: the deprecated `interaction` object of a slash command response in a guild carries the partial member of the invoker, which the spec
    // does not declare (ContractExceptions: MessageInteractionResponse.member); the route read is the operation that exercises the exception.
    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_SlashCommandResponseInAGuild_ConformsWithThePartialMemberOfTheInvoker()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);

        var read = await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);

#pragma warning disable CS0618 // The deprecated `interaction` object is the point of the assertion.
        Assert.Equal(alice, read.Interaction!.User.Id);
#pragma warning restore CS0618
        var attempt = Assert.Single(discord.Recorded.Requests, r => r.Method == "GET");
        Assert.Equal(JsonValueKind.Object, attempt.ResponseBody!.Value.GetProperty("interaction").GetProperty("member").ValueKind);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    // M2-15B: the response to a message command (type 23) has a message_reference and a referenced_message (the target, then deleted: an explicit
    // null), the response to a component a message_reference only, both checked against the strict schema of the message routes.
    [Fact]
    [Parity(GetOriginalRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task MessageOfAnInteraction_ReferenceToTheTargetOrTheComponentMessage_ConformsToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);
        using var rest = discord.CreateRestClient();

        var command = await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Pick",
                                Components = [new ActionRowProperties([new ButtonProperties("pick", "Pick", ButtonStyle.Primary)])],
                            }
                        ),
                        cancellationToken: Ct
                    );
                    await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        var clicked = await discord
            .Interactions.Button("pick", alice, command.Response!.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("picked"), cancellationToken: Ct), cancellationToken: Ct);
        Assert.Equal(target, (await rest.GetMessageAsync(general.Id, command.Response.Id, cancellationToken: Ct)).ReferencedMessage!.Id);
        Assert.Equal(
            command.Response.Id,
            (await rest.GetMessageAsync(general.Id, clicked.Response!.Id, cancellationToken: Ct)).MessageReference!.MessageId
        );

        // The target is gone: the reference stays and referenced_message is null.
        await rest.DeleteMessageAsync(general.Id, target, cancellationToken: Ct);
        Assert.Null((await rest.GetMessageAsync(general.Id, command.Response.Id, cancellationToken: Ct)).ReferencedMessage);

        ContractAssert.Conforms(discord, CallbackRoute, GetOriginalRoute, "GET /channels/{channel_id}/messages/{message_id}");
    }
}
