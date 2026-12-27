using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// A forward (<c>message_reference.type</c> 1, M1-REST-03D): a message that holds an immutable snapshot of another one. The refusals,
/// <c>fail_if_not_exists</c>, the own content and the nesting depth are hypotheses, to confirm with UR-105.
/// </summary>
public sealed class ForwardMessageTests
{
    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_Forward_HoldsASnapshotOfTheOriginalAndNoReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        using var rest = discord.CreateRestClient();
        var original = (
            await rest.SendMessageAsync(
                general.Id,
                new MessageProperties { Content = "original words", Embeds = [new EmbedProperties { Title = "T" }] },
                cancellationToken: Ct
            )
        ).Id;

        var forward = await rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(archive.Id, forward.Id, cancellationToken: Ct);

        foreach (var message in new[] { forward, read })
        {
            Assert.Equal(MessageType.Default, message.Type);
            Assert.Equal(string.Empty, message.Content);
            Assert.True(message.Flags.HasFlag(MessageFlags.HasSnapshot));
            Assert.Equal(MessageReferenceType.Forward, message.MessageReference!.Type);
            Assert.Equal(original, message.MessageReference.MessageId);
            Assert.Equal(general.Id, message.MessageReference.ChannelId);
            Assert.Equal(guild.Id, message.MessageReference.GuildId);
            Assert.Null(message.ReferencedMessage);
            var snapshot = Assert.Single(message.MessageSnapshots).Message;
            Assert.Equal("original words", snapshot.Content);
            Assert.Equal(MessageType.Default, snapshot.Type);
            Assert.Equal("T", Assert.Single(snapshot.Embeds).Title);
            Assert.Null(snapshot.EditedAt);
        }
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_Forward_WritesTheMinimalSnapshotWithoutAuthorOrReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("hi", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        using var forward = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$$"""{"message_reference":{"type":1,"message_id":"{{{original}}}","channel_id":"{{{general.Id}}}"}}"""
        );

