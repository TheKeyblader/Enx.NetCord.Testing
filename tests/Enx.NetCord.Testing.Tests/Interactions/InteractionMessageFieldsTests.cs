using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.ComponentInteractionTests;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The interaction fields of the messages a response creates (M2-15; <c>message.mdx</c>, « Message Object » and « Message Interaction Metadata
/// Object »): <c>webhook_id</c>, <c>application_id</c>, <c>interaction_metadata</c> and the deprecated <c>interaction</c>, read through NetCord's
/// <see cref="RestMessage"/> on every path that shows the message.
/// </summary>
public sealed class InteractionMessageFieldsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    [Fact]
    [Parity("callback:4")]
    [Parity("field:message")]
    public async Task SendResponse_MessageOfASlashCommand_CarriesTheApplicationAndTheCommandMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);

        // The projection of the callback result, and the channel route read back: one state, the same fields.
        var read = await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);
        foreach (var message in new[] { result.Response, read })
        {
            Assert.Equal(discord.ApplicationId, message.WebhookId);
            Assert.Equal(discord.ApplicationId, message.ApplicationId);
            var metadata = message.InteractionMetadata!;
            Assert.Equal(result.InteractionId, metadata.Id);
            Assert.Equal(InteractionType.ApplicationCommand, metadata.Type);
            Assert.Equal(alice, metadata.User.Id);
            Assert.Equal(guild.Id, metadata.AuthorizingIntegrationOwners[ApplicationIntegrationType.GuildInstall]);
            Assert.Null(metadata.OriginalResponseMessageId);
            Assert.Null(metadata.InteractedMessageId);
            Assert.Null(metadata.TriggeringInteractionMetadata);
#pragma warning disable CS0618 // The deprecated `interaction` object is the point of the assertion.
            var deprecated = message.Interaction!;
#pragma warning restore CS0618
            Assert.Equal(result.InteractionId, deprecated.Id);
            Assert.Equal(InteractionType.ApplicationCommand, deprecated.Type);
            Assert.Equal("ping", deprecated.Name);
            Assert.Equal(alice, deprecated.User.Id);
        }
    }

    [Fact]
    [Parity("callback:4")]
    public async Task SendResponse_MessageOfASubcommand_NamesTheCommandWithItsGroupAndSubcommand()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var result = await discord
            .Interactions.SlashCommand("config roles add", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("ok"), cancellationToken: Ct), cancellationToken: Ct);

#pragma warning disable CS0618 // The deprecated `interaction` object is the point of the assertion.
        Assert.Equal("config roles add", result.Response!.Interaction!.Name);
