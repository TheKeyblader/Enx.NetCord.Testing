using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-04: <c>MESSAGE_CREATE</c> and <c>MESSAGE_UPDATE</c> of a session without the privileged <c>MESSAGE_CONTENT</c> intent (<c>gateway.mdx</c>,
/// « Message Content Intent »; <c>message.mdx</c>, « Message Object »: <c>content</c>, <c>embeds</c>, <c>attachments</c>, <c>components</c> empty,
/// <c>poll</c> omitted) and the documented exceptions, received by the real NetCord <see cref="GatewayClient"/>.
/// </summary>
public sealed class MessageContentTests
{
    private const GatewayIntents Without = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages;
    private const GatewayIntents With = Without | GatewayIntents.MessageContent;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(GatewayClient Client, ConcurrentQueue<Message> Created, ConcurrentQueue<Message> Updated)> StartAsync(
        FakeDiscord discord,
        GatewayIntents intents
    )
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        var created = new ConcurrentQueue<Message>();
        var updated = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        client.MessageUpdate += message =>
        {
            updated.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return (client, created, updated);
    }

    /// <summary>A message that has every field the intent protects (no route creates one with all of them, the state does).</summary>
    /// <remarks>A test that edits the message leaves the poll out: a message with a poll cannot be edited.</remarks>
    private static CreateMessageInput Full(ulong channelId, ulong authorId, string content = "secret", bool poll = true)
    {
        using var components = JsonDocument.Parse(
            """[{"type":1,"id":1,"components":[{"type":2,"id":2,"style":1,"label":"Go","custom_id":"go"}]}]"""
        );
        return new CreateMessageInput(
            channelId,
            authorId,
            content,
            Embeds: [new EmbedValue("Title", null, null, null, null, null, null, null, null, [])],
            Attachments: [new NewAttachment("a.txt", 3)],
            Components: components.RootElement.Clone(),
            Poll: poll ? new PollInput("Q", [new PollAnswerInput("A", null)], 24, false, 1) : null
        );
    }

    private static ulong Create(FakeDiscord discord, CreateMessageInput input) =>
        discord.State.CreateMessage(StateCaller.Fixture, input).ValueOrThrow().Id;

    private static void AssertReadable(RestMessage message, string content = "secret", bool poll = true)
    {
        Assert.Equal(content, message.Content);
        Assert.Single(message.Embeds);
        Assert.Single(message.Attachments);
        Assert.Single(message.Components);
        Assert.Equal(poll, message.Poll is not null);
    }

    private static void AssertHidden(RestMessage message)
    {
        Assert.Equal(string.Empty, message.Content);
        Assert.Empty(message.Embeds);
        Assert.Empty(message.Attachments);
        Assert.Empty(message.Components);
        Assert.Null(message.Poll);
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE"), Parity("MESSAGE_UPDATE")]
    public async Task GuildMessage_TwoSessions_EachReceivesTheShapeOfItsIntents()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (without, hiddenCreated, hiddenUpdated) = await StartAsync(discord, Without);
        using var first = without;
        var (with, shownCreated, shownUpdated) = await StartAsync(discord, With);
        using var second = with;

        var id = Create(discord, Full(general.Id, alice, poll: false));
        discord
            .State.EditMessage(StateCaller.Fixture, new EditMessageInput(general.Id, id, ChangeContent: true, Content: "edited"))
            .ValueOrThrow();
        await discord.Gateway.FlushAsync(Ct);

        AssertHidden(Assert.Single(hiddenCreated));
        AssertHidden(Assert.Single(hiddenUpdated));
        AssertReadable(Assert.Single(shownCreated), poll: false);
        AssertReadable(Assert.Single(shownUpdated), "edited", poll: false);

        // Only the protected fields are hidden: the bot still knows who wrote, where and which message.
        var hidden = hiddenCreated.Single();
        Assert.Equal((id, alice, guild.Id), (hidden.Id, hidden.Author.Id, hidden.GuildId!.Value));
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task GuildMessage_RawShapeWithoutTheIntent_HasEmptyValuesAndNoPoll()
    {
        // message.mdx, footnote 2: empty values in the four fields « while poll will be omitted ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        Create(discord, Full(general.Id, alice, $"secret <@{bob}>"));
        var d = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");

        Assert.Equal(string.Empty, d.GetProperty("content").GetString());
        foreach (var name in new[] { "embeds", "attachments", "components" })
        {
            Assert.Equal((JsonValueKind.Array, 0), (d.GetProperty(name).ValueKind, d.GetProperty(name).GetArrayLength()));
        }

        Assert.False(d.TryGetProperty("poll", out _));
        Assert.Equal(Id(bob), Assert.Single(d.GetProperty("mentions").EnumerateArray()).GetProperty("id").GetString());
        Assert.True(d.TryGetProperty("member", out _));
    }

    [Theory, Parity("message-content"), Parity("MESSAGE_CREATE")]
    [InlineData("own")]
    [InlineData("dm")]
    [InlineData("group-dm")]
    [InlineData("mention")]
    [InlineData("nickname-mention")]
    public async Task Message_WithoutTheIntentButExempt_IsReadable(string exception)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bot = discord.ApplicationId;
        var input = exception switch
        {
            "own" => Full(general.Id, bot),
            "dm" => Full(discord.Seed.DMChannel(alice).Id, alice),
            "group-dm" => Full(discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")]).Id, alice),
            "mention" => Full(general.Id, alice, $"secret <@{bot}>"),
            _ => Full(general.Id, alice, $"secret <@!{bot}>"),
        };
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        Create(discord, input);
        await discord.Gateway.FlushAsync(Ct);

        AssertReadable(Assert.Single(created), input.Content);
    }

    [Theory, Parity("message-content")]
    [InlineData("role")]
    [InlineData("everyone")]
    public async Task GuildMessage_MentioningTheBotThroughARoleOrEveryone_StaysHidden(string mention)
    {
        // Hypothesis (UR-128): only a mention of the app's user counts (« Messages that @mention your app »).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var content = mention == "role" ? $"hi <@&{guild.Role("Bots")}>" : "hi @everyone";
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        Create(discord, Full(general.Id, alice, content));
        await discord.Gateway.FlushAsync(Ct);

        AssertHidden(Assert.Single(created));
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_UPDATE")]
    public async Task EditMessage_MentionRemovedByTheEdit_UpdateIsHidden()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, created, updated) = await StartAsync(discord, Without);
        using var owned = client;

        var id = Create(discord, Full(general.Id, alice, $"hi <@{discord.ApplicationId}>", poll: false));
        discord
            .State.EditMessage(StateCaller.Fixture, new EditMessageInput(general.Id, id, ChangeContent: true, Content: "nothing"))
            .ValueOrThrow();
        await discord.Gateway.FlushAsync(Ct);

        Assert.NotEqual(string.Empty, Assert.Single(created).Content);
        AssertHidden(Assert.Single(updated));
    }

    [Theory, Parity("message-content")]
    [InlineData(true, "answer")]
    [InlineData(false, "")]
    public async Task ReplyToTheBot_ReadableOnlyWhenItPings(bool pings, string expected)
    {
        // you-might-not-need-a-privileged-intent.mdx: « Replies to your app's messages », with « ping on reply » enabled.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mine = general.Message("question?", discord.ApplicationId);
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        general.Message("answer", alice, options: new() { ReplyTo = mine, MentionRepliedUser = pings });
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(created);
        Assert.Equal(expected, message.Content);
        Assert.Equal("question?", message.ReferencedMessage!.Content); // the bot's own message, readable whatever the reply
    }

    [Fact, Parity("message-content")]
    public async Task ReplyToAnInteractionResponse_ReadableOnlyWhenTheContentNamesTheBot()
    {
        // Same page: « It does not apply to replies to slash command responses ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var response = await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(i => i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct), cancellationToken: Ct);
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;
        var reply = new SeededMessageOptions { ReplyTo = response.Response!.Id };
        var named = $"thanks <@{discord.ApplicationId}>";

        general.Message("thanks", alice, options: reply);
        general.Message(named, alice, options: reply);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([string.Empty, named], created.Select(m => m.Content));
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task ComponentsV2ReplyToAnInteractionResponse_ReadableOnlyWhenATextDisplayNamesTheBot()
    {
        // The text of a Components V2 message is that of its text displays (hypothesis, UR-128). Neither the seed nor a route lets a third
        // party send components: the state operation writes such a reply.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var response = await BotMessageAsync(discord, general.Id, alice, "response");
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        foreach (var text in new[] { "thanks", $"thanks <@{discord.ApplicationId}>" })
        {
            using var components = JsonDocument.Parse($$"""[{"type":10,"id":1,"content":"{{text}}"}]""");
            Create(
                discord,
                new CreateMessageInput(
                    general.Id,
                    alice,
                    string.Empty,
                    Flags: (int)MessageFlags.IsComponentsV2,
                    Reference: new MessageReferenceInput(response, null, true),
                    Components: components.RootElement.Clone()
                )
            );
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([0, 1], created.Select(m => m.Components.Count));
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task WebhookMessages_OfTheApplication_AreReadableWithoutTheIntent()
    {
        // Hypothesis (UR-187): gateway.mdx does not name webhooks; the messages of a webhook the application owns count as its own.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;
        var webhook = await client.Rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var text = $"hi <@{discord.ApplicationId}>";

        await client.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "plain" },
            cancellationToken: Ct
        );
        await client.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Components = [new TextDisplayProperties(text)], Flags = MessageFlags.IsComponentsV2 },
            cancellationToken: Ct
        );
        general.Message("hidden", alice); // the session has no access to an ordinary message
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([webhook.Id, webhook.Id, alice], created.Select(m => m.Author.Id));
        Assert.Equal(["plain", string.Empty, string.Empty], created.Select(m => m.Content));
        var v2 = created.ElementAt(1);
        Assert.Equal(text, Assert.IsType<TextDisplay>(Assert.Single(v2.Components)).Content);
        Assert.Equal([discord.ApplicationId], v2.MentionedUsers.Select(user => user.Id));
    }

    [Theory, Parity("message-content"), Parity("MESSAGE_UPDATE")]
    [InlineData("response", "")]
    [InlineData("followup", "")]
    [InlineData("ordinary", "thanks")]
    public async Task ReplyToTheBot_RepliedToMessageDeletedAfterwards_UpdatesShowWhatTheCreateShowed(string target, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mine = await BotMessageAsync(discord, general.Id, alice, target);
        var (client, created, updated) = await StartAsync(discord, Without);
        using var owned = client;

        var reply = general.Message("thanks", alice, options: new() { ReplyTo = mine });
        await client.Rest.DeleteMessageAsync(general.Id, mine, cancellationToken: Ct);
        await client.Rest.PinMessageAsync(general.Id, reply, cancellationToken: Ct);
        await client.Rest.ModifyMessageAsync(general.Id, reply, o => o.Flags = MessageFlags.SuppressEmbeds, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(expected, created.First().Content);
        Assert.Equal([reply, reply], updated.Select(m => m.Id));
        Assert.All(updated, m => Assert.Null(m.ReferencedMessage));
        Assert.All(updated, m => Assert.Equal(expected, m.Content));
    }

    [Theory, Parity("message-content"), Parity("MESSAGE_CREATE")]
    [InlineData("response", false)]
    [InlineData("followup", false)]
    [InlineData("response", true)]
    [InlineData("ordinary", false)]
    public async Task BotReply_ToAReplyToTheBot_ReferencedMessageShowsWhatItsOwnCreateShowed(string target, bool named)
    {
        // The copy in referenced_message does not carry what it replies to itself: the exclusion must hold there too.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var mine = await BotMessageAsync(discord, general.Id, alice, target);
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;
        var (full, fullCreated, _) = await StartAsync(discord, With);
        using var ownedFull = full;
        var content = named ? $"thanks <@{discord.ApplicationId}>" : "thanks";

        var reply = general.Message(content, alice, options: new() { ReplyTo = mine });
        await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(reply) },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        var expected = named || target == "ordinary" ? content : string.Empty;
        Assert.Equal([expected, "re"], created.Select(m => m.Content));
        Assert.Equal((reply, expected), (created.Last().ReferencedMessage!.Id, created.Last().ReferencedMessage!.Content));
        Assert.Equal(content, fullCreated.Last().ReferencedMessage!.Content);
    }

    /// <summary>A public message of the bot: the response to a slash command, a followup of one, or a message of its own.</summary>
    private static async Task<ulong> BotMessageAsync(FakeDiscord discord, ulong channelId, ulong userId, string kind)
    {
        if (kind == "ordinary")
        {
            return Create(discord, new CreateMessageInput(channelId, discord.ApplicationId, "pong"));
        }

        ulong followup = 0;
        var result = await discord
            .Interactions.SlashCommand("ping", userId, channelId)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    followup = (await i.SendFollowupMessageAsync("more", cancellationToken: Ct)).Id;
                },
                cancellationToken: Ct
            );
        return kind == "followup" ? followup : result.Response!.Id;
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task BotReply_ReferencedMessageIsJudgedOnItsOwn()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var plain = Create(discord, Full(general.Id, alice));
        var mentioning = Create(discord, Full(general.Id, alice, $"secret <@{discord.ApplicationId}>"));
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;
        var (full, fullCreated, _) = await StartAsync(discord, With);
        using var ownedFull = full;

        foreach (var target in new[] { plain, mentioning })
        {
            await client.Rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(target) },
                cancellationToken: Ct
            );
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.All(created, m => Assert.Equal("re", m.Content));
        Assert.Equal([plain, mentioning], created.Select(m => m.ReferencedMessage!.Id));
        AssertHidden(created.First().ReferencedMessage!);
        AssertReadable(created.Last().ReferencedMessage!, $"secret <@{discord.ApplicationId}>");
        AssertReadable(fullCreated.First().ReferencedMessage!);
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE"), Parity("MESSAGE_UPDATE")]
    public async Task MessageCommandResponse_TargetStaysReadable()
    {
        // gateway.mdx: « Content of the message a message context menu command is used on ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var target = Create(discord, Full(general.Id, alice));
        var (client, created, updated) = await StartAsync(discord, Without);
        using var owned = client;

        await discord
            .Interactions.MessageCommand("Bookmark", alice, target)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("saved"), cancellationToken: Ct);
                    await i.ModifyResponseAsync(m => m.Content = "saved!", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        await discord.Gateway.FlushAsync(Ct);

        AssertReadable(Assert.Single(created).ReferencedMessage!);
        AssertReadable(Assert.Single(updated).ReferencedMessage!);
    }

    [Fact, Parity("message-content"), Parity("rule:ephemeral")]
    public async Task EphemeralResponse_WithoutTheIntent_IsReadable()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.Message(
                            new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral }
                        ),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal("secret", Assert.Single(created).Content);
    }

    [Fact, Parity("message-content"), Parity("MESSAGE_CREATE")]
    public async Task Forward_SnapshotFollowsTheMessageThatCarriesIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = Create(discord, Full(general.Id, alice) with { Poll = null }); // a poll cannot be forwarded
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        Create(
            discord,
            new CreateMessageInput(
                general.Id,
                alice,
                string.Empty,
                Reference: new MessageReferenceInput(original, general.Id, true, FakeDiscordState.ForwardReferenceType)
            )
        );
        await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([alice, discord.ApplicationId], created.Select(m => m.Author.Id));
        var theirs = Assert.Single(created.First().MessageSnapshots).Message;
        Assert.Equal((string.Empty, 0, 0, 0), (theirs.Content, theirs.Embeds.Count, theirs.Attachments.Count, theirs.Components.Count));
        var mine = Assert.Single(created.Last().MessageSnapshots).Message;
        Assert.Equal(("secret", 1, 1, 1), (mine.Content, mine.Embeds.Count, mine.Attachments.Count, mine.Components.Count));
    }

    [Theory, Parity("message-content"), Parity("resume-replay")]
    [InlineData(Without, "")]
    [InlineData(With, "missed")]
    public async Task ResumeAsync_MessageMissedWhileDetached_IsReplayedInTheShapeOfTheSession(GatewayIntents intents, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var (client, created, _) = await StartAsync(discord, intents);
        using var owned = client;
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);

        var id = general.Message("missed", alice);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var message = Assert.Single(created);
        Assert.Equal((id, expected), (message.Id, message.Content));
    }

    [Fact, Parity("message-content"), Parity("privileged-4014")]
    public async Task MessageContent_NotEnabledForTheApplication_RefusedAtIdentifyAndHiddenOtherwise()
    {
        await using var discord = FakeDiscord.Create(new() { PrivilegedIntents = GatewayIntents.GuildUsers });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var refused = await IdentifyRawAsync(discord, With);
        Assert.Equal(4014, await GatewayTestSupport.ReceiveCloseAsync(refused));
        refused.Abort();
        var (client, created, _) = await StartAsync(discord, Without);
        using var owned = client;

        Create(discord, Full(general.Id, alice));
        await discord.Gateway.FlushAsync(Ct);

        AssertHidden(Assert.Single(created));
    }
}
