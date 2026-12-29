using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Polls.PollTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Polls;

/// <summary>
/// <c>GET /channels/{channel_id}/polls/{message_id}/answers/{answer_id}</c> (M4-REST-06A, ADR 0021, § 7) through the real NetCord client.
/// The order of the voters, the unknown answer and the message without a poll are hypotheses, to confirm with UR-233.
/// </summary>
public sealed class PollVotersRouteTests
{
    [Fact]
    [Parity(VotersKey)]
    public async Task GetMessagePollAnswerVotersAsync_Votes_ReturnsTheVotersOfTheAnswerByAscendingId()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync(multiselect: true);
        f.General.Vote(sent.Id, 1, f.Bob);
        f.General.Vote(sent.Id, 1, f.Alice);
        f.General.Vote(sent.Id, 2, f.Bob);

        Assert.Equal([f.Alice, f.Bob], await f.VotersAsync(sent.Id, 1));
        Assert.Equal([f.Bob], await f.VotersAsync(sent.Id, 2));
    }

    [Fact]
    [Parity(VotersKey)]
    public async Task GetMessagePollAnswerVotersAsync_MoreThanAPage_IsPaginatedWithAfter()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        var voters = Enumerable.Range(0, 5).Select(index => f.Guild.Member($"voter{index}")).ToList();
        foreach (var voter in voters)
        {
            f.General.Vote(sent.Id, 1, voter);
        }

        var read = new List<ulong>();
        await foreach (
            var user in f
                .Rest.GetMessagePollAnswerVotersAsync(f.General.Id, sent.Id, 1, new PaginationProperties<ulong> { BatchSize = 2 })
                .WithCancellation(Ct)
        )
        {
            read.Add(user.Id);
        }

        Assert.Equal(voters, read);
    }

    [Fact]
    [Parity(VotersKey)]
    public async Task GetMessagePollAnswerVotersAsync_EndedPollOrAnswerThePollDoesNotHave_IsStillAnswered()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        f.General.Vote(sent.Id, 1, f.Alice);
        f.General.EndPoll(sent.Id);

        Assert.Equal([f.Alice], await f.VotersAsync(sent.Id, 1));
        Assert.Empty(await f.VotersAsync(sent.Id, 10));
    }

    [Fact]
    [Parity(VotersKey)]
    [Parity("10003")]
    [Parity("10008")]
    public async Task GetMessagePollAnswerVotersAsync_UnknownChannelMessageOrNoPoll_IsNotFound()
    {
        await using var f = PollTestContext.Create();
        var plain = f.General.Message("no poll", f.Alice);

        var channel = await Assert.ThrowsAsync<RestException>(() => f.VotersAsync(2, 1, channelId: 1));
        var message = await Assert.ThrowsAsync<RestException>(() => f.VotersAsync(2, 1));
        var noPoll = await Assert.ThrowsAsync<RestException>(() => f.VotersAsync(plain, 1));

        AssertError(channel, HttpStatusCode.NotFound, 10003);
        AssertError(message, HttpStatusCode.NotFound, 10008);
        AssertError(noPoll, HttpStatusCode.NotFound, 10008);
    }

    [Theory]
    [Parity(VotersKey)]
    [Parity("50035")]
    [InlineData(0, null, "answer_id")]
    [InlineData(11, null, "answer_id")]
    [InlineData(1, "?limit=0", "limit")]
    [InlineData(1, "?limit=101", "limit")]
    [InlineData(1, "?after=abc", "after")]
    public async Task SendRequest_OutOfBounds_Is50035AtTheField(int answerId, string? query, string field)
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
        {
            using var _ = await GetRawAsync(f.Rest, $"/channels/{f.General.Id}/polls/{sent.Id}/answers/{answerId}", query);
        });

        AssertError(refused, HttpStatusCode.BadRequest, 50035);
        Assert.Single(FieldErrors(refused, field));
    }

    [Fact]
    [Parity(VotersKey)]
    [Parity("50035")]
    public async Task SendRequest_AnswerIdThatIsNotANumber_Is50035Coercion()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
        {
            using var _ = await GetRawAsync(f.Rest, $"/channels/{f.General.Id}/polls/{sent.Id}/answers/{"abc"}");
        });

        AssertError(refused, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(refused, "answer_id")).Code);
    }

    [Fact]
    [Parity(VotersKey)]
    [Parity("50001")]
    public async Task GetMessagePollAnswerVotersAsync_ChannelTheBotCannotView_IsMissingAccess()
    {
        await using var f = PollTestContext.Create(botPermissions: 0);
        var poll = f.General.Message("", f.Alice, options: new() { Poll = Poll() });
        f.General.SetPermissionOverwrite(f.BotId, deny: Permissions.ViewChannel);

        var refused = await Assert.ThrowsAsync<RestException>(() => f.VotersAsync(poll, 1));

        AssertError(refused, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity(VotersKey)]
    [Parity("http:401")]
    public async Task GetMessagePollAnswerVotersAsync_WrongToken_IsUnauthorized()
    {
        await using var f = PollTestContext.Create();
        var sent = await f.SendPollAsync();
        using var rest = new RestClient(new BotToken("MQ.wrong.token"), f.Discord.CreateRestClientConfiguration());

        var refused = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.GetMessagePollAnswerVotersAsync(f.General.Id, sent.Id, 1).ToListAsync(Ct)
        );

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
