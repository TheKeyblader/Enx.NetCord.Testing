using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The REST responses of an application without the privileged <c>MESSAGE_CONTENT</c> intent (<c>message.mdx</c>, « Message Object », footnote 2;
/// <c>gateway.mdx</c>, « Message Content Intent »), and <c>160014</c> for the forward of a message it cannot read. The criterion is the
/// application (<see cref="FakeDiscordOptions.PrivilegedIntents"/>, ADR 0009), not a session. Cases the docs leave open are hypotheses (UR-128).
/// </summary>
public sealed class MessageContentRestTests
{
    private static FakeDiscord WithoutContentIntent() =>
        FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers | GatewayIntents.GuildPresences });

    // A message that has every field the intent protects (no route creates one with all of them, the state does).
    private static ulong Full(FakeDiscord discord, ulong channelId, ulong authorId, string content = "secret", bool poll = true)
    {
        using var components = JsonDocument.Parse(
            """[{"type":1,"id":1,"components":[{"type":2,"id":2,"style":1,"label":"Go","custom_id":"go"}]}]"""
        );
        return discord
            .State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(
                    channelId,
                    authorId,
                    content,
                    Embeds: [new EmbedValue("Title", null, null, null, null, null, null, null, null, [])],
                    Attachments: [new NewAttachment("a.txt", 3)],
                    Components: components.RootElement.Clone(),
                    Poll: poll ? new PollInput("Q", [new PollAnswerInput("A", null)], 24, false, 1) : null
                )
            )
            .ValueOrThrow()
            .Id;
    }

    private static void AssertHidden(RestMessage message)
    {
        Assert.Equal(string.Empty, message.Content);
        Assert.Empty(message.Embeds);
        Assert.Empty(message.Attachments);
        Assert.Empty(message.Components);
        Assert.Null(message.Poll);
    }

    private static void AssertReadable(RestMessage message, string content = "secret")
    {
        Assert.Equal(content, message.Content);
        Assert.Single(message.Embeds);
        Assert.Single(message.Attachments);
        Assert.Single(message.Components);
    }

    private static MessageProperties ForwardOf(ulong channelId, ulong messageId) =>
        new() { MessageReference = MessageReferenceProperties.Forward(channelId, messageId) };

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    public async Task GetMessages_ThirdPartyGuildMessageWithoutTheIntent_IsEmptiedButNotTheStoredOne()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var id = Full(discord, general.Id, alice);
        general.Pin(id, alice);
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, id, cancellationToken: Ct);
        var listed = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Single(message => message.Id == id);
        var pinned = Assert.Single(await rest.GetChannelPinsAsync(general.Id, cancellationToken: Ct).ToListAsync(Ct)).Message;

        foreach (var message in new[] { read, listed, pinned })
        {
            AssertHidden(message);
            Assert.Equal(alice, message.Author.Id);
        }

        var stored = discord.State.FindMessage(general.Id, id)!;
        Assert.Equal(("secret", 1, 1), (stored.Content, stored.Embeds.Count(), stored.Attachments.Count()));
        Assert.NotNull(stored.Poll);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_WithoutTheIntent_WritesEmptyValuesNoPollAndRecordsWhatTheBotReceived()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var id = Full(discord, general.Id, guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        using var document = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{id}");

        foreach (var body in new[] { document.RootElement, discord.Recorded.Requests[^1].ResponseBody!.Value })
        {
            Assert.Equal(string.Empty, body.GetProperty("content").GetString());
            foreach (var name in new[] { "embeds", "attachments", "components" })
            {
                Assert.Equal((JsonValueKind.Array, 0), (body.GetProperty(name).ValueKind, body.GetProperty(name).GetArrayLength()));
            }

            Assert.False(body.TryGetProperty("poll", out _));
        }
    }

    [Theory]
    [InlineData("own")]
    [InlineData("dm")]
    [InlineData("group-dm")]
    [InlineData("mention")]
    [InlineData("reply-with-ping")]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_WithoutTheIntentButExempt_IsReadable(string exception)
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bot = discord.ApplicationId;
        using var rest = discord.CreateRestClient();

        var (channel, content, id) = exception switch
        {
            "own" => (general.Id, "secret", Full(discord, general.Id, bot)),
            "dm" => InChannel(discord.Seed.DMChannel(alice).Id),
            "group-dm" => InChannel(discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")]).Id),
            "mention" => (general.Id, $"secret <@{bot}>", Full(discord, general.Id, alice, $"secret <@{bot}>")),
            _ => await ReplyToTheBotAsync(),
        };

        var message = await rest.GetMessageAsync(channel, id, cancellationToken: Ct);

        if (exception == "reply-with-ping")
        {
            Assert.Equal(content, message.Content);
        }
        else
        {
            AssertReadable(message, content);
        }

        (ulong, string, ulong) InChannel(ulong channelId) => (channelId, "secret", Full(discord, channelId, alice, poll: false));

        async Task<(ulong, string, ulong)> ReplyToTheBotAsync()
        {
            var own = await rest.SendMessageAsync(general.Id, "question", cancellationToken: Ct);
            var reply = discord
                .State.CreateMessage(
                    StateCaller.Fixture,
                    new CreateMessageInput(
                        general.Id,
                        alice,
                        "answer",
                        Reference: new MessageReferenceInput(own.Id, null, FailIfNotExists: true)
                    )
                )
                .ValueOrThrow();
            return (general.Id, "answer", reply.Id);
        }
    }

    [Fact]
    [Parity("message-content")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyWithoutTheIntent_HidesTheReferencedMessageOfAThirdPartyOnly()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = Full(discord, general.Id, guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(original) },
            cancellationToken: Ct
        );

        Assert.Equal("answer", reply.Content);
        AssertHidden(reply.ReferencedMessage!);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_ReplyThatMentionsTheBotToAThirdParty_ShowsItselfAndHidesTheReferencedMessage()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = Full(discord, general.Id, guild.Member("bob"));
        var reply = discord
            .State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(
                    general.Id,
                    alice,
                    $"see <@{discord.ApplicationId}>",
                    Reference: new MessageReferenceInput(original, null, FailIfNotExists: true)
                )
            )
            .ValueOrThrow();
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, reply.Id, cancellationToken: Ct);

        Assert.Equal($"see <@{discord.ApplicationId}>", read.Content);
        AssertHidden(read.ReferencedMessage!);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_FlagsOfAThirdPartyMessageWithoutTheIntent_AnswersItEmptied()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var id = Full(discord, general.Id, guild.Member("alice"), poll: false);
        using var rest = discord.CreateRestClient();

        var edited = await rest.ModifyMessageAsync(general.Id, id, o => o.Flags = MessageFlags.SuppressEmbeds, cancellationToken: Ct);

        AssertHidden(edited);
        Assert.True(edited.Flags.HasFlag(MessageFlags.SuppressEmbeds));
        Assert.Equal("secret", discord.State.FindMessage(general.Id, id)!.Content);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    public async Task CrosspostMessageAsync_ThirdPartyMessageWithoutTheIntent_AnswersItEmptied()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var news = guild.AnnouncementChannel("news");
        var id = Full(discord, news.Id, guild.Member("alice"), poll: false);
        using var rest = discord.CreateRestClient();

        var crossposted = await rest.CrosspostMessageAsync(news.Id, id, cancellationToken: Ct);

        AssertHidden(crossposted);
        Assert.Equal("secret", discord.State.FindMessage(news.Id, id)!.Content);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_ForwardByAThirdPartyWithoutTheIntent_HidesItsSnapshotToo()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var original = Full(discord, general.Id, alice, poll: false);
        var forward = discord
            .State.CreateMessage(
                StateCaller.Fixture,
                new CreateMessageInput(
                    general.Id,
                    alice,
                    string.Empty,
                    Reference: new MessageReferenceInput(original, general.Id, true, FakeDiscordState.ForwardReferenceType)
                )
            )
            .ValueOrThrow();
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, forward.Id, cancellationToken: Ct);

        var snapshot = Assert.Single(read.MessageSnapshots).Message;
        Assert.Equal(string.Empty, snapshot.Content);
        Assert.Empty(snapshot.Embeds);
        Assert.Empty(snapshot.Attachments);
        Assert.Equal("secret", discord.State.FindMessage(general.Id, forward.Id)!.Forwarded!.Content);
    }

    [Fact]
    [Parity("160014")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAMessageTheBotCannotRead_Returns160014AndCommitsNothing()
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        var original = general.Message("secret", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(archive.Id, ForwardOf(general.Id, original), cancellationToken: Ct)
        );

        AssertError(exception, System.Net.HttpStatusCode.Forbidden, 160014);
        Assert.Equal("You cannot forward a message whose content you cannot read", exception.Error!.Message);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, archive.Id, 10).Value);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [InlineData("own")]
    [InlineData("dm")]
    [InlineData("mention")]
    [Parity("160014")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAMessageTheBotCanReadWithoutTheIntent_IsAcceptedWithItsSnapshot(string exception)
    {
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bot = discord.ApplicationId;
        var (source, content, author) = exception switch
        {
            "own" => (general.Id, "words", bot),
            "dm" => (discord.Seed.DMChannel(alice).Id, "words", alice),
            _ => (general.Id, $"words <@{bot}>", alice),
        };
        var original = discord.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(source, author, content)).ValueOrThrow().Id;
        using var rest = discord.CreateRestClient();

        var forward = await rest.SendMessageAsync(general.Id, ForwardOf(source, original), cancellationToken: Ct);

        Assert.Equal(content, Assert.Single(forward.MessageSnapshots).Message.Content);
    }

    [Fact]
    [Parity("160014")]
    [Parity("50021")]
    public async Task SendMessageAsync_ForwardOfAThirdPartySystemMessageWithoutTheIntent_Returns50021First()
    {
        // Hypothesis (UR-128): the forwardable types are judged before the access to the content.
        await using var discord = WithoutContentIntent();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var system = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, guild.Member("alice"), string.Empty, Type: 7))
            .ValueOrThrow()
            .Id;
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, ForwardOf(general.Id, system), cancellationToken: Ct)
        );

        AssertError(exception, System.Net.HttpStatusCode.BadRequest, 50021);
    }

    [Fact]
    [Parity("message-content")]
    [Parity("160014")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task RestRead_DefaultApplication_ShowsAndForwardsEverythingWhateverTheSessionIntents()
    {
        // The criterion of the REST side is the application, not a session: a session without the intent is filtered, the REST answers are not.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var received = new TaskCompletionSource<Message>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.MessageCreate += message =>
        {
            received.TrySetResult(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var id = Full(discord, general.Id, alice, poll: false);
        await discord.Gateway.FlushAsync(Ct);

        var read = await client.Rest.GetMessageAsync(general.Id, id, cancellationToken: Ct);
        var forward = await client.Rest.SendMessageAsync(general.Id, ForwardOf(general.Id, id), cancellationToken: Ct);

        Assert.Equal(string.Empty, (await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Content);
        AssertReadable(read);
        Assert.Equal("secret", Assert.Single(forward.MessageSnapshots).Message.Content);
    }
}
