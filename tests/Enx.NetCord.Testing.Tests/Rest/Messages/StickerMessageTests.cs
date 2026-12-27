using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>M1-REST-03E: the stickers of a message (<c>sticker_ids</c> when it is sent, <c>sticker_items</c> wherever it is shown).</summary>
public sealed class StickerMessageTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const GatewayIntents GuildMessages = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent;
    private const string LegacyCode = "MESSAGE_CANNOT_USE_LEGACY_FIELDS_WITH_COMPONENTS_V2";

    private static (ulong Channel, ulong Sticker) SeedSticker(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        return (guild.TextChannel("general").Id, guild.Sticker("wave"));
    }

    private static MessageProperties Stickers(params ulong[] ids) => new() { StickerIds = ids };

    private static void AssertStickers(
        IReadOnlyList<MessageSticker> actual,
        params (ulong Id, string Name, StickerFormat Format)[] expected
    ) => Assert.Equal(expected, actual.Select(sticker => (sticker.Id, sticker.Name, sticker.Format)));

    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("MESSAGE_CREATE")]
    public async Task SendMessageAsync_GuildSticker_ShowsItInTheResponseTheReadsAndMessageCreate()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var sent = await client.Rest.SendMessageAsync(
            channel,
            new MessageProperties { Content = "hi", StickerIds = [sticker] },
            cancellationToken: Ct
        );
        var read = await client.Rest.GetMessageAsync(channel, sent.Id, cancellationToken: Ct);
        var listed = await client.Rest.GetMessagesAsync(channel).ToListAsync(Ct);
        await discord.Gateway.FlushAsync(Ct);

        foreach (var message in new[] { sent, read, Assert.Single(listed), Assert.Single(created) })
        {
            AssertStickers(message.Stickers, (sticker, "wave", StickerFormat.Png));
        }
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50006")]
    public async Task SendMessageAsync_ThreeStickersAndNothingElse_KeepsThemInTheOrderSent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var png = guild.Sticker("png");
        var lottie = guild.Sticker("lottie", options: new() { Format = StickerFormat.Lottie });
        var gif = guild.Sticker("gif", options: new() { Format = StickerFormat.Gif });
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, Stickers(gif, png, lottie), cancellationToken: Ct);

        Assert.Empty(sent.Content);
        AssertStickers(
            sent.Stickers,
            (gif, "gif", StickerFormat.Gif),
            (png, "png", StickerFormat.Png),
            (lottie, "lottie", StickerFormat.Lottie)
        );
    }

    // UR-179.
    [Fact]
    [Parity(CreateRoute)]
    public async Task SendMessageAsync_RepeatedStickerId_KeepsEachOccurrence()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(channel, Stickers(sticker, sticker), cancellationToken: Ct);

        AssertStickers(sent.Stickers, (sticker, "wave", StickerFormat.Png), (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task SendRequest_MessageWithoutStickers_WritesNeitherStickerItemsNorStickers()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();

        using var plain = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{channel}/messages",
            """{"content":"hi","sticker_ids":[]}"""
        );
        using var withSticker = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{channel}/messages",
            $$"""{"sticker_ids":["{{sticker}}"]}"""
        );

        Assert.False(plain.RootElement.TryGetProperty("sticker_items", out _));
        Assert.False(plain.RootElement.TryGetProperty("stickers", out _));
        Assert.False(withSticker.RootElement.TryGetProperty("stickers", out _));
        var item = Assert.Single(withSticker.RootElement.GetProperty("sticker_items").EnumerateArray());
        Assert.Equal(["id", "name", "format_type"], item.EnumerateObject().Select(property => property.Name));
        Assert.Equal(Id(sticker), item.GetProperty("id").GetString());
        Assert.Equal(1, item.GetProperty("format_type").GetInt32());
    }

    // UR-179.
    [Theory]
    [InlineData("unknown")]
    [InlineData("other-guild")]
    [InlineData("guild-without-bot")]
    [InlineData("unavailable")]
    [InlineData("valid-then-unknown")]
    [InlineData("dm")]
    [InlineData("group-dm")]
    [Parity(CreateRoute)]
    [Parity("50081")]
    public async Task SendMessageAsync_StickerTheMessageCannotTake_Is50081AndWritesNothing(string refused)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Sticker("wave");
        var alice = guild.Member("alice");
        var (channel, stickers) = refused switch
        {
            "unknown" => (general.Id, new ulong[] { 424242 }),
            "other-guild" => (general.Id, [discord.Seed.Guild("Other").Sticker("other")]),
            "guild-without-bot" => (general.Id, [discord.Seed.Guild("Elsewhere", withBot: false).Sticker("away")]),
            "unavailable" => (general.Id, [guild.Sticker("lost", options: new() { Available = false })]),
            "valid-then-unknown" => (general.Id, [wave, 424242]),
            "dm" => (discord.Seed.DMChannel(alice).Id, [wave]),
            _ => (discord.Seed.GroupDMChannel([alice, discord.Seed.User("bob")]).Id, [wave]),
        };
        using var client = discord.CreateGatewayClient(
            new() { Intents = GuildMessages | GatewayIntents.DirectMessages | GatewayIntents.MessageContent }
        );
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            client.Rest.SendMessageAsync(channel, new MessageProperties { Content = "hi", StickerIds = stickers }, cancellationToken: Ct)
        );
        await discord.Gateway.FlushAsync(Ct);

        AssertError(exception, HttpStatusCode.BadRequest, 50081);
        Assert.Equal("Invalid sticker sent", exception.Error!.Message);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, channel, limit: 100).Value);
        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_CREATE");
    }

    // UR-179: the rank of 50081.
    [Theory]
    [InlineData("unknown-channel", HttpStatusCode.NotFound, 10003)]
    [InlineData("channel-without-bot", HttpStatusCode.Forbidden, 50001)]
    [InlineData("category", HttpStatusCode.BadRequest, 50008)]
    [InlineData("four-stickers", HttpStatusCode.BadRequest, 50035)]
    [InlineData("invalid-content", HttpStatusCode.BadRequest, 50035)]
    [InlineData("unknown-reply-target", HttpStatusCode.BadRequest, 50035)]
    [InlineData("unknown-forward-source", HttpStatusCode.BadRequest, 50035)]
    [Parity(CreateRoute)]
    [Parity("50081")]
    public async Task SendMessageAsync_InvalidStickerAndAnotherRefusal_AnswersTheOtherOne(string other, HttpStatusCode status, int code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var category = guild.Category("text");
        var hidden = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        using var rest = discord.CreateRestClient();
        var channel = other switch
        {
            "unknown-channel" => 424242UL,
            "channel-without-bot" => hidden.Id,
            "category" => category.Id,
            _ => general.Id,
        };
        var message = new MessageProperties
        {
            Content = other == "invalid-content" ? new string('a', 2001) : "hi",
            StickerIds = other == "four-stickers" ? [1, 2, 3, 4] : [1],
            MessageReference = other switch
            {
                "unknown-reply-target" => MessageReferenceProperties.Reply(424242),
                "unknown-forward-source" => MessageReferenceProperties.Forward(general.Id, 424242),
                _ => null,
            },
        };

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(channel, message, cancellationToken: Ct));

        AssertError(exception, status, code);
    }

    // UR-180.
    [Fact]
    [Parity(CreateRoute)]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_StickerRenamedThenDeleted_StillShowsItAsItWasSent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, Stickers(sticker), cancellationToken: Ct);

        await rest.ModifyGuildStickerAsync(guild.Id, sticker, o => o.Name = "renamed", cancellationToken: Ct);
        var renamed = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        await rest.DeleteGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        var deleted = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        var listed = await rest.GetMessagesAsync(general.Id).ToListAsync(Ct);

        foreach (var message in new[] { renamed, deleted, Assert.Single(listed) })
        {
            AssertStickers(message.Stickers, (sticker, "wave", StickerFormat.Png));
        }
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task SendMessageAsync_SameEnforcedNonce_ReturnsTheStickersOfTheFirstMessage()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var first = await rest.SendMessageAsync(
            channel,
            new MessageProperties
            {
                StickerIds = [sticker],
                Nonce = new NonceProperties("n") { Unique = true },
            },
            cancellationToken: Ct
        );

        // The duplicate is found before anything of the second request is judged, its sticker included.
        var second = await rest.SendMessageAsync(
            channel,
            new MessageProperties
            {
                StickerIds = [424242],
                Nonce = new NonceProperties("n") { Unique = true },
            },
            cancellationToken: Ct
        );

        Assert.Equal(first.Id, second.Id);
        AssertStickers(second.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("MESSAGE_CREATE")]
    [Parity("interaction:2/message")]
    [Parity("field:resolved")]
    public async Task ForwardOfAStickerMessage_ShowsTheStickersInTheSnapshotEverywhere()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        var created = new ConcurrentQueue<Message>();
        client.MessageCreate += message =>
        {
            created.Enqueue(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var original = await client.Rest.SendMessageAsync(general.Id, Stickers(sticker), cancellationToken: Ct);

        var forward = await client.Rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original.Id) },
            cancellationToken: Ct
        );
        var read = await client.Rest.GetMessageAsync(archive.Id, forward.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        MessageCommandInteraction? received = null;
        await discord
            .Interactions.MessageCommand("Bookmark", alice, forward.Id)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<MessageCommandInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        var dispatched = Assert.Single(created, message => message.Id == forward.Id);
        foreach (var message in new[] { forward, read, dispatched, received!.Data.TargetMessage })
        {
            Assert.Empty(message.Stickers);
            AssertStickers(Assert.Single(message.MessageSnapshots).Message.Stickers, (sticker, "wave", StickerFormat.Png));
        }
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("MESSAGE_CREATE")]
    [Parity("interaction:2/message")]
    [Parity("field:resolved")]
    public async Task ReplyToAStickerMessage_ShowsTheStickersOfTheReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var original = await rest.SendMessageAsync(general.Id, Stickers(sticker), cancellationToken: Ct);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(original.Id) },
            cancellationToken: Ct
        );
        var dispatch = await ReceiveDispatchAsync(connection, "MESSAGE_CREATE");
        MessageCommandInteraction? received = null;
        await discord
            .Interactions.MessageCommand("Bookmark", alice, original.Id)
            .ExecuteAsync(
                i =>
                {
                    received = Assert.IsType<MessageCommandInteraction>(i);
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        AssertStickers(reply.ReferencedMessage!.Stickers, (sticker, "wave", StickerFormat.Png));
        AssertStickers(received!.Data.TargetMessage.Stickers, (sticker, "wave", StickerFormat.Png));
        Assert.False(dispatch.TryGetProperty("sticker_items", out _));
        var item = Assert.Single(dispatch.GetProperty("referenced_message").GetProperty("sticker_items").EnumerateArray());
        Assert.Equal(Id(sticker), item.GetProperty("id").GetString());
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/pins")]
    [Parity("POST /channels/{channel_id}/messages/{message_id}/crosspost")]
    [Parity("MESSAGE_UPDATE")]
    public async Task PinAndCrosspost_OfAStickerMessage_ShowTheStickers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var news = guild.AnnouncementChannel("news");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(news.Id, Stickers(sticker), cancellationToken: Ct);
        await rest.PinMessageAsync(news.Id, sent.Id, cancellationToken: Ct);
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        var crossposted = await rest.CrosspostMessageAsync(news.Id, sent.Id, cancellationToken: Ct);
        var update = await ReceiveDispatchAsync(connection, "MESSAGE_UPDATE");
        var pins = await rest.GetChannelPinsAsync(news.Id, cancellationToken: Ct).ToListAsync(Ct);

        AssertStickers(crossposted.Stickers, (sticker, "wave", StickerFormat.Png));
        AssertStickers(Assert.Single(pins).Message.Stickers, (sticker, "wave", StickerFormat.Png));
        Assert.Equal(Id(sticker), Assert.Single(update.GetProperty("sticker_items").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    [Parity("message-content")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessageAsync_WithoutTheMessageContentIntent_KeepsTheStickers()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = GatewayIntents.GuildUsers });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        var message = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, alice, "secret", StickerIds: [sticker]))
            .Value;
        using var rest = discord.CreateRestClient();

        var read = await rest.GetMessageAsync(general.Id, message.Id, cancellationToken: Ct);

        Assert.Empty(read.Content);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("MESSAGE_UPDATE")]
    public async Task ModifyMessageAsync_Content_KeepsTheStickersEvenWhenItEmptiesIt()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            channel,
            new MessageProperties { Content = "hi", StickerIds = [sticker] },
            cancellationToken: Ct
        );
        using var connection = await IdentifyRawAsync(discord, GatewayIntents.GuildMessages);

        var edited = await rest.ModifyMessageAsync(channel, sent.Id, o => o.Content = "", cancellationToken: Ct);
        var update = await ReceiveDispatchAsync(connection, "MESSAGE_UPDATE");

        Assert.Empty(edited.Content);
        AssertStickers(edited.Stickers, (sticker, "wave", StickerFormat.Png));
        Assert.Single(update.GetProperty("sticker_items").EnumerateArray());
    }

    // UR-180: an edit adds or replaces no sticker.
    [Theory]
    [InlineData("other")]
    [InlineData("unknown")]
    [InlineData("added")]
    [InlineData("removed-one")]
    [InlineData("reordered")]
    [InlineData("repeated")]
    [Parity(EditRoute)]
    [Parity("50080")]
    public async Task SendRequest_PatchWithAnotherStickerList_Is50080AndWritesNothing(string change)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var wave = guild.Sticker("wave");
        var smile = guild.Sticker("smile");
        var other = guild.Sticker("other");
        using var client = discord.CreateGatewayClient(new() { Intents = GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sent = await client.Rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "hi", StickerIds = [wave, smile] },
            cancellationToken: Ct
        );
        ulong[] ids = change switch
        {
            "other" => [other],
            "unknown" => [424242],
            "added" => [wave, smile, other],
            "removed-one" => [wave],
            "reordered" => [smile, wave],
            _ => [wave, smile, smile],
        };
        var list = string.Join(",", ids.Select(id => $"\"{id}\""));

        var exception = await SendRawFailingAsync(
            client.Rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            $$"""{"content":"edited","sticker_ids":[{{list}}]}"""
        );
        var read = await client.Rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        discord.Recorded.GatewayFrames.ShouldNotHaveDispatched("MESSAGE_UPDATE");
        AssertError(exception, HttpStatusCode.BadRequest, 50080);
        Assert.Equal("Cannot edit stickers within a message", exception.Error!.Message);
        Assert.Equal("hi", read.Content);
        Assert.Null(read.EditedAt);
        AssertStickers(read.Stickers, (wave, "wave", StickerFormat.Png), (smile, "smile", StickerFormat.Png));
    }

    // UR-180. The sticker is deleted before the edit: the list is compared with the one the message has, no sticker is looked up.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Parity(EditRoute)]
    [Parity("50080")]
    public async Task SendRequest_PatchWithTheSameStickerList_IsAcceptedAndKeepsIt(bool deleted)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, Stickers(sticker), cancellationToken: Ct);
        if (deleted)
        {
            await rest.DeleteGuildStickerAsync(guild.Id, sticker, cancellationToken: Ct);
        }

        using var edited = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            $$"""{"content":"edited","sticker_ids":["{{sticker}}"]}"""
        );

        Assert.Equal("edited", edited.RootElement.GetProperty("content").GetString());
        var item = Assert.Single(edited.RootElement.GetProperty("sticker_items").EnumerateArray());
        Assert.Equal(Id(sticker), item.GetProperty("id").GetString());
    }

    // UR-180: a message without sticker has an empty list, so any non-empty one differs from it.
    [Fact]
    [Parity(EditRoute)]
    [Parity("50080")]
    public async Task SendRequest_PatchWithStickerIdsOnAMessageWithoutSticker_Is50080()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(channel, "hi", cancellationToken: Ct);

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{channel}/messages/{sent.Id}",
            $$"""{"sticker_ids":["{{sticker}}"]}"""
        );
        var read = await rest.GetMessageAsync(channel, sent.Id, cancellationToken: Ct);

        AssertError(exception, HttpStatusCode.BadRequest, 50080);
        Assert.Empty(read.Stickers);
        Assert.Null(read.EditedAt);
    }

    // UR-180: the legacy field of the body (50035, phase 1) is judged before the list is compared with the message's.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchThatSetsComponentsV2AndSendsStickerIds_Is50035BeforeTheListIsCompared(
        bool messageHasSticker,
        bool sameList
    )
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            channel,
            new MessageProperties { Content = "hi", StickerIds = messageHasSticker ? [sticker] : [] },
            cancellationToken: Ct
        );
        var id = sameList ? sticker : 424242;

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{channel}/messages/{sent.Id}",
            $$"""{"flags":32768,"content":null,"sticker_ids":["{{id}}"],"components":[{"type":10,"content":"v2"}]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(exception, "sticker_ids")).Code);
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("50080")]
    public async Task SendRequest_PatchWithStickerIdsOnAComponentsV2Message_Is50080()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            channel,
            new MessageProperties { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties("v2")] },
            cancellationToken: Ct
        );

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{channel}/messages/{sent.Id}",
            $$"""{"sticker_ids":["{{sticker}}"]}"""
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50080);
    }

    // UR-180.
    [Theory]
    [InlineData("""{"sticker_ids":[]}""")]
    [InlineData("""{"sticker_ids":null}""")]
    [Parity(EditRoute)]
    public async Task SendRequest_PatchThatRemovesTheStickers_RemovesThem(string body)
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            channel,
            new MessageProperties { Content = "hi", StickerIds = [sticker] },
            cancellationToken: Ct
        );

        using var edited = await SendRawAsync(rest, HttpMethod.Patch, $"/channels/{channel}/messages/{sent.Id}", body);
        var read = await rest.GetMessageAsync(channel, sent.Id, cancellationToken: Ct);

        Assert.False(edited.RootElement.TryGetProperty("sticker_items", out _));
        Assert.Empty(read.Stickers);
        Assert.Equal("hi", read.Content);
    }

    // UR-180.
    [Fact]
    [Parity(EditRoute)]
    [Parity("50006")]
    public async Task SendRequest_PatchThatRemovesTheOnlyStickers_Is50006AndKeepsThem()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(channel, Stickers(sticker), cancellationToken: Ct);

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{channel}/messages/{sent.Id}",
            """{"sticker_ids":[]}"""
        );
        var read = await rest.GetMessageAsync(channel, sent.Id, cancellationToken: Ct);

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
        Assert.Null(read.EditedAt);
    }

    // UR-180: the author is judged first, whatever the list is.
    [Theory]
    [InlineData("""{"sticker_ids":[]}""")]
    [InlineData("""{"sticker_ids":null}""")]
    [InlineData("""{"sticker_ids":["424242"]}""")]
    [InlineData("""{"sticker_ids":["SAME"]}""")]
    [InlineData("""{"flags":4,"sticker_ids":["SAME"]}""")]
    [Parity(EditRoute)]
    [Parity("50005")]
    [Parity("50080")]
    public async Task SendRequest_PatchOfTheStickersOfAnotherAuthor_Is50005(string body)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        var message = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, alice, "hi", StickerIds: [sticker]))
            .Value;
        using var rest = discord.CreateRestClient();

        var exception = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{message.Id}",
            body.Replace("SAME", Id(sticker), StringComparison.Ordinal)
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50005);
    }

    // UR-180.
    [Fact]
    [Parity(EditRoute)]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task SendRequest_PatchThatSetsComponentsV2OnAStickerMessage_IsRefusedUntilTheStickersAreRemoved()
    {
        await using var discord = FakeDiscord.Create();
        var (channel, sticker) = SeedSticker(discord);
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(channel, Stickers(sticker), cancellationToken: Ct);
        var route = FormattableStringFactory.Create($"/channels/{channel}/messages/{sent.Id}");

        var refused = await SendRawFailingAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"components":[{"type":10,"content":"v2"}]}"""
        );
        var unchanged = await rest.GetMessageAsync(channel, sent.Id, cancellationToken: Ct);
        using var edited = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            route,
            """{"flags":32768,"sticker_ids":[],"components":[{"type":10,"content":"v2"}]}"""
        );

        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(refused, "sticker_ids")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(refused, "content"));
        AssertStickers(unchanged.Stickers, (sticker, "wave", StickerFormat.Png));
        Assert.False(unchanged.Flags.HasFlag(MessageFlags.IsComponentsV2));
        Assert.False(edited.RootElement.TryGetProperty("sticker_items", out _));
        Assert.Equal((int)MessageFlags.IsComponentsV2, edited.RootElement.GetProperty("flags").GetInt32());
    }

    [Fact]
    [Parity("callback:7")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task UpdateMessageCallback_OnAStickerMessage_KeepsTheStickersAndRefusesComponentsV2()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "panel",
                StickerIds = [sticker],
                Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)])],
            },
            cancellationToken: Ct
        );
        RestException? refused = null;

        await discord
            .Interactions.Button("a", alice, sent.Id)
            .ExecuteAsync(
                async i =>
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.SendResponseAsync(
                            InteractionCallback.ModifyMessage(o =>
                            {
                                o.Flags = MessageFlags.IsComponentsV2;
                                o.Content = "";
                                o.Components = [new TextDisplayProperties("v2")];
                            }),
                            cancellationToken: Ct
                        )
                    ),
                cancellationToken: Ct
            );
        await discord
            .Interactions.Button("a", alice, sent.Id)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(o =>
                        {
                            o.Content = "";
                            o.Components = [];
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(refused!, "data", "sticker_ids")).Code);
        Assert.Empty(read.Content);
        Assert.Empty(read.Components);
        AssertStickers(read.Stickers, (sticker, "wave", StickerFormat.Png));
    }

    [Fact]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original")]
    [Parity("component:validation")]
    [Parity("50035")]
    public async Task ModifyResponseAsync_OnAStickerMessage_KeepsTheStickersAndRefusesComponentsV2()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var sticker = guild.Sticker("wave");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                StickerIds = [sticker],
                Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)])],
            },
            cancellationToken: Ct
        );
        RestException? refused = null;
        RestMessage? edited = null;

        await discord
            .Interactions.Button("a", alice, sent.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.DeferredModifyMessage, cancellationToken: Ct);
                    refused = await Assert.ThrowsAsync<RestException>(() =>
                        i.ModifyResponseAsync(
                            o =>
                            {
                                o.Flags = MessageFlags.IsComponentsV2;
                                o.Components = [new TextDisplayProperties("v2")];
                            },
                            cancellationToken: Ct
                        )
                    );
                    edited = await i.ModifyResponseAsync(o => o.Components = [], cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(LegacyCode, Assert.Single(FieldErrors(refused!, "sticker_ids")).Code);
        Assert.Empty(edited!.Components);
        AssertStickers(edited.Stickers, (sticker, "wave", StickerFormat.Png));
    }
}
