using System.Globalization;
using NetCord;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The poll of the first message of a forum post ends at its expiry like any other (M4-REST-06A, ADR 0021).</summary>
public sealed class ForumPostPollTests
{
    [Fact]
    [Parity(CreateKey)]
    public async Task ForumPost_DuePoll_EndsWithItsResultInThePost()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("help");
        // NetCord has no poll on the message of a post: the body is written by hand.
        using var post = await SendRawAsync(
            f.Rest,
            HttpMethod.Post,
            $"/channels/{forum.Id}/threads",
            """{"name":"vote","message":{"poll":{"question":{"text":"Q"},"answers":[{"poll_media":{"text":"A"}}],"duration":1}}}"""
        );
        var postId = ulong.Parse(post.RootElement.GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
        f.Clock.Advance(TimeSpan.FromHours(2));

        var messages = await f.MessagesAsync(postId);

        Assert.Equal(2, messages.Count);
        Assert.Equal(MessageType.PollResult, messages[0].Type);
        Assert.Equal(messages[1].Id, messages[0].MessageReference!.MessageId);
        Assert.True(messages[1].Poll!.Results!.IsFinalized);
    }
}