        Assert.False(forward.RootElement.TryGetProperty("referenced_message", out _));
        var reference = forward.RootElement.GetProperty("message_reference");
        Assert.Equal(1, reference.GetProperty("type").GetInt32());
        var snapshot = Assert.Single(forward.RootElement.GetProperty("message_snapshots").EnumerateArray()).GetProperty("message");
        Assert.Equal(
            [
                "attachments",
                "components",
                "content",
                "edited_timestamp",
                "embeds",
                "flags",
                "mention_roles",
                "mentions",
                "timestamp",
                "type",
            ],
            snapshot.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal)
        );
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardThenEditOfTheOriginal_KeepsTheSnapshotAsItWas()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        using var rest = discord.CreateRestClient();
        var original = await rest.SendMessageAsync(general.Id, "v1", cancellationToken: Ct);
        var forward = await rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original.Id) },
            cancellationToken: Ct
        );

        await rest.ModifyMessageAsync(general.Id, original.Id, o => o.Content = "v2", cancellationToken: Ct);
        await rest.DeleteMessageAsync(general.Id, original.Id, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(archive.Id, forward.Id, cancellationToken: Ct);

        Assert.Equal("v1", Assert.Single(read.MessageSnapshots).Message.Content);
        Assert.Equal(original.Id, read.MessageReference!.MessageId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAMessageWithAttachments_KeepsTheOriginalUrls()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        using var rest = discord.CreateRestClient();
        var original = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "file", Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1, 2]))] },
            cancellationToken: Ct
        );

        var forward = await rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original.Id) },
            cancellationToken: Ct
        );

        var attachment = Assert.Single(Assert.Single(forward.MessageSnapshots).Message.Attachments);
        Assert.Equal(original.Attachments[0].Id, attachment.Id);
        Assert.Equal($"https://cdn.discordapp.com/attachments/{general.Id}/{attachment.Id}/a.txt", attachment.Url);
        Assert.Empty(forward.Attachments);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAForward_CopiesItsOwnFieldsOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var archive = guild.TextChannel("archive");
        var original = general.Message("first", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        var once = await rest.SendMessageAsync(
            archive.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );

        var twice = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(archive.Id, once.Id) },
            cancellationToken: Ct
        );

        var snapshot = Assert.Single(twice.MessageSnapshots).Message;
        Assert.Equal(string.Empty, snapshot.Content);
        Assert.Equal(once.Id, twice.MessageReference!.MessageId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardWithOwnContent_KeepsItNextToTheSnapshot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("original", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var forward = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "look", MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );

        Assert.Equal("look", forward.Content);
        Assert.Equal("original", Assert.Single(forward.MessageSnapshots).Message.Content);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_ForwardOfAnUnknownMessage_Returns50035EvenWhenItMayNotFail()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, 999, failIfNotExists: false) },
                cancellationToken: Ct
            )
        );

        Assert.Equal("MESSAGE_REFERENCE_UNKNOWN_MESSAGE", Assert.Single(FieldErrors(exception, "message_reference")).Code);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendMessageAsync_ForwardOfAMessageOfAnotherChannelThanTheOneNamed_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        var original = other.Message("there", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("10003")]
    public async Task SendMessageAsync_ForwardFromAnUnknownChannel_Returns404UnknownChannel()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(123456789, 1) },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.NotFound, 10003);
        Assert.Empty(discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50001")]
    public async Task SendMessageAsync_ForwardFromAGuildTheBotIsNotIn_Returns403MissingAccess()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var secret = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("secret");
        var hidden = secret.Message("hidden", discord.Seed.User("eve"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(
                general.Id,
                new MessageProperties { MessageReference = MessageReferenceProperties.Forward(secret.Id, hidden) },
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50021")]
    public async Task SendMessageAsync_ForwardOfASystemMessageOrAPoll_Returns50021()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var system = discord
            .State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(general.Id, discord.ApplicationId, string.Empty, Type: 1))
            .Value;
        using var rest = discord.CreateRestClient();
        var poll = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "Q" },
                    [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
                ),
            },
            cancellationToken: Ct
        );

        foreach (var id in new[] { system.Id, poll.Id })
        {
            var exception = await Assert.ThrowsAsync<RestException>(() =>
                rest.SendMessageAsync(
                    general.Id,
                    new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, id) },
                    cancellationToken: Ct
                )
            );

            AssertError(exception, HttpStatusCode.BadRequest, 50021);
        }

        Assert.Equal(2, discord.State.ListMessages(StateCaller.Fixture, general.Id, 10).Value.Length);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50035")]
    public async Task SendRequest_ForwardWithoutAChannelOrWithABadType_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var withoutChannel = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"message_reference":{"type":1,"message_id":"1"}}"""
        );
        var nullChannel = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"message_reference":{"type":1,"message_id":"1","channel_id":null}}"""
        );
        var badChannel = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"message_reference":{"type":1,"message_id":"1","channel_id":"x"}}"""
        );
        var badType = await SendRawFailingAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            """{"message_reference":{"type":2,"message_id":"1","channel_id":"1"}}"""
        );

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(withoutChannel, "message_reference", "channel_id")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(nullChannel, "message_reference", "channel_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(badChannel, "message_reference", "channel_id")).Code);
        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(badType, "message_reference", "type")).Code);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("50006")]
    public async Task ModifyMessageAsync_ForwardWithEmptyContent_IsNotEmptyAndKeepsTheFlag()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("original", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        var forward = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "look", MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(general.Id, forward.Id, o => o.Content = string.Empty, cancellationToken: Ct);

        Assert.Equal(string.Empty, edited.Content);
        Assert.True(edited.Flags.HasFlag(MessageFlags.HasSnapshot));
        Assert.Single(edited.MessageSnapshots);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task CreateMessage_Forward_PublishesMessageCreatedWithTheSnapshot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("original", guild.Member("alice"));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(general.Id, original) },
            cancellationToken: Ct
        );

        var created = Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal("original", created.Message.Forwarded!.Content);
        Assert.Equal(1, created.Message.Reference!.Type);
        Assert.Null(created.Message.ReferencedMessage);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ReplyStillWritesTheReferencedMessage()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var original = general.Message("original", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        using var reply = await SendRawAsync(
            rest,
            HttpMethod.Post,
            $"/channels/{general.Id}/messages",
            $$$"""{"content":"re","message_reference":{"message_id":"{{{original}}}"}}"""
        );

        Assert.Equal(0, reply.RootElement.GetProperty("message_reference").GetProperty("type").GetInt32());
        Assert.Equal("original", reply.RootElement.GetProperty("referenced_message").GetProperty("content").GetString());
        Assert.False(reply.RootElement.TryGetProperty("message_snapshots", out _));
        Assert.Equal(JsonValueKind.Object, reply.RootElement.ValueKind);
    }
}
