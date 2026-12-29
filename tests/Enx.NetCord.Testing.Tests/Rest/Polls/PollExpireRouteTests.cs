using System.Globalization;
using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Polls.PollTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Polls;

/// <summary>
/// <c>POST /channels/{channel_id}/polls/{message_id}/expire</c> (M4-REST-06A, ADR 0021, § 3 to § 5) through the real NetCord client. The
/// statuses, the order of the refusals and the shape of the result message are hypotheses, to confirm with UR-233.
/// </summary>
public sealed class PollExpireRouteTests
{
    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_PollWithVotes_EndsNowWithItsCountsAndNoEdit()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        f.General.Vote(sent.Id, 2, f.Alice);
        f.General.Vote(sent.Id, 2, f.Bob);
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        var ended = await f.Rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Equal(Start.AddMinutes(5), ended.Poll.ExpiresAt);
        var count = Assert.Single(ended.Poll.Results.Answers);
        Assert.Equal((2, 2), (count.AnswerId, count.Count));
        Assert.Null(ended.EditedAt);
        Assert.True((await f.GetAsync(sent.Id)).Poll!.Results!.IsFinalized);
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_Poll_AddsAResultMessageThatNamesTheVictor()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        f.General.Vote(sent.Id, 1, f.Alice);

        await f.Rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        var result = (await f.MessagesAsync())[0];
        Assert.Equal(MessageType.PollResult, result.Type);
        Assert.Equal(f.BotId, result.Author.Id);
        Assert.Equal(string.Empty, result.Content);
        Assert.Equal(f.BotId, Assert.Single(result.MentionedUsers).Id);
        Assert.Equal(sent.Id, result.MessageReference!.MessageId);
        Assert.Null(result.ReferencedMessage);
        var embed = Assert.Single(result.Embeds);
        Assert.Equal(EmbedType.PollResult, embed.Type);
        Assert.Equal(
            [
                ("poll_question_text", "Best?"),
                ("victor_answer_votes", "1"),
                ("total_votes", "1"),
                ("victor_answer_id", "1"),
                ("victor_answer_text", "A"),
            ],
            embed.Fields.Select(field => (field.Name, field.Value))
        );
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_VictorWithACustomEmoji_NamesItsEmojiInTheResult()
    {
        await using var f = PollTestContext.Create();
        // NetCord only sends the ID of a custom emoji: its name and animation are written raw.
        using var sent = await SendRawAsync(
            f.Rest,
            HttpMethod.Post,
            $"/channels/{f.General.Id}/messages",
            """{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"emoji":{"id":"123456789","name":"party","animated":true}}}]}}"""
        );
        var poll = ulong.Parse(sent.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        f.General.Vote(poll, 1, f.Alice);

        await f.Rest.EndMessagePollAsync(f.General.Id, poll, cancellationToken: Ct);

        var fields = Assert.Single((await f.MessagesAsync())[0].Embeds).Fields.Select(field => (field.Name, field.Value));
        Assert.Equal(
            [
                ("victor_answer_id", "1"),
                ("victor_answer_emoji_id", "123456789"),
                ("victor_answer_emoji_name", "party"),
                ("victor_answer_emoji_animated", "true"),
            ],
            fields.Skip(3)
        );
    }

    [Theory]
    [Parity(ExpireKey)]
    [InlineData(0)]
    [InlineData(1)]
    public async Task EndMessagePollAsync_NoVictor_OmitsTheVictorFields(int votesEach)
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        if (votesEach > 0)
        {
            f.General.Vote(sent.Id, 1, f.Alice);
            f.General.Vote(sent.Id, 2, f.Bob);
        }

        await f.Rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(
            ["poll_question_text", "victor_answer_votes", "total_votes"],
            Assert.Single((await f.MessagesAsync())[0].Embeds).Fields.Select(field => field.Name)
        );
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_DueNowhere_IsAnnouncedByAnUpdateThenTheResult()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        await f.ConnectAsync();
        var mark = f.Mark();

        await f.Rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        Assert.Equal(["MESSAGE_UPDATE", "MESSAGE_CREATE"], await f.EventsSinceAsync(mark));
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_ResultMessage_CannotBeRepliedToNorPinnedButCanBeDeleted()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        await f.Rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct);
        var result = (await f.MessagesAsync())[0];

        await Assert.ThrowsAsync<RestException>(() =>
            f.Rest.SendMessageAsync(
                f.General.Id,
                new MessageProperties { Content = "x", MessageReference = MessageReferenceProperties.Reply(result.Id) },
                cancellationToken: Ct
            )
        );
        await Assert.ThrowsAsync<RestException>(() => f.Rest.PinMessageAsync(f.General.Id, result.Id, cancellationToken: Ct));
        await f.Rest.DeleteMessageAsync(f.General.Id, result.Id, cancellationToken: Ct);

        Assert.Equal(sent.Id, Assert.Single(await f.MessagesAsync()).Id);
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_PollOfAWebhook_KeepsTheWebhookIdentityAndMentionsNobody()
    {
        await using var f = PollTestContext.Create();
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await f.Rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token!,
            new WebhookMessageProperties { Poll = Poll() },
            wait: true,
            cancellationToken: Ct
        );
        f.Expire();

