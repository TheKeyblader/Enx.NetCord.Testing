using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

public sealed class SendMessageTests
{
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Content_ReturnsTheMessageAndItIsReadBack()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);

        Assert.Equal("hello", message.Content);
        Assert.Equal(general.Id, message.ChannelId);
        Assert.Equal(discord.ApplicationId, message.Author.Id);
        Assert.True(message.Author.IsBot);
        Assert.Null(message.EditedAt);
        Assert.Equal(MessageType.Default, message.Type);
        Assert.Empty(message.Embeds);
        Assert.Empty(message.Attachments);
        var read = await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct);
        Assert.Equal("hello", read.Content);
        Assert.Equal(
            message.Id,
            Assert.IsType<TextGuildChannel>(await rest.GetChannelAsync(general.Id, cancellationToken: Ct)).LastMessageId
        );
        discord.Recorded.ShouldHaveRequestedOnce($"POST /channels/{general.Id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Message_PublishesOneMessageCreatedWithAuthorAndMembership()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var message = await rest.SendMessageAsync(general.Id, "hi", cancellationToken: Ct);

        var created = Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal(message.Id, created.Message.Id);
        Assert.Equal("hi", created.Message.Content);
        Assert.Equal(discord.ApplicationId, created.Author.Id);
        Assert.Equal(guild.Id, created.AuthorMember!.GuildId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_DirectMessageChannel_AcceptsTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var aliceId = discord.Seed.User("alice");
        using var rest = discord.CreateRestClient();
        var dm = await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct);

        var message = await rest.SendMessageAsync(dm.Id, "psst", cancellationToken: Ct);

        Assert.Equal("psst", (await rest.GetMessageAsync(dm.Id, message.Id, cancellationToken: Ct)).Content);
        Assert.Equal(message.Id, (await rest.GetDMChannelAsync(aliceId, cancellationToken: Ct)).LastMessageId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Embeds_AreReturnedAsRichEmbeds()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds =
                [
                    new EmbedProperties
                    {
                        Title = "Title",
                        Description = "Body",
                        Url = "https://example.test/page",
                        Color = new Color(0x336699),
                        Timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                        Footer = new EmbedFooterProperties { Text = "footer", IconUrl = "https://example.test/f.png" },
                        Author = new EmbedAuthorProperties { Name = "someone" },
                        Image = "https://example.test/i.png",
                        Fields =
                        [
                            new EmbedFieldProperties
                            {
                                Name = "n",
                                Value = "v",
                                Inline = true,
                            },
                        ],
                    },
                ],
            },
            cancellationToken: Ct
        );

        var embed = Assert.Single(message.Embeds);
        Assert.Equal(EmbedType.Rich, embed.Type);
        Assert.Equal("Title", embed.Title);
        Assert.Equal("Body", embed.Description);
        Assert.Equal("https://example.test/page", embed.Url);
        Assert.Equal(0x336699, embed.Color!.Value.RawValue);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), embed.Timestamp);
        Assert.Equal("footer", embed.Footer!.Text);
        Assert.Equal("someone", embed.Author!.Name);
        Assert.Equal("https://example.test/i.png", embed.Image!.Url);
        var field = Assert.Single(embed.Fields);
        Assert.Equal(("n", "v", true), (field.Name, field.Value, field.Inline));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EmbedOnly_IsNotEmpty()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Embeds = [new EmbedProperties { Title = "only" }] },
            cancellationToken: Ct
        );

        Assert.Equal(string.Empty, message.Content);
        Assert.Equal("only", Assert.Single(message.Embeds).Title);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_FlagsAndTts_KeepsTheCreatableBitsOnly()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "quiet",
                Tts = true,
                Flags = MessageFlags.SuppressEmbeds | MessageFlags.SuppressNotifications | MessageFlags.Crossposted,
            },
            cancellationToken: Ct
        );

        Assert.Equal(MessageFlags.SuppressEmbeds | MessageFlags.SuppressNotifications, message.Flags);
        Assert.True(message.IsTts);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Mentions_ReportsUsersRolesAndEveryone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var aliceId = guild.Member("alice");
        var roleId = guild.Role("mods");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(general.Id, $"<@{aliceId}> <@&{roleId}> <@!{aliceId}> @everyone", cancellationToken: Ct);

        Assert.Equal(aliceId, Assert.Single(message.MentionedUsers).Id);
        Assert.Equal([roleId], message.MentionedRoleIds);
        Assert.True(message.MentionEveryone);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_AllowedMentionsNone_MentionsNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var aliceId = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = $"<@{aliceId}> @everyone", AllowedMentions = AllowedMentionsProperties.None },
            cancellationToken: Ct
        );

        Assert.Empty(message.MentionedUsers);
        Assert.False(message.MentionEveryone);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_AllowedMentionsWithAUserList_MentionsOnlyThatUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var aliceId = guild.Member("alice");
        var bobId = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = $"<@{aliceId}> <@{bobId}>",
                AllowedMentions = new AllowedMentionsProperties
                {
                    AllowedUsers = [bobId],
                    AllowedRoles = [],
                    Everyone = false,
                },
            },
            cancellationToken: Ct
        );

        Assert.Equal(bobId, Assert.Single(message.MentionedUsers).Id);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Reply_SetsTheReferenceTheTypeAndMentionsTheRepliedAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var aliceId = guild.Member("alice");
        var original = general.Message("question", aliceId);
        using var rest = discord.CreateRestClient();

        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(original) },
            cancellationToken: Ct
        );

        Assert.Equal(MessageType.Reply, reply.Type);
        Assert.Equal(original, reply.MessageReference!.MessageId);
        Assert.Equal(general.Id, reply.MessageReference.ChannelId);
        Assert.Equal(guild.Id, reply.MessageReference.GuildId);
        Assert.Equal("question", reply.ReferencedMessage!.Content);
        Assert.Equal(aliceId, Assert.Single(reply.MentionedUsers).Id);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyWithRepliedUserDisallowed_DoesNotMentionTheAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("question", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "answer",
                MessageReference = MessageReferenceProperties.Reply(original),
                AllowedMentions = new AllowedMentionsProperties { ReplyMention = false },
            },
            cancellationToken: Ct
        );

        Assert.Empty(reply.MentionedUsers);
        Assert.Equal(MessageType.Reply, reply.Type);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyToAnUnknownMessage_Returns50035OnMessageReferenceAndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(999) },
                cancellationToken: Ct
            )
        );

        Assert.Equal("MESSAGE_REFERENCE_UNKNOWN_MESSAGE", Assert.Single(FieldErrors(exception, "message_reference")).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendMessageAsync_ReplyToThePinSystemMessage_Returns50035AndCreatesNothing(bool failIfNotExists)
    {
        // UR-153 (observed 2026-12-27 for type 6); that fail_if_not_exists changes nothing is a hypothesis.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var question = general.Message("question", discord.ApplicationId);
        using var rest = discord.CreateRestClient();
        await rest.PinMessageAsync(general.Id, question, cancellationToken: Ct);
        var notice = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Single(message => message.Type == MessageType.MessagePinned);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Content = "answer",
                    MessageReference = MessageReferenceProperties.Reply(notice.Id, failIfNotExists),
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        var error = Assert.Single(FieldErrors(exception, "message_reference"));
        Assert.Equal(("REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE", "Cannot reply to a system message"), (error.Code, error.Message));
        Assert.Equal(2, discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value.Length);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData(1, false)]
    [InlineData(7, false)]
    [InlineData(21, false)]
    [InlineData(46, false)]
    [InlineData(0, true)]
    [InlineData(19, true)]
    [InlineData(20, true)]
    [InlineData(23, true)]
    public async Task SendMessageAsync_ReplyByTargetType_RefusesSystemMessagesOnly(int type, bool accepted)
    {
        // UR-153 observed type 6 only: the other types are extrapolated (message.mdx, "cannot be a system message").
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var target = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, discord.ApplicationId, "target", Type: type))
            .Value.Id;
        using var rest = discord.CreateRestClient();

        var send = rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(target) },
            cancellationToken: Ct
        );

        if (accepted)
        {
            Assert.Equal(MessageType.Reply, (await send).Type);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<RestException>(() => send);
            Assert.Equal("REPLIES_CANNOT_REPLY_TO_SYSTEM_MESSAGE", Assert.Single(FieldErrors(exception, "message_reference")).Code);
        }
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyToAnUnknownMessageWithoutFailing_SendsANormalMessage()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(999, failIfNotExists: false) },
            cancellationToken: Ct
        );

        Assert.Equal(MessageType.Default, message.Type);
        Assert.Null(message.MessageReference);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyToAMessageOfAnotherChannel_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var elsewhere = other.Message("there", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "answer", MessageReference = MessageReferenceProperties.Reply(elsewhere) },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_NonceWithoutEnforcement_IsEchoedAndDoesNotDeduplicate()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var first = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "a",
                Nonce = new NonceProperties("n-1") { Unique = false },
            },
            cancellationToken: Ct
        );
        var second = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "a",
                Nonce = new NonceProperties("n-1") { Unique = false },
            },
            cancellationToken: Ct
        );

        Assert.Equal("n-1", first.Nonce);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EnforcedNonceSentTwice_ReturnsTheFirstMessageAndCreatesOne()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var first = await rest.SendMessageAsync(general.Id, new MessageProperties { Content = "a", Nonce = "same" }, cancellationToken: Ct);
        var second = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "b", Nonce = "same" },
            cancellationToken: Ct
        );

        Assert.Equal(first.Id, second.Id);
        Assert.Equal("a", second.Content);
        Assert.Single(Drain(subscription));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task SendMessageAsync_UnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(123456789, "hi", cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10003);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50001")]
    public async Task SendMessageAsync_ChannelOfAGuildTheBotIsNotIn_Returns403MissingAccess()
    {
        await using var discord = FakeDiscord.Create();
        var secret = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(secret.Id, "hi", cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, secret.Id, 10).Value);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("http:401")]
    public async Task MessageRoutes_WithoutCredentialsOrWithAnUnknownToken_Return401AndChangeNothing()
    {
        using var harness = Users.UsersTestSupport.CreateRealRoutesHarness();
        var guild = harness.Context.State.CreateGuild(new CreateGuildInput("Test", WithBot: true)).Value.Guild;
        var channel = harness
            .Context.State.CreateGuildChannel(StateCaller.Fixture, new CreateGuildChannelInput(guild.Id, ChannelKind.GuildText, "general"))
            .Value;
        var author = harness.Context.State.CreateUser(new CreateUserInput("alice"));
        var existing = harness
            .Context.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(channel.Id, author.Id, "kept"))
            .Value;
        using var anonymous = harness.CreateClient(rawToken: null);
        using var stranger = harness.CreateClient("NDM.other.token");

        foreach (var client in new[] { anonymous, stranger })
        {
            var attempts = new Func<Task>[]
            {
                async () => await client.GetMessagesAroundAsync(channel.Id, existing.Id, cancellationToken: Ct),
                () => client.SendMessageAsync(channel.Id, "x", cancellationToken: Ct),
                () => client.DeleteMessagesAsync(channel.Id, [existing.Id, existing.Id + 1], cancellationToken: Ct),
                () => client.GetMessageAsync(channel.Id, existing.Id, cancellationToken: Ct),
                () => client.ModifyMessageAsync(channel.Id, existing.Id, o => o.Content = "y", cancellationToken: Ct),
                () => client.DeleteMessageAsync(channel.Id, existing.Id, cancellationToken: Ct),
                () => client.CrosspostMessageAsync(channel.Id, existing.Id, cancellationToken: Ct),
            };
            foreach (var attempt in attempts)
            {
                var exception = await Assert.ThrowsAsync<RestException>(attempt);
                AssertError(exception, HttpStatusCode.Unauthorized, 0);
            }
        }

        var stored = harness.Context.State.ListMessages(StateCaller.Fixture, channel.Id, 10).Value;
        Assert.Equal("kept", Assert.Single(stored).Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50006")]
    public async Task SendMessageAsync_NothingToSend_Returns50006AndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", "{}");

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50006")]
    [InlineData("""{"content":""}""")]
    [InlineData("""{"content":null,"embeds":[]}""")]
    [InlineData("""{"content":null,"embeds":null,"components":[]}""")]
    public async Task SendRequest_EmptyContentVariants_Return50006(string body)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", body);

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    [InlineData("""{"content":true}""", "content", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"content":[]}""", "content", "STRING_TYPE_CONVERT")]
    [InlineData("""{"content":"hi","tts":"yes"}""", "tts", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"content":"hi","embeds":"x"}""", "embeds", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"content":"hi","embeds":[5]}""", "embeds.0", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"content":"hi","flags":"x"}""", "flags", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"content":"hi","allowed_mentions":5}""", "allowed_mentions", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"content":"hi","allowed_mentions":{"parse":["bots"]}}""", "allowed_mentions.parse.0", "ENUM_TYPE_COERCE")]
    [InlineData(
        """{"content":"hi","allowed_mentions":{"parse":["users"],"users":["1"]}}""",
        "allowed_mentions",
        "MESSAGE_ALLOWED_MENTIONS_PARSE_EXCLUSIVE"
    )]
    [InlineData("""{"content":"hi","allowed_mentions":{"users":["abc"]}}""", "allowed_mentions.users.0", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"content":"hi","message_reference":{}}""", "message_reference.message_id", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"content":"hi","message_reference":{"message_id":"abc"}}""", "message_reference.message_id", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"content":"hi","message_reference":{"message_id":"1","type":2}}""", "message_reference.type", "BASE_TYPE_CHOICES")]
    [InlineData(
        """{"content":"hi","message_reference":{"message_id":"1","type":1}}""",
        "message_reference.channel_id",
        "BASE_TYPE_REQUIRED"
    )]
    [InlineData("""{"content":"hi","nonce":true}""", "nonce", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"content":"hi","sticker_ids":["1","2","3","4"]}""", "sticker_ids", "BASE_TYPE_MAX_LENGTH")]
    public async Task SendRequest_InvalidField_Returns50035AtTheFieldPath(string body, string path, string code)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", body);

        Assert.Equal(code, FieldErrors(exception, path.Split('.')).First().Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_ContentOver2000_Returns50035MaxLengthOnContent()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new string('x', 2001), cancellationToken: Ct)
        );
        var accepted = await rest.SendMessageAsync(general.Id, new string('x', 2000), cancellationToken: Ct);

        var error = Assert.Single(FieldErrors(exception, "content"));
        Assert.Equal("BASE_TYPE_MAX_LENGTH", error.Code);
        Assert.Equal("Must be 2000 or fewer in length.", error.Message);
        Assert.Equal(2000, accepted.Content.Length);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_EmbedLimits_ReturnOneErrorPerOffendingPath()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var tooMany = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Embeds = Enumerable.Range(0, 11).Select(i => new EmbedProperties { Title = $"e{i}" }) },
                cancellationToken: Ct
            )
        );
        var longTitle = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Embeds = [new EmbedProperties { Title = new string('t', 257), Description = new string('d', 4097) }],
                },
                cancellationToken: Ct
            )
        );
        var tooManyFields = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Embeds =
                    [
                        new EmbedProperties
                        {
                            Fields = Enumerable.Range(0, 26).Select(i => new EmbedFieldProperties { Name = "n", Value = "v" }),
                        },
                    ],
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(tooMany, "embeds")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(longTitle, "embeds", "0", "title")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(longTitle, "embeds", "0", "description")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(tooManyFields, "embeds", "0", "fields")).Code);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_EmbedsOverTheSixThousandCharacterBudget_Return50035OnEmbeds()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        EmbedProperties Big() => new() { Description = new string('d', 3500) };

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Embeds = [Big(), Big()] }, cancellationToken: Ct)
        );

        Assert.Equal("MAX_EMBED_SIZE_EXCEEDED", Assert.Single(FieldErrors(exception, "embeds")).Code);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    [InlineData("""{"embeds":[{"url":"not a url"}]}""", "embeds.0.url", "URL_TYPE_INVALID_SCHEME")]
    [InlineData("""{"embeds":[{"url":"https://"}]}""", "embeds.0.url", "URL_TYPE_INVALID_URL")]
    [InlineData("""{"embeds":[{"color":16777216}]}""", "embeds.0.color", "NUMBER_TYPE_MAX")]
    [InlineData("""{"embeds":[{"fields":[{"name":"n"}]}]}""", "embeds.0.fields.0.value", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"embeds":[{"fields":[{"name":"","value":"v"}]}]}""", "embeds.0.fields.0.name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"embeds":[{"footer":{"text":5}}]}""", "embeds.0.footer.text", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"embeds":[{"author":"x"}]}""", "embeds.0.author", "MODEL_TYPE_CONVERT")]
    [InlineData("""{"embeds":[{"image":{"url":"https://"}}]}""", "embeds.0.image.url", "URL_TYPE_INVALID_URL")]
    public async Task SendRequest_InvalidEmbed_Returns50035AtTheNestedPath(string body, string path, string code)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", body);

        Assert.Equal(code, FieldErrors(exception, path.Split('.')).First().Code);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    // Observed on Discord for embeds.0.url = "x" (UR-011, step 1.e) and "ftp://…" (UR-129); the other rows are extrapolated.
    [InlineData("""{"url":"x"}""", "url", "x")]
    [InlineData("""{"url":"ftp://x.y/a"}""", "url", "ftp")]
    [InlineData("""{"url":"attachment://a.png"}""", "url", "attachment")]
    [InlineData("""{"url":"/a/b"}""", "url", "/a/b")]
    [InlineData("""{"author":{"name":"n","url":"mailto:a"}}""", "author.url", "mailto")]
    [InlineData("""{"author":{"name":"n","url":"ftp://x.y/a"}}""", "author.url", "ftp")]
    public async Task SendRequest_EmbedLinkWithoutASupportedScheme_ReturnsTheSchemeErrorThenTheUrlError(
        string embed,
        string field,
        string scheme
    )
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"embeds":[{{embed}}]}"""
        );

        var errors = FieldErrors(exception, ["embeds", "0", .. field.Split('.')]);
        (string, string)[] expected =
        [
            ("URL_TYPE_INVALID_SCHEME", $"Scheme \"{scheme}\" is not supported. Scheme must be one of ('http', 'https')."),
            ("URL_TYPE_INVALID_URL", "Not a well formed URL."),
        ];
        Assert.Equal(expected, errors.Select(e => (e.Code, e.Message)));
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    // Observed on Discord for embeds.0.image.url = "x" (UR-129); the other rows are extrapolated.
    [InlineData("""{"image":{"url":"x"}}""", "image.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")]
    [InlineData("""{"thumbnail":{"url":"data:x"}}""", "thumbnail.url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")]
    [InlineData("""{"footer":{"text":"t","icon_url":"x"}}""", "footer.icon_url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")]
    [InlineData("""{"author":{"name":"n","icon_url":"/a/b"}}""", "author.icon_url", "URL_TYPE_INVALID_URL", "Not a well formed URL.")]
    [InlineData(
        """{"image":{"url":"ftp://x.y/a.png"}}""",
        "image.url",
        "URL_TYPE_INVALID_SCHEME",
        "Scheme \"ftp\" is not supported. Scheme must be one of ('http', 'https')."
    )]
    public async Task SendRequest_InvalidEmbedMediaUrl_ReturnsASingleError(string embed, string field, string code, string message)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"embeds":[{{embed}}]}"""
        );

        var error = Assert.Single(FieldErrors(exception, ["embeds", "0", .. field.Split('.')]));
        Assert.Equal((code, message), (error.Code, error.Message));
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    // Conversion of a number observed on the edit of a message (UR-011, step 10); extrapolated to the creation and to other numbers.
    [InlineData("123", "123")]
    [InlineData("0", "0")]
    [InlineData("-1.50", "-1.50")]
    public async Task SendRequest_NumericContent_IsStoredAsItsText(string content, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(rest, HttpMethod.Post, $"/channels/{general.Id}/messages", $$"""{"content":{{content}}}""");

        Assert.Equal(expected, created.RootElement.GetProperty("content").GetString());
        Assert.Equal(expected, Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendRequest_UnknownParseValueAndExclusiveLists_ReturnTheMessagesObservedOnDiscord()
    {
        // Observed on Discord (UR-011, steps 1.c and 1.d); the roles variant of 1.c is extrapolated.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var unknown = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"hi","allowed_mentions":{"parse":["bots"]}}"""
        );
        var exclusive = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"content":"hi","allowed_mentions":{"parse":["users","roles"],"users":["1"],"roles":["2"]}}"""
        );

        Assert.Equal(
            "Value \"bots\" is not a valid enum value.",
            Assert.Single(FieldErrors(unknown, "allowed_mentions", "parse", "0")).Message
        );
        Assert.Equal(
            [
                "parse:[\"users\"] and users: [ids...] are mutually exclusive.",
                "parse:[\"roles\"] and roles: [ids...] are mutually exclusive.",
            ],
            FieldErrors(exclusive, "allowed_mentions").Select(e => e.Message)
        );
    }

    // The nonce keeps the JSON type it was sent with: observed on Discord for a number (UR-011, step 8), extrapolated for a string.
    // NetCord reads both forms as a string.
    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("MESSAGE_CREATE")]
    [InlineData("123", JsonValueKind.Number)]
    [InlineData("\"123\"", JsonValueKind.String)]
    [InlineData("9223372036854775807", JsonValueKind.Number)]
    [InlineData("-5", JsonValueKind.Number)]
    public async Task SendRequest_Nonce_IsReturnedInTheJsonTypeItWasSentWith(string nonce, JsonValueKind kind)
    {
        var text = nonce.Trim('"');
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var gateway = await Tests.Gateway.DispatchTestSupport.IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"a","nonce":{{nonce}}}"""
        );
        var id = ulong.Parse(created.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        using var read = await GetRawAsync(rest, $"/channels/{general.Id}/messages/{id}");
        using var listed = await GetRawAsync(rest, $"/channels/{general.Id}/messages");
        var dispatched = await Tests.Gateway.DispatchTestSupport.ReceiveDispatchAsync(gateway, "MESSAGE_CREATE");

        foreach (var message in new[] { created.RootElement, read.RootElement, listed.RootElement[0], dispatched })
        {
            Assert.Equal(kind, message.GetProperty("nonce").ValueKind);
            Assert.Equal(text, message.GetProperty("nonce").ToString());
        }

        Assert.Equal(text, (await rest.GetMessageAsync(general.Id, id, cancellationToken: Ct)).Nonce);
    }

    [Theory]
    [Parity("POST /channels/{channel_id}/messages")]
    [InlineData("456", "\"456\"", JsonValueKind.String)]
    [InlineData("\"456\"", "456", JsonValueKind.Number)]
    public async Task SendRequest_EnforcedNonceRepeatedInAnotherType_ReturnsTheFirstMessageWithTheNonceAsSent(
        string first,
        string second,
        JsonValueKind kind
    )
    {
        // Observed on Discord for 456 then "456" (UR-129); the other order is extrapolated.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"a","nonce":{{first}},"enforce_nonce":true}"""
        );
        using var repeated = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$"""{"content":"b","nonce":{{second}},"enforce_nonce":true}"""
        );

        Assert.Equal(created.RootElement.GetProperty("id").GetString(), repeated.RootElement.GetProperty("id").GetString());
        Assert.Equal(kind, repeated.RootElement.GetProperty("nonce").ValueKind);
        Assert.Equal("456", repeated.RootElement.GetProperty("nonce").ToString());
        Assert.Equal("a", repeated.RootElement.GetProperty("content").GetString());
        Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendRequest_InvalidChannelId_Returns50035OnChannelId()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(rest, HttpMethod.Post, $"/channels/{"abc"}/messages", """{"content":"x"}""");

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "channel_id")).Code);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50109")]
    public async Task SendRequest_BodyThatIsNotJson_Returns50109()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var content = new StringContent("{nope", Encoding.UTF8, "application/json");

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
        {
            await using var stream = await rest.SendRequestAsync(
                HttpMethod.Post,
                content,
                $"/channels/{general.Id}/messages",
                cancellationToken: Ct
            );
        });

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Multipart_StoresTheAttachmentsAndReturnsTheirMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var bytes = "hello, file"u8.ToArray();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "with a file",
                Attachments =
                [
                    new AttachmentProperties("hello.txt", new MemoryStream(bytes)) { Description = "a greeting" },
                    new AttachmentProperties("second.bin", new MemoryStream(new byte[300])),
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal("with a file", message.Content);
        Assert.Equal(2, message.Attachments.Count);
        var first = message.Attachments[0];
        Assert.Equal("hello.txt", first.FileName);
        Assert.Equal(bytes.Length, first.Size);
        Assert.Equal("a greeting", first.Description);
        Assert.Equal($"https://cdn.discordapp.com/attachments/{general.Id}/{first.Id}/hello.txt", first.Url);
        Assert.StartsWith("https://media.discordapp.net/attachments/", first.ProxyUrl, StringComparison.Ordinal);
        Assert.Equal(300, message.Attachments[1].Size);
        Assert.NotEqual(first.Id, message.Attachments[1].Id);
        var read = await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct);
        Assert.Equal(["hello.txt", "second.bin"], read.Attachments.Select(a => a.FileName));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_MultipartWithoutContent_IsNotEmpty()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Attachments = [new AttachmentProperties("only.txt", new MemoryStream([1, 2, 3]))] },
            cancellationToken: Ct
        );

        Assert.Equal(string.Empty, message.Content);
        Assert.Equal(3, Assert.Single(message.Attachments).Size);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_MultipartWithANonAsciiFileName_KeepsTheName()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Attachments = [new AttachmentProperties("é à.txt", new MemoryStream([1]))] },
            cancellationToken: Ct
        );

        Assert.Equal("é à.txt", Assert.Single(message.Attachments).FileName);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendRequest_MultipartWithNonContiguousFileIndexes_PairsEachFileWithItsMetadata()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var content = new MultipartFormDataContent
        {
            {
                new StringContent(
                    """{"content":"gaps","attachments":[{"id":5,"filename":"five.txt","description":"the sixth"}]}""",
                    Encoding.UTF8,
                    "application/json"
                ),
                "payload_json"
            },
            { new ByteArrayContent([1]), "files[0]", "zero.txt" },
            { new ByteArrayContent([1, 2, 3, 4, 5]), "files[5]", "ignored-name.txt" },
        };

        using var json = await SendMultipartAsync(rest, content, general.Id);

        var attachments = json.RootElement.GetProperty("attachments").EnumerateArray().ToList();
        Assert.Equal(["zero.txt", "five.txt"], attachments.Select(a => a.GetProperty("filename").GetString()));
        Assert.Equal(5, attachments[1].GetProperty("size").GetInt32());
        Assert.Equal("the sixth", attachments[1].GetProperty("description").GetString());
        Assert.False(attachments[0].TryGetProperty("description", out _));
    }

    private static async Task<System.Text.Json.JsonDocument> SendMultipartAsync(RestClient rest, HttpContent content, ulong channelId)
    {
        await using var stream = await rest.SendRequestAsync(
            HttpMethod.Post,
            content,
            $"/channels/{channelId}/messages",
            cancellationToken: Ct
        );
        return await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: Ct);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Multipart_JournalKeepsThePayloadJsonWithoutTheFileBytes()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "c", Attachments = [new AttachmentProperties("f.txt", new MemoryStream([9, 9]))] },
            cancellationToken: Ct
        );

        var recorded = Assert.Single(discord.Recorded.Requests);
        Assert.Equal("c", recorded.RequestBody!.Value.GetProperty("content").GetString());
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_ElevenFiles_Returns50035OnAttachments()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Content = "many",
                    Attachments = Enumerable
                        .Range(0, 11)
                        .Select(i => new AttachmentProperties($"f{i}.txt", new MemoryStream([1])))
                        .ToArray(),
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "attachments")).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }
}