#pragma warning restore CS0618
    }

    [Fact]
    [Parity("callback:4")]
    public async Task SendResponse_MessageInADm_WritesTheNoGuildInstallOwnerAndTheDeprecatedUser()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, dm.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);

        // No guild: the owner of the install is "0", as the interaction payload writes it.
        var read = await rest.GetMessageAsync(dm.Id, result.Response!.Id, cancellationToken: Ct);
        Assert.Equal(0UL, read.InteractionMetadata!.AuthorizingIntegrationOwners[ApplicationIntegrationType.GuildInstall]);
        var raw = Assert.Single(discord.Recorded.Requests, r => r.Method == "GET").ResponseBody!.Value;
        Assert.Equal(
            "0",
            raw.GetProperty("interaction_metadata").GetProperty("authorizing_integration_owners").GetProperty("0").GetString()
        );
        Assert.Equal(Id(alice), raw.GetProperty("interaction").GetProperty("user").GetProperty("id").GetString());
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("rule:ephemeral")]
    public async Task SendResponse_EphemeralMessage_CarriesTheSameFieldsOutOfTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var result = await discord
            .Interactions.SlashCommand("secret", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(new InteractionMessageProperties { Content = "psst", Flags = MessageFlags.Ephemeral }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        Assert.True(result.Callback!.IsEphemeral);
        Assert.Equal(discord.ApplicationId, result.Response!.WebhookId);
        Assert.Equal(discord.ApplicationId, result.Response.ApplicationId);
        Assert.Equal(result.InteractionId, result.Response.InteractionMetadata!.Id);
    }

    [Fact]
    [Parity("callback:5")]
    [Parity("rule:followups")]
    public async Task SendFollowup_AfterAResponse_PointsAtTheOriginalResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("again", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var followup = Assert.Single(result.Followups);
        var read = await rest.GetMessageAsync(general.Id, followup.Id, cancellationToken: Ct);
        foreach (var message in new[] { followup, read })
        {
            Assert.Equal(discord.ApplicationId, message.WebhookId);
            Assert.Equal(discord.ApplicationId, message.ApplicationId);
            Assert.Equal(result.InteractionId, message.InteractionMetadata!.Id);
            Assert.Equal(result.Response!.Id, message.InteractionMetadata.OriginalResponseMessageId);
        }

        // The original response, itself, has none.
        Assert.Null(result.Response!.InteractionMetadata!.OriginalResponseMessageId);
    }

    [Fact]
    [Parity("callback:5")]
    [Parity("rule:followups")]
    public async Task ModifyResponse_AfterADefer_KeepsTheFieldsTheLoadingMessageHad()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var result = await discord
            .Interactions.SlashCommand("slow", alice, general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                    await i.ModifyResponseAsync(m => m.Content = "done", cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("more", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal("done", result.Response!.Content);
        Assert.Equal(discord.ApplicationId, result.Response.WebhookId);
        Assert.Equal(result.InteractionId, result.Response.InteractionMetadata!.Id);
        Assert.Null(result.Response.InteractionMetadata.OriginalResponseMessageId);
        var followup = Assert.Single(result.Followups);
        Assert.Equal(result.Response.Id, followup.InteractionMetadata!.OriginalResponseMessageId);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_OrdinaryBotMessage_HasNoInteractionFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, "plain", cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        foreach (var message in new[] { sent, read })
        {
            Assert.Null(message.WebhookId);
            Assert.Null(message.ApplicationId);
            Assert.Null(message.InteractionMetadata);
#pragma warning disable CS0618 // The deprecated `interaction` object is the point of the assertion.
            Assert.Null(message.Interaction);
#pragma warning restore CS0618
        }

        // The wire omits the fields rather than writing them null (message.mdx: optional fields).
        var raw = Assert
            .Single(discord.Recorded.Requests, r =>
                r.Method == "GET" && r.RouteTemplate!.EndsWith("/messages/{message_id}", StringComparison.Ordinal)
            )
            .ResponseBody!.Value;
        Assert.False(raw.TryGetProperty("webhook_id", out _));
        Assert.False(raw.TryGetProperty("application_id", out _));
        Assert.False(raw.TryGetProperty("interaction_metadata", out _));
        Assert.False(raw.TryGetProperty("interaction", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/user")]
    public async Task SendResponse_MessageOfAUserCommand_NamesTheTargetUserAndNoDeprecatedObjectField()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, bob)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct), cancellationToken: Ct);

        Assert.Equal(MessageType.ContextMenuCommand, result.Response!.Type);
        Assert.Equal(InteractionType.ApplicationCommand, result.Response.InteractionMetadata!.Type);

        // NetCord does not read the targets: the wire does.
        await rest.GetMessageAsync(general.Id, result.Response.Id, cancellationToken: Ct);
        var metadata = Assert
            .Single(discord.Recorded.Requests, r => r.Method == "GET")
            .ResponseBody!.Value.GetProperty("interaction_metadata");
        Assert.Equal(Id(bob), metadata.GetProperty("target_user").GetProperty("id").GetString());
        Assert.Equal(Id(alice), metadata.GetProperty("user").GetProperty("id").GetString());
        Assert.False(metadata.TryGetProperty("target_message_id", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task SendResponse_MessageOfAMessageCommand_NamesTheTargetMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);

        await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);
        var metadata = Assert
            .Single(discord.Recorded.Requests, r => r.Method == "GET")
            .ResponseBody!.Value.GetProperty("interaction_metadata");
        Assert.Equal(Id(target), metadata.GetProperty("target_message_id").GetString());
        Assert.False(metadata.TryGetProperty("target_user", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:3/button")]
    [Parity("callback:7")]
    public async Task SendResponse_MessageOfAButton_NamesTheInteractedMessageAndAnUpdateKeepsTheSourceMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));
        using var rest = discord.CreateRestClient();

        var reply = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("clicked"), cancellationToken: Ct), cancellationToken: Ct);

        var metadata = reply.Response!.InteractionMetadata!;
        Assert.Equal(discord.ApplicationId, reply.Response.WebhookId);
        Assert.Equal(reply.InteractionId, metadata.Id);
        Assert.Equal(InteractionType.MessageComponent, metadata.Type);
        Assert.Equal(panel, metadata.InteractedMessageId);

        // A component's response is not the response of a command: no deprecated object (receiving-and-responding.mdx).
#pragma warning disable CS0618 // The deprecated `interaction` object is the point of the assertion.
        Assert.Null(reply.Response.Interaction);
#pragma warning restore CS0618

        // A callback 7 edits the message in place: it stays what the first interaction made of it.
        var updated = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Confirmed"), cancellationToken: Ct),
                cancellationToken: Ct
            );
        var source = await rest.GetMessageAsync(general.Id, panel, cancellationToken: Ct);
        Assert.Equal("Confirmed", updated.Response!.Content);
        Assert.Equal(InteractionType.ApplicationCommand, source.InteractionMetadata!.Type);
        Assert.NotEqual(updated.InteractionId, source.InteractionMetadata.Id);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:5")]
    public async Task SendResponse_MessageOfAModalSubmittedFromAButton_CarriesTheTriggeringMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));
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
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("thanks"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("really", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        foreach (var message in new[] { submitted.Response!, Assert.Single(submitted.Followups) })
        {
            var metadata = message.InteractionMetadata!;
            Assert.Equal(submitted.InteractionId, metadata.Id);
            Assert.Equal(InteractionType.Modal, metadata.Type);
            var triggering = metadata.TriggeringInteractionMetadata!;
            Assert.Equal(opened.InteractionId, triggering.Id);
            Assert.Equal(InteractionType.MessageComponent, triggering.Type);
            Assert.Equal(panel, triggering.InteractedMessageId);
            Assert.Equal(alice, triggering.User.Id);
        }

        Assert.Equal(submitted.Response!.Id, submitted.Followups[0].InteractionMetadata!.OriginalResponseMessageId);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:5")]
    public async Task SendResponse_MessageOfAModalNamedByTheRequestAlone_HasNoTriggeringMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");

        var submitted = await discord
            .Interactions.ModalSubmit("feedback", alice, general.Id)
            .WithText("comment", "ok")
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("thanks"), cancellationToken: Ct), cancellationToken: Ct);

        // No interaction opened the modal in this fake: nothing to point at, the other fields are written all the same.
        Assert.Equal(discord.ApplicationId, submitted.Response!.WebhookId);
        Assert.Equal(InteractionType.Modal, submitted.Response.InteractionMetadata!.Type);
        Assert.Null(submitted.Response.InteractionMetadata.TriggeringInteractionMetadata);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("MESSAGE_CREATE")]
    public async Task SendResponse_MessageCreateDispatch_CarriesTheInteractionFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(result.Response!.Id, message.Id);
        Assert.Equal(discord.ApplicationId, message.WebhookId);
        Assert.Equal(discord.ApplicationId, message.ApplicationId);
        Assert.Equal(result.InteractionId, message.InteractionMetadata!.Id);
        Assert.Equal(alice, message.InteractionMetadata.User.Id);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task MessageCommand_OnAnInteractionResponse_ResolvesItWithItsInteractionFields()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var first = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, bob)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct), cancellationToken: Ct);

        RestMessage? resolved = null;
        await discord
            .Interactions.MessageCommand("Bookmark", bob, first.Response!.Id)
            .ExecuteAsync(
                i =>
                {
                    resolved = ((MessageCommandInteraction)i).Data.TargetMessage;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        // The users the interaction names (alice invoked it, bob was its target) are resolved with it.
        Assert.Equal(discord.ApplicationId, resolved!.WebhookId);
        Assert.Equal(first.InteractionId, resolved.InteractionMetadata!.Id);
        Assert.Equal(alice, resolved.InteractionMetadata.User.Id);
    }

    [Fact]
    [Parity("callback:4")]
    public async Task ListMessages_InteractionResponses_AllCarryTheirOwnInteraction()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var first = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("one"), cancellationToken: Ct), cancellationToken: Ct);
        var second = await discord
            .Interactions.SlashCommand("ping", bob, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("two"), cancellationToken: Ct), cancellationToken: Ct);

        var listed = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);

        var byContent = listed.ToDictionary(m => m.Content);
        Assert.Equal(first.InteractionId, byContent["one"].InteractionMetadata!.Id);
        Assert.Equal(alice, byContent["one"].InteractionMetadata!.User.Id);
        Assert.Equal(second.InteractionId, byContent["two"].InteractionMetadata!.Id);
        Assert.Equal(bob, byContent["two"].InteractionMetadata!.User.Id);
    }
}
