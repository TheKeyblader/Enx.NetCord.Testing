using System.Net;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Users;

/// <summary><c>POST /users/@me/channels</c> with the bot as recipient and the group DM refusal (ADR 0014, § 2 invariant 3, § 4).</summary>
public sealed class CreateDmWithTheBotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50007")]
    public async Task GetDMChannelAsync_TheBotItself_Returns403CannotMessageUserAndCreatesNoChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(discord.ApplicationId, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Forbidden, 50007), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Cannot send messages to this user", exception.Error.Message);
        Assert.Empty(discord.State.TakeProjection().Channels);
        var attempt = Assert.Single(discord.Recorded.Requests);
        Assert.Equal(HttpStatusCode.Forbidden, attempt.StatusCode);
        discord.Recorded.ShouldHaveRequestedOnce("POST /users/@me/channels");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("10013")]
    public async Task GetDMChannelAsync_UnknownUser_StaysA404UnknownUserNotA50007()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10013), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50025")]
    public async Task CreateGroupDMChannelAsync_WithAccessTokens_StaysRefusedEvenWhenAGroupIsSeeded()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        discord.Seed.GroupDMChannel([alice]);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"access_tokens":["token"],"nicks":{}}"""),
                $"/users/@me/channels",
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50025), (exception.StatusCode, exception.Error!.Code));
        Assert.Single(discord.State.TakeProjection().Channels);
    }
}
