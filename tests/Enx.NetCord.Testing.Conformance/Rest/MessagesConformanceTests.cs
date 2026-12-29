using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>Message routes driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI contract.</summary>
[Trait("Category", "Conformance")]
public sealed class MessagesConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Content_ReturnsTheMessageAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);

        Assert.Equal("hello", message.Content);
        Assert.Equal(general.Id, message.ChannelId);
        Assert.Equal(discord.ApplicationId, message.Author.Id);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EmbedAndReply_ConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var first = await rest.SendMessageAsync(general.Id, "first", cancellationToken: Ct);

        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "second",
                Embeds =
                [
                    new EmbedProperties
                    {
                        Title = "Title",
                        Description = "Body",
                        Color = new Color(0x112233),
                    },
                ],
                MessageReference = MessageReferenceProperties.Reply(first.Id),
            },
            cancellationToken: Ct
        );

        Assert.Single(reply.Embeds);
        Assert.Equal(first.Id, reply.MessageReference?.MessageId);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    // PAR-INT-09: the request schemas take these nulls, the response schemas do not. NetCord never writes them: the request is raw.
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("component:2")]
    [Parity("component:3")]
    [Parity("component:8")]
    public async Task SendRequestAsync_ComponentFieldsSentAsNull_ConformsToTheComponentResponses()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        using var created = await rest.SendRequestAsync(
            HttpMethod.Post,
            new StringContent(
                """
                {"components":[
                  {"type":1,"components":[
                    {"type":2,"style":1,"custom_id":"go","label":null,"url":null,"emoji":{"name":"👋"}},
                    {"type":2,"style":5,"custom_id":null,"label":"Docs","url":"https://example.com","emoji":null}]},
                  {"type":1,"components":[{"type":3,"custom_id":"pick","placeholder":null,"options":[
                    {"label":"A","value":"a","description":null,"emoji":null,"default":null}]}]},
                  {"type":1,"components":[{"type":8,"custom_id":"where","placeholder":null,"default_values":null,"channel_types":null}]}]}
                """,
                System.Text.Encoding.UTF8,
                "application/json"
            ),
            $"/channels/{general.Id}/messages",
            cancellationToken: Ct
        );

        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_Poll_ShowsItOnSendAndReadAndConformsToPollResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "Favorite?" },
                    [
                        new MessagePollAnswerProperties(
                            new MessagePollMediaProperties { Text = "Tea", Emoji = EmojiProperties.Standard("🍵") }
                        ),
                        new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "Coffee" }),
                    ]
                )
                {
                    AllowMultiselect = true,
                    DurationInHours = 2,
                },
            },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal([1, 2], sent.Poll!.Answers.Select(answer => answer.AnswerId));
        Assert.Equal("Favorite?", read.Poll!.Question.Text);
        Assert.True(read.Poll.AllowMultiselect);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    // The refusal of the sticker sent: UR-179.
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("50081")]
    public async Task SendMessageAsync_Sticker_ShowsItsItemAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, new MessageProperties { StickerIds = [sticker] }, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Content = "hi", cancellationToken: Ct);
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { StickerIds = [424242] }, cancellationToken: Ct)
        );

        Assert.Equal("wave", Assert.Single(sent.Stickers).Name);
        Assert.Equal(sticker, Assert.Single(read.Stickers).Id);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(50081, refused.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_WithoutTheMessageContentIntent_ReturnsAnEmptiedMessageThatConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var id = general.Message("secret", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var message = await rest.GetMessageAsync(general.Id, id, cancellationToken: Ct);

        Assert.Equal(string.Empty, message.Content);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    // The spec enumeration lacks FORWARD (1): see the MessageReferenceType entry of ContractExceptions. The behaviour of a forward (refusals,
    // immutability, nesting) is proven by tests/Enx.NetCord.Testing.Tests/Rest/Messages/ForwardMessageTests.cs.
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_Forward_ShowsTheSnapshotOnSendAndReadAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var original = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = $"original <@{alice}>",
                Embeds = [new EmbedProperties { Title = "Title" }],
                Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1, 2, 3]))],
                Components = [new ActionRowProperties([new ButtonProperties("a", "Label", ButtonStyle.Primary)])],
                StickerIds = [sticker],
            },
            cancellationToken: Ct
        );
        await rest.ModifyMessageAsync(general.Id, original.Id, o => o.Content = $"edited <@{alice}>", cancellationToken: Ct);

        var sent = await rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original.Id) },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(archive.Id, sent.Id, cancellationToken: Ct);

        foreach (var forward in new[] { sent, read })
        {
            Assert.True(forward.Flags.HasFlag(MessageFlags.HasSnapshot));
            Assert.Equal(MessageReferenceType.Forward, forward.MessageReference!.Type);
            Assert.Equal(original.Id, forward.MessageReference.MessageId);
            Assert.Equal(general.Id, forward.MessageReference.ChannelId);
            Assert.Equal(guild.Id, forward.MessageReference.GuildId);
            Assert.Null(forward.ReferencedMessage);
            var snapshot = Assert.Single(forward.MessageSnapshots).Message;
            Assert.Equal($"edited <@{alice}>", snapshot.Content);
            Assert.NotNull(snapshot.EditedAt);
            Assert.Equal(alice, Assert.Single(snapshot.MentionedUsers).Id);
            Assert.Equal("Title", Assert.Single(snapshot.Embeds).Title);
            Assert.Equal("pic.png", Assert.Single(snapshot.Attachments).FileName);
            Assert.Single(snapshot.Components);
            Assert.Equal(sticker, Assert.Single(snapshot.Stickers).Id);
        }

        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EmbedOfAnUploadedFile_RewritesTheUrlAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds = [new EmbedProperties { Image = new EmbedImageProperties("attachment://pic.png") }],
                Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1, 2, 3]))],
            },
            cancellationToken: Ct
        );

        Assert.Equal(sent.Attachments[0].Url, Assert.Single(sent.Embeds).Image!.Url);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("component:validation")]
    public async Task SendMessageAsync_ComponentsV2Layout_ConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var section = new ComponentSectionProperties(
            new ComponentSectionThumbnailProperties("https://example.com/a.png") { Description = "alt", Spoiler = true }
        )
        {
            new TextDisplayProperties("# Title"),
        };
        var container = new ComponentContainerProperties([
            section,
            new MediaGalleryProperties([
                new("attachment://pic.png") { Description = "inside", Spoiler = true },
                new("https://example.com/b.png"),
            ]),
            new FileDisplayProperties("attachment://pic.png"),
            new ComponentSeparatorProperties { Divider = false, Spacing = ComponentSeparatorSpacingSize.Large },
        ])
        {
            AccentColor = new Color(0x123456),
        };

        var message = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Flags = MessageFlags.IsComponentsV2,
                Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1, 2, 3]))],
                Components = [container, new ComponentSeparatorProperties(), new TextDisplayProperties("footer")],
            },
            cancellationToken: Ct
        );

        Assert.Equal(3, message.Components.Count);
        Assert.True(message.Flags.HasFlag(MessageFlags.IsComponentsV2));
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("component:validation")]
    public async Task ModifyMessageAsync_SettingComponentsV2ThenReadingBack_ConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "legacy", cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(
            general.Id,
            sent.Id,
            options =>
            {
                options.Content = string.Empty; // NetCord never sends null: an empty content resets it
                options.Flags = MessageFlags.IsComponentsV2;
                options.Components =
                [
                    new ComponentContainerProperties([
                        new TextDisplayProperties("v2"),
                        new MediaGalleryProperties([new("https://example.com/c.png")]),
                    ])
                    {
                        Spoiler = true,
                    },
                ];
            },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.True(edited.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.Equal(string.Empty, read.Content);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}/messages/{message_id}");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_ComponentsV2WithContent_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties
                {
                    Flags = MessageFlags.IsComponentsV2,
                    Content = "legacy",
                    Components = [new TextDisplayProperties("v2")],
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("40005")]
    public async Task SendMessageAsync_FileOverTheLimit_Returns40005WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var big = new AttachmentProperties("big.bin", new MemoryStream(new byte[(20 * 1024 * 1024) + 1]));

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Attachments = [big] }, cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, exception.StatusCode);
        Assert.Equal(40005, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task SendMessageAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(123456789, "hello", cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50006")]
    public async Task SendMessageAsync_EmptyMessage_Returns50006WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties(), cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50006, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_SentMessage_ReturnsItAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);

        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(sent.Id, read.Id);
        Assert.Equal("hello", read.Content);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("10008")]
    public async Task GetMessageAsync_UnknownMessage_Returns10008WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(general.Id, 123456789, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal(10008, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task GetMessagesAsync_SeededMessages_ReturnsThemNewestFirstAndConformsToMessageResponseArray()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.Message("m1", alice);
        var second = general.Message("m2", alice);
        using var rest = discord.CreateRestClient();

        var messages = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);

        Assert.Equal([second, first], messages.Select(m => m.Id));
        Assert.All(messages, m => Assert.Equal(alice, m.Author.Id));
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task GetMessagesAsync_EmptyChannel_ReturnsNothingAndConformsToMessageResponseArray()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var messages = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);

        Assert.Empty(messages);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task GetMessagesAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () => await rest.GetMessagesAsync(123456789).ToListAsync(Ct));

        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_OwnMessage_ReturnsTheEditedMessageAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "v1", cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Content = "v2", cancellationToken: Ct);

        Assert.Equal("v2", edited.Content);
        Assert.NotNull(edited.EditedAt);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_WithComponents_ShowsThemOnSendEditAndReadAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        ActionRowProperties Row(string customId) => new([new ButtonProperties(customId, "Label", ButtonStyle.Primary)]);

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "Panel", Components = [Row("a"), new StringMenuProperties("menu", [new("A", "a")])] },
            cancellationToken: Ct
        );
        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Components = [Row("b")], cancellationToken: Ct);
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(2, sent.Components.Count);
        Assert.Single(edited.Components);
        Assert.Single(read.Components);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}/messages/{message_id}");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_ComponentsWithSnowflakes_ConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Emoji("wave", options: new SeededEmojiOptions { Animated = true });
        var alice = guild.Member("alice");
        var role = guild.Role("mods");
        using var rest = discord.CreateRestClient();

        // NetCord sends the IDs as numbers; the response schemas want strings (PAR-INT-10).
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Components =
                [
                    new ActionRowProperties([
                        new ButtonProperties("go", EmojiProperties.Custom(wave), ButtonStyle.Primary),
                        new PremiumButtonProperties(123456789012345678),
                    ]),
                    new StringMenuProperties("pick", [new("A", "a") { Emoji = EmojiProperties.Custom(wave) }]),
                    new UserMenuProperties("users") { DefaultValues = [alice] },
                    new RoleMenuProperties("roles") { DefaultValues = [role] },
                    new MentionableMenuProperties("mentionables") { DefaultValues = [new(alice, MentionableValueType.User)] },
                ],
            },
            cancellationToken: Ct
        );
        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Components = [new ChannelMenuProperties("channels") { DefaultValues = [general.Id] }] },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(5, read.Components.Count);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
        ContractAssert.Conforms(discord, "GET /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("10008")]
    public async Task ModifyMessageAsync_UnknownMessage_Returns10008WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(general.Id, 123456789, o => o.Content = "v2", cancellationToken: Ct)
        );

        Assert.Equal(10008, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    public async Task DeleteMessageAsync_OwnMessage_Returns204WithoutABody()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "bye", cancellationToken: Ct);

        await rest.DeleteMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("10008")]
    public async Task DeleteMessageAsync_UnknownMessage_Returns10008WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteMessageAsync(general.Id, 123456789, cancellationToken: Ct)
        );

        Assert.Equal(10008, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50021")]
    public async Task DeleteMessageAsync_NonDeletableSystemMessage_Returns50021WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var system = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, discord.ApplicationId, string.Empty, Type: 1))
            .Value;
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteMessageAsync(general.Id, system.Id, cancellationToken: Ct)
        );

        Assert.Equal(50021, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /channels/{channel_id}/messages/{message_id}");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    public async Task DeleteMessagesAsync_SeveralMessages_Returns204WithoutABody()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var a = general.Message("a", alice);
        var b = general.Message("b", alice);
        using var rest = discord.CreateRestClient();

        await rest.DeleteMessagesAsync(general.Id, [a, b], cancellationToken: Ct);

        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages/bulk-delete");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    [Parity("10003")]
    public async Task DeleteMessagesAsync_UnknownChannel_Returns10003WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteMessagesAsync(123456789, [1, 2], cancellationToken: Ct));

        Assert.Equal(10003, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages/bulk-delete");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("50001")]
    public async Task CrosspostMessageAsync_TextChannel_Returns50001WithTheDiscordErrorEnvelope()
    {
        // Observed on Discord (UR-011, step 3).
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "news", cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CrosspostMessageAsync(general.Id, sent.Id, cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Equal(50001, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages/{message_id}/crosspost");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50008")]
    public async Task SendMessageAsync_Category_Returns50008WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var lobby = discord.Seed.Guild("Test").Category("Lobby");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(lobby.Id, "hello", cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50008, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50008")]
    public async Task SendMessageAsync_Forum_Returns50008WithTheDiscordErrorEnvelope()
    {
        // Observed on Discord (UR-011, step 9.f): a forum answers as a channel without chat, not 40058.
        await using var discord = FakeDiscord.Create();
        var ideas = discord.Seed.Guild("Test").ForumChannel("ideas");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(ideas.Id, "hello", cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50008, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_VoiceChannelChat_ReturnsTheMessageAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var lounge = discord.Seed.Guild("Test").VoiceChannel("lounge");
        using var rest = discord.CreateRestClient();

        var message = await rest.SendMessageAsync(lounge.Id, "hello", cancellationToken: Ct);

        Assert.Equal(lounge.Id, message.ChannelId);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("40033")]
    public async Task CrosspostMessageAsync_SecondCrosspost_Returns40033WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(news.Id, "breaking", cancellationToken: Ct);
        await rest.CrosspostMessageAsync(news.Id, sent.Id, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.CrosspostMessageAsync(news.Id, sent.Id, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(40033, exception.Error!.Code);
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages/{message_id}/crosspost");
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    public async Task CrosspostMessageAsync_AnnouncementChannel_ReturnsTheMessageAndConformsToMessageResponse()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Test").AnnouncementChannel("news");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(news.Id, "breaking", cancellationToken: Ct);

        var crossposted = await rest.CrosspostMessageAsync(news.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(sent.Id, crossposted.Id);
        Assert.Equal(news.Id, crossposted.ChannelId);
        Assert.True(crossposted.Flags.HasFlag(MessageFlags.Crossposted));
        ContractAssert.Conforms(discord, "POST /channels/{channel_id}/messages/{message_id}/crosspost");
    }
}
