using System.Collections.Concurrent;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.ComponentInteractionTests;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The responses that act on the message of a component (M2-05; ADR 0007, § 5): <c>DEFERRED_UPDATE_MESSAGE</c> (6) and <c>UPDATE_MESSAGE</c> (7),
/// accepted for a component and for a modal opened from one, refused for a modal without a message; <c>with_response</c> on 7 and 12.
/// </summary>
public sealed class ComponentCallbackTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    private static async Task<(FakeDiscord Discord, ulong Channel, ulong Alice, ulong Panel)> SetUpAsync()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));
        return (discord, general.Id, alice, panel);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("interaction:3/button")]
    public async Task UpdateMessage_FromAButton_EditsTheComponentMessageReadableByGet()
    {
        var (discord, channel, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Content = "Confirmed";
                            m.Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success) { Disabled = true })];
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(InteractionCallbackType.ModifyMessage, result.Callback!.Type);
        Assert.False(result.Callback.IsDeferred);
        Assert.Equal(panel, result.Response!.Id);
        Assert.Equal("Confirmed", result.Response.Content);
        Assert.NotNull(result.Response.EditedAt);
        var row = Assert.IsType<ActionRow>(Assert.Single(result.Response.Components));
        Assert.True(Assert.IsType<Button>(Assert.Single(row.Components)).Disabled);
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal("Confirmed", read.Content);

        // The channel route shows the same components as the callback response (one state, one projection).
        var readRow = Assert.IsType<ActionRow>(Assert.Single(read.Components));
        Assert.True(Assert.IsType<Button>(Assert.Single(readRow.Components)).Disabled);
    }

    [Fact]
    [Parity("callback:7")]
    public async Task ModifyMessage_EmptyContentOnAnInteractionMessageWithComponents_IsNotAnEmptyMessage()
    {
        var (discord, channel, _, panel) = await SetUpAsync();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var edited = await rest.ModifyMessageAsync(channel, panel, o => o.Content = string.Empty, cancellationToken: Ct);

        // A message the interaction created keeps its components: a PATCH that empties the content is not 50006.
        Assert.Equal(string.Empty, edited.Content);
        Assert.Single(edited.Components);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("MESSAGE_UPDATE")]
    public async Task UpdateMessage_FromAButton_MessageUpdateDispatchCarriesTheNewComponents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var updated = new ConcurrentQueue<Message>();
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var panel = await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "Panel",
                Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success))],
            },
            cancellationToken: Ct
        );

        await discord
            .Interactions.Button("confirm", alice, panel.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                            m.Components = [Row(new ButtonProperties("confirm", "Confirmed", ButtonStyle.Success) { Disabled = true })]
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        Assert.Equal(panel.Id, message.Id);
        var row = Assert.IsType<ActionRow>(Assert.Single(message.Components));
        var button = Assert.IsType<Button>(Assert.Single(row.Components));
        Assert.True(button.Disabled);
        Assert.Equal("Confirmed", button.Label);
    }

    [Fact]
    [Parity("callback:7")]
    public async Task UpdateMessage_DisabledButtonAfterUpdate_RefusesTheNextClick()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                            m.Components = [Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success) { Disabled = true })]
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            discord.Interactions.Button("confirm", alice, panel).ExecuteAsync(_ => Task.CompletedTask, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("callback:6")]
    [Parity("rule:original-response")]
    public async Task DeferredUpdateMessage_ThenModifyResponse_EditsTheComponentMessage()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    var unchanged = await i.GetResponseAsync(cancellationToken: Ct);
                    Assert.Equal("Panel", unchanged.Content);
                    Assert.Null(unchanged.EditedAt);
                    await i.ModifyResponseAsync(m => m.Content = "Done", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(InteractionCallbackType.DeferredModifyMessage, result.Callback!.Type);
        Assert.True(result.Callback.IsDeferred);
        Assert.Equal(panel, result.Response!.Id);
        Assert.Equal("Done", result.Response.Content);
        Assert.False(result.Response.Flags.HasFlag(MessageFlags.Loading));
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("callback:with_response")]
    public async Task UpdateMessage_WithResponse_ReturnsTheUpdatedMessage()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        InteractionCallbackResponse? received = null;

        await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                    received = await i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m => m.Content = "Updated"),
                        withResponse: true,
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.Equal(panel, received!.Interaction.ResponseMessageId);
        Assert.False(received.Interaction.ResponseMessageLoading);
        Assert.Equal("Updated", received.Resource!.Message!.Content);
        Assert.Single(received.Resource.Message.Components);
    }

    [Fact]
    [Parity("callback:12")]
    [Parity("callback:with_response")]
    public async Task LaunchActivity_WithResponseFromAButton_ReturnsTheActivityInstance()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        InteractionCallbackResponse? received = null;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                    received = await i.SendResponseAsync(InteractionCallback.LaunchActivity, withResponse: true, cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal($"i-{result.InteractionId}-activity", received!.Resource!.ActivityInstance!.Id);
        Assert.Null(result.Response);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("50006")]
    public async Task UpdateMessage_LeavingNothingToShow_IsRefusedWith50006AndChangesNothing()
    {
        var (discord, channel, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.ModifyMessage(m =>
                            {
                                m.Content = string.Empty;
                                m.Components = [];
                            }),
                            cancellationToken: Ct
                        )
                    );
                    Assert.Equal(50006, refused.Error!.Code);
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
        var rejected = Assert.Single(result.RejectedCallbacks);
        Assert.Equal(InteractionCallbackType.ModifyMessage, rejected.Type);
        Assert.Equal(50006, rejected.ErrorCode);
        Assert.Null(result.Response);
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal("Panel", read.Content);
        Assert.Null(read.EditedAt);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("50006")]
    public async Task UpdateMessage_SeededMessageWithAButton_JudgesEmptinessWithItsComponents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = general.Message(
            "Seeded",
            discord.ApplicationId,
            options: new SeededMessageOptions
            {
                Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
            }
        );

        var result = await discord
            .Interactions.Button("confirm", alice, seeded)
            .ExecuteAsync(
                async i =>
                {
                    // The seeded button counts: emptying the content alone is accepted, and an update that empties the components too leaves nothing to show.
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.ModifyMessage(m =>
                            {
                                m.Content = string.Empty;
                                m.Components = [];
                            }),
                            cancellationToken: Ct
                        )
                    );
                    Assert.Equal(50006, refused.Error!.Code);
                    await i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = string.Empty), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(50006, Assert.Single(result.RejectedCallbacks).ErrorCode);
        Assert.Equal(string.Empty, result.Response!.Content);
        Assert.Single(result.Response.Components);
    }

    [Fact]
    [Parity("callback:7")]
    public async Task UpdateMessage_EmptyContentWithComponentsKept_IsAccepted()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = string.Empty), cancellationToken: Ct),
                cancellationToken: Ct
            );

        Assert.Equal(string.Empty, result.Response!.Content);
        Assert.Single(result.Response.Components);
    }

    [Fact]
    [Parity("rule:single-ack")]
    [Parity("callback:6")]
    public async Task UpdateMessage_AfterADeferredUpdate_IsRefusedWith40060()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    var second = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "x"), cancellationToken: Ct)
                    );
                    Assert.Equal(40060, second.Error!.Code);
                },
                cancellationToken: Ct
            );
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("harness:direct-http-transport")]
    public async Task UpdateMessage_Inline_EditsTheComponentMessage()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Inline"), cancellationToken: Ct),
                new InteractionExecutionOptions { Transport = InteractionTransport.Http },
                Ct
            );

        Assert.Equal(InteractionCallbackEntry.Inline, result.Callback!.Entry);
        Assert.Equal("Inline", result.Response!.Content);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:3/button")]
    public async Task Message_FromAButton_CreatesANewMessageOfTypeDefault()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("Thanks!"), cancellationToken: Ct), cancellationToken: Ct);

        Assert.NotEqual(panel, result.Response!.Id);
        Assert.Equal(MessageType.Default, result.Response.Type);
        Assert.Equal("Thanks!", result.Response.Content);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("rule:modal-origin")]
    [Parity("callback:9")]
    [Parity("callback:7")]
    public async Task ModalSubmit_OfAModalOpenedByAButton_UpdatesTheButtonsMessage()
    {
        var (discord, _, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        var opened = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "why",
                                "Why?",
                                [new LabelProperties("Reason", new TextInputProperties("reason", TextInputStyle.Paragraph))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var submitted = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("reason", "Because")
            .ExecuteAsync(
                i =>
                {
                    var modal = Assert.IsType<ModalInteraction>(i);
                    Assert.Equal(panel, modal.Message!.Id);
                    var text = Assert.IsType<TextInput>(Assert.IsType<Label>(Assert.Single(modal.Data.Components)).Component);
                    return i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m => m.Content = $"Reason: {text.Value}"),
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        Assert.Equal(panel, submitted.Response!.Id);
        Assert.Equal("Reason: Because", submitted.Response.Content);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("callback:7")]
    [Parity("10008")]
    public async Task UpdateMessage_OfAModalOpenedByACommand_IsRefusedWith10008()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var opened = await discord
            .Interactions.SlashCommand("feedback", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Modal(
                            new ModalProperties(
                                "feedback",
                                "Feedback",
                                [new LabelProperties("Text", new TextInputProperties("text", TextInputStyle.Short))]
                            )
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var result = await discord
            .Interactions.ModalSubmit(opened)
            .WithText("text", "hi")
            .ExecuteAsync(
                async i =>
                {
                    Assert.Null(Assert.IsType<ModalInteraction>(i).Message);
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "x"), cancellationToken: Ct)
                    );
                    Assert.Equal(10008, refused.Error!.Code);
                },
                cancellationToken: Ct
            );

        Assert.Equal(10008, Assert.Single(result.RejectedCallbacks).ErrorCode);
    }

    [Fact]
    [Parity("interaction:5")]
    [Parity("rule:modal-origin")]
    [Parity("rule:callback-type")]
    public async Task Modal_OnAModalSubmission_IsRefusedWith50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var result = await discord
            .Interactions.ModalSubmit("feedback", alice, general.Id)
            .WithText("text", "hi")
            .ExecuteAsync(
                async i =>
                {
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.Modal(
                                new ModalProperties(
                                    "again",
                                    "Again",
                                    [new LabelProperties("Text", new TextInputProperties("text", TextInputStyle.Short))]
                                )
                            ),
                            cancellationToken: Ct
                        )
                    );
                    Assert.Equal(50035, refused.Error!.Code);
                    var error = Assert.Single(FieldErrors(refused, "type"));
                    Assert.Equal(("BASE_TYPE_CHOICES", "Value must be one of (4, 5, 6, 7, 12)."), (error.Code, error.Message));
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Modal);
    }

    [Fact]
    [Parity("callback:6")]
    [Parity("10008")]
    public async Task DeferredUpdateMessage_ComponentMessageDeletedMeanwhile_IsRefusedWith10008()
    {
        var (discord, channel, alice, panel) = await SetUpAsync();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await rest.DeleteMessageAsync(channel, panel, cancellationToken: Ct);
                    var refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct)
                    );
                    Assert.Equal(10008, refused.Error!.Code);
                },
                cancellationToken: Ct
            );

        Assert.Null(result.Callback);
    }
}
