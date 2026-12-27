using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

public sealed class ReplyMessageTests
{
    private static async Task<(
        FakeDiscord Discord,
        RestClient Client,
        ulong ChannelId,
        ulong AuthorId,
        ulong OriginalId,
        ulong ReplyId
    )> ReplyAsync(bool ping = true)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var aliceId = guild.Member("alice");
        var original = general.Message("question", aliceId);
        var rest = discord.CreateRestClient();
        var reply = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Content = "answer",
                MessageReference = MessageReferenceProperties.Reply(original),

                // Allowed mentions without replied_user: the reply does not ping.
                AllowedMentions = ping ? null : new AllowedMentionsProperties(),
            },
            cancellationToken: Ct
        );
        return (discord, rest, general.Id, aliceId, original, reply.Id);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task GetMessage_ReplyWhoseTargetWasDeleted_WritesAnExplicitNullReferencedMessage()
    {
        var (discord, rest, channelId, _, originalId, replyId) = await ReplyAsync();
        await using var disposableDiscord = discord;
        using var disposableRest = rest;
        await rest.DeleteMessageAsync(channelId, originalId, cancellationToken: Ct);

        using var single = await GetRawAsync(rest, $"/channels/{channelId}/messages/{replyId}");
        using var list = await GetRawAsync(rest, $"/channels/{channelId}/messages");

        Assert.True(single.RootElement.TryGetProperty("referenced_message", out var referenced));
        Assert.Equal(JsonValueKind.Null, referenced.ValueKind);
        Assert.Equal(originalId.ToString(), single.RootElement.GetProperty("message_reference").GetProperty("message_id").GetString());
        var item = Assert.Single(list.RootElement.EnumerateArray());
        Assert.True(item.TryGetProperty("referenced_message", out var listed));
        Assert.Equal(JsonValueKind.Null, listed.ValueKind);
        Assert.Null((await rest.GetMessageAsync(channelId, replyId, cancellationToken: Ct)).ReferencedMessage);
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task GetMessage_ReplyWhoseTargetExists_WritesTheReferencedMessageAndAPlainMessageOmitsIt()
    {
        var (discord, rest, channelId, _, originalId, replyId) = await ReplyAsync();
        await using var disposableDiscord = discord;
        using var disposableRest = rest;

        using var reply = await GetRawAsync(rest, $"/channels/{channelId}/messages/{replyId}");
        using var original = await GetRawAsync(rest, $"/channels/{channelId}/messages/{originalId}");

        Assert.Equal("question", reply.RootElement.GetProperty("referenced_message").GetProperty("content").GetString());
        Assert.False(original.RootElement.TryGetProperty("referenced_message", out _));
        Assert.False(original.RootElement.TryGetProperty("message_reference", out _));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("GET /channels/{channel_id}/messages")]
    public async Task GetMessage_ReplyToAReply_NestsOneLevelWithoutAReferencedMessageInTheReferencedOne()
    {
        var (discord, rest, channelId, _, originalId, replyId) = await ReplyAsync();
        await using var disposableDiscord = discord;
        using var disposableRest = rest;
        var last = await rest.SendMessageAsync(
            channelId,
            new MessageProperties { Content = "reply to the reply", MessageReference = MessageReferenceProperties.Reply(replyId) },
            cancellationToken: Ct
        );

        using var single = await GetRawAsync(rest, $"/channels/{channelId}/messages/{last.Id}");
        using var list = await GetRawAsync(rest, $"/channels/{channelId}/messages", "?limit=1");

        foreach (var message in new[] { single.RootElement, list.RootElement[0] })
        {
            var referenced = message.GetProperty("referenced_message");
            Assert.Equal("answer", referenced.GetProperty("content").GetString());
            Assert.Equal(originalId.ToString(), referenced.GetProperty("message_reference").GetProperty("message_id").GetString());
            Assert.False(referenced.TryGetProperty("referenced_message", out _));
        }
    }

    // Hypothesis (UR-161): without allowed_mentions, an edit keeps the ping the reply was sent with, whatever became of the target.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_ContentOfAReplyWithoutAllowedMentions_KeepsThePingChoiceOfItsCreation(
        bool ping,
        bool targetDeleted
    )
    {
        var (discord, rest, channelId, aliceId, originalId, replyId) = await ReplyAsync(ping);
        await using var disposableDiscord = discord;
        using var disposableRest = rest;
        if (targetDeleted)
        {
            await rest.DeleteMessageAsync(channelId, originalId, cancellationToken: Ct);
        }

        var edited = await rest.ModifyMessageAsync(channelId, replyId, o => o.Content = "better answer", cancellationToken: Ct);
        var read = await rest.GetMessageAsync(channelId, replyId, cancellationToken: Ct);

        ulong[] expected = ping ? [aliceId] : [];
        Assert.Equal(expected, edited.MentionedUsers.Select(user => user.Id));
        Assert.Equal(expected, read.MentionedUsers.Select(user => user.Id));
        Assert.Equal(MessageType.Reply, edited.Type);
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_ContentOfAReplyWithAllowedMentions_FollowsTheRepliedUserOfTheEdit(
        bool ping,
        bool editPing,
        bool targetDeleted
    )
    {
        var (discord, rest, channelId, aliceId, originalId, replyId) = await ReplyAsync(ping);
        await using var disposableDiscord = discord;
        using var disposableRest = rest;
        if (targetDeleted)
        {
            await rest.DeleteMessageAsync(channelId, originalId, cancellationToken: Ct);
        }

        var edited = await rest.ModifyMessageAsync(
            channelId,
            replyId,
            o =>
            {
                o.Content = "better answer";
                o.AllowedMentions = new AllowedMentionsProperties { ReplyMention = editPing };
            },
            cancellationToken: Ct
        );

        ulong[] expected = editPing ? [aliceId] : [];
        Assert.Equal(expected, edited.MentionedUsers.Select(user => user.Id));
    }

    // Hypothesis (UR-161): the choice of the creation is the one kept, an edit with its own allowed_mentions does not replace it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_AfterAnEditThatChangedThePing_ReturnsToTheChoiceOfTheCreation(bool ping)
    {
        var (discord, rest, channelId, aliceId, originalId, replyId) = await ReplyAsync(ping);
        await using var disposableDiscord = discord;
        using var disposableRest = rest;
        await rest.DeleteMessageAsync(channelId, originalId, cancellationToken: Ct);
        await rest.ModifyMessageAsync(
            channelId,
            replyId,
            o =>
            {
                o.Content = "other";
                o.AllowedMentions = new AllowedMentionsProperties { ReplyMention = !ping };
            },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(channelId, replyId, o => o.Content = "better answer", cancellationToken: Ct);

        ulong[] expected = ping ? [aliceId] : [];
        Assert.Equal(expected, edited.MentionedUsers.Select(user => user.Id));
    }
}