        var messages = await f.MessagesAsync();

        Assert.Equal(2, messages.Count);
        Assert.Equal(webhook.Id, messages[0].Author.Id);
        Assert.Equal("hook", messages[0].Author.Username);
        Assert.Empty(messages[0].MentionedUsers);
        Assert.Equal(sent!.Id, messages[0].MessageReference!.MessageId);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("10003")]
    [Parity("10008")]
    public async Task EndMessagePollAsync_UnknownChannelOrMessage_IsNotFound()
    {
        await using var f = PollTestContext.Create();

        var channel = await Assert.ThrowsAsync<RestException>(() => f.Rest.EndMessagePollAsync(1, 2, cancellationToken: Ct));
        var message = await Assert.ThrowsAsync<RestException>(() => f.Rest.EndMessagePollAsync(f.General.Id, 2, cancellationToken: Ct));

        AssertError(channel, HttpStatusCode.NotFound, 10003);
        AssertError(message, HttpStatusCode.NotFound, 10008);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("520006")]
    [Parity("50005")]
    [Parity("520001")]
    public async Task EndMessagePollAsync_Refusals_AreNoPollThenAuthorThenEnded()
    {
        await using var f = PollTestContext.Create();
        var plain = f.General.Message("no poll", f.Alice);
        var alices = f.General.Message("", f.Alice, options: new() { Poll = Poll() });
        var own = (await f.SendPollAsync()).Id;
        f.General.EndPoll(alices);
        await f.Rest.EndMessagePollAsync(f.General.Id, own, cancellationToken: Ct);

        var noPoll = await ExpireFailingAsync(f, plain);
        var other = await ExpireFailingAsync(f, alices);
        var ended = await ExpireFailingAsync(f, own);

        AssertError(noPoll, HttpStatusCode.BadRequest, 520006);
        AssertError(other, HttpStatusCode.Forbidden, 50005);
        AssertError(ended, HttpStatusCode.BadRequest, 520001);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("520006")]
    public async Task EndMessagePollAsync_StarterMessageOfAThread_IsNotAPoll()
    {
        await using var f = PollTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        var thread = f.General.ThreadFromMessage(origin, "talk", f.Alice);

        var refused = await Assert.ThrowsAsync<RestException>(() => f.Rest.EndMessagePollAsync(thread.Id, origin, cancellationToken: Ct));

        AssertError(refused, HttpStatusCode.BadRequest, 520006);
    }

    [Fact]
    [Parity(ExpireKey)]
    public async Task EndMessagePollAsync_ArchivedLockedThread_EndsAndLeavesItArchived()
    {
        await using var f = PollTestContext.Create(botPermissions: Permissions.ViewChannel | Permissions.ReadMessageHistory);
        var thread = f.General.Thread("talk", f.Alice);
        var poll = thread.Message("", f.BotId, options: new() { Poll = Poll() });
        thread.Archive(locked: true);

        var ended = await f.Rest.EndMessagePollAsync(thread.Id, poll, cancellationToken: Ct);

        Assert.True(ended.Poll!.Results!.IsFinalized);
        Assert.Equal(MessageType.PollResult, (await f.MessagesAsync(thread.Id))[0].Type);
        var read = Assert.IsAssignableFrom<GuildThread>(await f.Rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
        Assert.True(read.Metadata.Archived);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("50001")]
    public async Task EndMessagePollAsync_ChannelTheBotCannotView_IsMissingAccess()
    {
        await using var f = PollTestContext.Create(botPermissions: 0);
        var poll = f.General.Message("", f.BotId, options: new() { Poll = Poll() });
        f.General.SetPermissionOverwrite(f.BotId, deny: Permissions.ViewChannel);

        var refused = await ExpireFailingAsync(f, poll);

        AssertError(refused, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("http:401")]
    public async Task EndMessagePollAsync_WrongToken_IsUnauthorized()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        using var rest = new RestClient(new BotToken("MQ.wrong.token"), f.Discord.CreateRestClientConfiguration());

        var refused = await Assert.ThrowsAsync<RestException>(() => rest.EndMessagePollAsync(f.General.Id, sent.Id, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False((await f.GetAsync(sent.Id)).Poll!.Results!.IsFinalized);
    }

    [Fact]
    [Parity(ExpireKey)]
    [Parity("50035")]
    public async Task SendRequest_MessageIdThatIsNotASnowflake_Is50035()
    {
        await using var f = PollTestContext.Create();

        var refused = await SendRawFailingAsync(f.Rest, HttpMethod.Post, $"/channels/{f.General.Id}/polls/{"abc"}/expire", "{}");

        AssertError(refused, HttpStatusCode.BadRequest, 50035);
        Assert.Single(FieldErrors(refused, "message_id"));
    }

    private static Task<RestException> ExpireFailingAsync(PollTestContext f, ulong messageId) =>
        Assert.ThrowsAsync<RestException>(() => f.Rest.EndMessagePollAsync(f.General.Id, messageId, cancellationToken: Ct));
}
