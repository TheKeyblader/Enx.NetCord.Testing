using System.Net;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The refusals of auto moderation a bot meets, which the fake never decides since it judges no content (ADR 0022, § 6): a test injects
/// them. The code and message are documented; the 400 status is a hypothesis.
/// </summary>
public sealed class AutoModerationBlockErrorTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("200000")]
    public async Task SendMessageAsync_InjectedAutoModerationBlock_Returns200000AndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept(
            "POST /channels/{channel_id}/messages",
            RestEffect.Error(HttpStatusCode.BadRequest, 200000)
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "forbidden" }, cancellationToken: Ct)
        );

        Assert.Equal(
            (HttpStatusCode.BadRequest, 200000, "Message was blocked by automatic moderation"),
            (exception.StatusCode, exception.Error!.Code, exception.Error.Message)
        );
        Assert.Empty(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("200001")]
    public async Task CreateForumGuildThreadAsync_InjectedAutoModerationBlock_Returns200001()
    {
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("support");
        using var rest = discord.CreateRestClient();
        using var rule = discord.Rest.Intercept("POST /channels/{channel_id}/threads", RestEffect.Error(HttpStatusCode.BadRequest, 200001));
        var post = new ForumGuildThreadProperties("forbidden", new ForumGuildThreadMessageProperties { Content = "Hello." });

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateForumGuildThreadAsync(forum.Id, post, cancellationToken: Ct)
        );

        Assert.Equal(
            (HttpStatusCode.BadRequest, 200001, "Title was blocked by automatic moderation"),
            (exception.StatusCode, exception.Error!.Code, exception.Error.Message)
        );
    }
}
