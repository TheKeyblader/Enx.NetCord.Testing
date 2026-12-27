using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.ComponentInteractionTests;

namespace Enx.NetCord.Testing.Tests.Interactions;

/// <summary>
/// The <c>message_reference</c> and <c>referenced_message</c> of the messages an interaction answers with (M2-15B; <c>message.mdx</c>, « Context
/// Menu Command messages » and <c>receiving-and-responding.mdx</c>, « Message Interaction Object »), read through NetCord's
/// <see cref="RestMessage"/> and <see cref="Message"/> on every path that shows the message.
/// </summary>
public sealed class InteractionResponseReferenceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    private static ActionRowProperties Row(params IActionRowComponentProperties[] components) => new(components);

    // The body of the last channel route read recorded by the fake: what the wire says, which NetCord does not always expose.
    private static JsonElement LastRead(FakeDiscord discord) => discord.Recorded.Requests.Last(r => r.Method == "GET").ResponseBody!.Value;

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    [Parity("field:message")]
    public async Task SendResponse_MessageCommand_ReferencesAndResolvesTheTargetMessage()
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

        // The projection of the callback result, and the channel route read back: one state, the same reference.
        var read = await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);
        foreach (var message in new[] { result.Response, read })
        {
            Assert.Equal(MessageType.ContextMenuCommand, message.Type);
            var reference = message.MessageReference!;
            Assert.Equal(target, reference.MessageId);
            Assert.Equal(general.Id, reference.ChannelId);
            Assert.Equal(guild.Id, reference.GuildId);
            Assert.Equal(MessageReferenceType.Reply, reference.Type);
            Assert.Equal(target, message.ReferencedMessage!.Id);
            Assert.Equal("some message", message.ReferencedMessage.Content);
            Assert.Equal(alice, message.ReferencedMessage.Author.Id);
        }
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task GetMessage_ReferencedMessageOfAMessageCommand_IsTheMessageAsTheRouteRendersIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var target = general.Message($"hello <@{bob}>", alice);
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.MessageCommand("Bookmark", bob, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);

        await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);
        var raw = LastRead(discord);
        var embedded = raw.GetProperty("referenced_message");
        await rest.GetMessageAsync(general.Id, target, cancellationToken: Ct);
        var direct = LastRead(discord);

        // The same JSON as GET .../messages/{id}: no guild_id, no member, and no referenced_message of its own.
        Assert.Equal(direct.GetRawText(), embedded.GetRawText());
        Assert.Equal(Id(target), raw.GetProperty("message_reference").GetProperty("message_id").GetString());
        Assert.Equal(Id(general.Id), raw.GetProperty("message_reference").GetProperty("channel_id").GetString());
        Assert.Equal(Id(guild.Id), raw.GetProperty("message_reference").GetProperty("guild_id").GetString());
        Assert.Equal(0, raw.GetProperty("message_reference").GetProperty("type").GetInt32());
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task GetMessage_MessageCommandWhoseTargetWasDeleted_WritesAnExplicitNullReferencedMessage()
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

        Assert.True(discord.State.DeleteMessage(StateCaller.Fixture, general.Id, target).TryGetValue(out _));
        var read = await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);

        // Discord: the reference stays, the field is present and null (the message was deleted); absent would mean "unknown".
        Assert.Equal(target, read.MessageReference!.MessageId);
        Assert.Null(read.ReferencedMessage);
        var raw = LastRead(discord);
        Assert.Equal(JsonValueKind.Null, raw.GetProperty("referenced_message").ValueKind);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task SendResponse_MessageCommandInADm_ReferencesTheTargetWithoutAGuild()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        var target = dm.Message("hi bot", alice);
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);

        var read = await rest.GetMessageAsync(dm.Id, result.Response!.Id, cancellationToken: Ct);
        Assert.Equal(target, read.MessageReference!.MessageId);
        Assert.Equal(dm.Id, read.MessageReference.ChannelId);
        Assert.Null(read.MessageReference.GuildId);
        Assert.Equal(target, read.ReferencedMessage!.Id);
        Assert.False(LastRead(discord).GetProperty("message_reference").TryGetProperty("guild_id", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("callback:5")]
    [Parity("interaction:2/message")]
    public async Task SendResponse_DeferredMessageCommand_KeepsTheReferenceThroughTheEdit()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);

        var result = await discord
            .Interactions.MessageCommand("Slow", alice, target)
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
        Assert.Equal(target, result.Response.MessageReference!.MessageId);
        Assert.Equal(target, result.Response.ReferencedMessage!.Id);

        // Only the original response points at the target: a followup is a message of its own (hypothesis, to confirm).
        var followup = Assert.Single(result.Followups);
        Assert.Null(followup.MessageReference);
        Assert.Null(followup.ReferencedMessage);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("rule:original-response")]
    public async Task GetResponse_OriginalResponseOfAMessageCommand_CarriesTheReference()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);
        RestMessage? original = null;

        await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct);
                    original = await i.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        // The token route renders the same message as the channel route.
        Assert.Equal(target, original!.MessageReference!.MessageId);
        Assert.Equal(target, original.ReferencedMessage!.Id);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/chat_input")]
    [Parity("interaction:2/user")]
    public async Task SendResponse_SlashAndUserCommands_HaveNoMessageReference()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var slash = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        var user = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, bob)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct), cancellationToken: Ct);

        foreach (var response in new[] { slash.Response!, user.Response! })
        {
            await rest.GetMessageAsync(general.Id, response.Id, cancellationToken: Ct);
            var raw = LastRead(discord);
            Assert.False(raw.TryGetProperty("message_reference", out _));
            Assert.False(raw.TryGetProperty("referenced_message", out _));
        }
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task SendResponse_MessageOfAButton_ReferencesTheComponentMessageWithoutResolvingIt()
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

        var read = await rest.GetMessageAsync(general.Id, reply.Response!.Id, cancellationToken: Ct);
        foreach (var message in new[] { reply.Response, read })
        {
            Assert.Equal(MessageType.Default, message.Type);
            var reference = message.MessageReference!;
            Assert.Equal(panel, reference.MessageId);
            Assert.Equal(general.Id, reference.ChannelId);
            Assert.Equal(guild.Id, reference.GuildId);
            Assert.Equal(MessageReferenceType.Reply, reference.Type);
            Assert.Null(message.ReferencedMessage);
        }

        // referenced_message is only returned for the types 19, 21 and 23 (message.mdx): absent here, not null.
        Assert.False(LastRead(discord).TryGetProperty("referenced_message", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("callback:5")]
    [Parity("interaction:3/button")]
    public async Task SendResponse_DeferredButtonResponseAndItsFollowup_OnlyTheOriginalPointsAtTheComponentMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));

        var reply = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                    await i.ModifyResponseAsync(m => m.Content = "done", cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("more", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal("done", reply.Response!.Content);
        Assert.Equal(panel, reply.Response.MessageReference!.MessageId);
        Assert.Null(Assert.Single(reply.Followups).MessageReference);
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("interaction:3/button")]
    public async Task SendResponse_UpdateOfAButtonMessage_AddsNoReferenceToTheUpdatedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));

        var updated = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(m => m.Content = "Confirmed"), cancellationToken: Ct),
                cancellationToken: Ct
            );

        // The message is edited in place: it stays the message of its first interaction, and points at nothing.
        Assert.Equal(panel, updated.Response!.Id);
        Assert.Null(updated.Response.MessageReference);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:5")]
    public async Task SendResponse_ModalSubmitResponse_HasNoMessageReference()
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
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("thanks"), cancellationToken: Ct), cancellationToken: Ct);

        // Not documented for a modal submission: the response is a plain message of the interaction (hypothesis, to confirm).
        Assert.Null(submitted.Response!.MessageReference);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/message")]
    public async Task MessageCommand_OnAMessageCommandResponse_ResolvesItWithItsOwnReference()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var target = general.Message("some message", alice);
        var first = await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);

        RestMessage? resolved = null;
        await discord
            .Interactions.MessageCommand("Again", bob, first.Response!.Id)
            .ExecuteAsync(
                i =>
                {
                    resolved = ((MessageCommandInteraction)i).Data.TargetMessage;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        // resolved.messages is the same projection: the target of the first command is its reference, and it is resolved one level deep.
        Assert.Equal(target, resolved!.MessageReference!.MessageId);
        var referenced = resolved.ReferencedMessage!;
        Assert.Equal(target, referenced.Id);
        Assert.Null(referenced.ReferencedMessage);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:3/button")]
    [Parity("field:message")]
    public async Task Button_OnAMessageCommandResponse_ResolvesTheComponentMessageWithItsReference()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);
        var command = await discord
            .Interactions.MessageCommand("Panel", alice, target)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties
                            {
                                Content = "Pick",
                                Components = [Row(new ButtonProperties("pick", "Pick", ButtonStyle.Primary))],
                            }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        RestMessage? source = null;
        var click = await discord
            .Interactions.Button("pick", alice, command.Response!.Id)
            .ExecuteAsync(
                i =>
                {
                    source = ((ButtonInteraction)i).Message;
                    return i.SendResponseAsync(InteractionCallback.Message("picked"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        // The message of the component keeps pointing at the message command's target, and the click's own response points at the component message.
        Assert.Equal(target, source!.MessageReference!.MessageId);
        Assert.Equal(target, source.ReferencedMessage!.Id);
        Assert.Equal(command.Response.Id, click.Response!.MessageReference!.MessageId);
        Assert.Null(click.Response.ReferencedMessage);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("MESSAGE_CREATE")]
    public async Task SendResponse_MessageCreateDispatchOfAMessageCommand_CarriesTheReferenceAndTheReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var target = general.Message($"hello <@{bob}>", alice);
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
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(result.Response!.Id, message.Id);
        Assert.Equal(target, message.MessageReference!.MessageId);
        Assert.Equal(guild.Id, message.MessageReference.GuildId);
        var referenced = message.ReferencedMessage!;
        Assert.Equal(target, referenced.Id);
        Assert.Equal(alice, referenced.Author.Id);

        // The mention of the target is resolved with it, as in every message of the Gateway.
        Assert.Equal(bob, Assert.Single(referenced.MentionedUsers).Id);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("MESSAGE_CREATE")]
    public async Task SendResponse_MessageCreateDispatchOfAButton_CarriesTheReferenceOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await PanelAsync(discord, alice, general.Id, Row(new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)));
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var reply = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("clicked"), cancellationToken: Ct), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = created.Single(m => m.Id == reply.Response!.Id);
        Assert.Equal(panel, message.MessageReference!.MessageId);
        Assert.Null(message.ReferencedMessage);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_PinSystemMessage_KeepsTheMessageReferenceWithoutAReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var rules = general.Message("rules", alice);
        using var rest = discord.CreateRestClient();
        general.Pin(rules, guild.OwnerId);
        var system = Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct), m => m.Type == MessageType.MessagePinned);

        await rest.GetMessageAsync(general.Id, system.Id, cancellationToken: Ct);

        // message.mdx, footnote 4: referenced_message only for the types 19, 21 and 23; the pin message (6) points at the pinned one by its reference.
        var raw = LastRead(discord);
        Assert.Equal(Id(rules), raw.GetProperty("message_reference").GetProperty("message_id").GetString());
        Assert.False(raw.TryGetProperty("referenced_message", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("MESSAGE_UPDATE")]
    public async Task EditMessage_MessageUpdateDispatchOfAMessageCommandResponse_KeepsTheReferenceAndTheReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = general.Message("some message", alice);
        using var rest = discord.CreateRestClient();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var updated = new ConcurrentQueue<Message>();
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var result = await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct), cancellationToken: Ct);

        await rest.ModifyMessageAsync(general.Id, result.Response!.Id, m => m.Content = "edited", cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(updated);
        Assert.Equal(result.Response.Id, message.Id);
        Assert.Equal("edited", message.Content);
        Assert.Equal(target, message.MessageReference!.MessageId);
        Assert.Equal(guild.Id, message.MessageReference.GuildId);
        Assert.Equal(target, message.ReferencedMessage!.Id);
        Assert.Equal(alice, message.ReferencedMessage.Author.Id);
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/chat_input")]
    public async Task GetMessage_SlashCommandResponseInAGuild_HasThePartialMemberOfTheInvoker()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var role = guild.Role("Mods");
        var alice = discord.Seed.User("alice");
        var joined = DateTimeOffset.Parse("2020-01-02T03:04:05+00:00", CultureInfo.InvariantCulture);
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice, "Ali", [role], joined)).ValueOrThrow();
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);

        // The partial member of the deprecated object: the member object of the guild routes, without its user.
        var deprecated = LastRead(discord).GetProperty("interaction");
        Assert.Equal(Id(alice), deprecated.GetProperty("user").GetProperty("id").GetString());
        var member = deprecated.GetProperty("member");
        Assert.False(member.TryGetProperty("user", out _));
        Assert.Equal("Ali", member.GetProperty("nick").GetString());
        Assert.Equal([Id(role)], member.GetProperty("roles").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(joined, member.GetProperty("joined_at").GetDateTimeOffset());
        Assert.False(member.GetProperty("deaf").GetBoolean());
        Assert.False(member.GetProperty("mute").GetBoolean());
        Assert.False(member.GetProperty("pending").GetBoolean());
        Assert.Equal(0, member.GetProperty("flags").GetInt32());
        Assert.Equal(JsonValueKind.Null, member.GetProperty("communication_disabled_until").ValueKind);

        // The component and metadata objects name the user alone: only `interaction` has a member.
        Assert.False(LastRead(discord).GetProperty("interaction_metadata").GetProperty("user").TryGetProperty("member", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/chat_input")]
    public async Task GetMessage_SlashCommandResponseInADm_HasNoMemberInTheDeprecatedObject()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        using var rest = discord.CreateRestClient();

        var result = await discord
            .Interactions.SlashCommand("ping", alice, dm.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        await rest.GetMessageAsync(dm.Id, result.Response!.Id, cancellationToken: Ct);

        var deprecated = LastRead(discord).GetProperty("interaction");
        Assert.Equal(Id(alice), deprecated.GetProperty("user").GetProperty("id").GetString());
        Assert.False(deprecated.TryGetProperty("member", out _));
    }

    [Fact]
    [Parity("callback:4")]
    [Parity("interaction:2/user")]
    public async Task GetMessage_MemberOfTheDeprecatedObject_IsFrozenAtCreation()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = discord.Seed.User("alice");
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, alice, "Ali")).ValueOrThrow();
        using var rest = discord.CreateRestClient();
        var result = await discord
            .Interactions.UserCommand("High Five", alice, general.Id, alice)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("hi"), cancellationToken: Ct), cancellationToken: Ct);

        // A nickname changed afterwards is not shown: the value is what the interaction kept when it created the message.
        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.Nickname = "Changed", cancellationToken: Ct);
        await rest.GetMessageAsync(general.Id, result.Response!.Id, cancellationToken: Ct);

        Assert.Equal("Ali", LastRead(discord).GetProperty("interaction").GetProperty("member").GetProperty("nick").GetString());
    }

    [Fact]
    [Parity("callback:4")]
    public async Task EditMessage_MessageCommandResponseThroughTheChannelRoute_KeepsTheReferenceAndDoesNotPingTheTargetAuthor()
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

        var edited = await rest.ModifyMessageAsync(general.Id, result.Response!.Id, m => m.Content = "edited", cancellationToken: Ct);

        // Not a reply (type 19): an edit pings nobody on its behalf.
        Assert.Equal(target, edited.MessageReference!.MessageId);
        Assert.Equal(target, edited.ReferencedMessage!.Id);
        Assert.Empty(edited.MentionedUsers);
    }
}
