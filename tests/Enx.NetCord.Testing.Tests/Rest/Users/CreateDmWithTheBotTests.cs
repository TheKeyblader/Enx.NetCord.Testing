using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Users;

/// <summary><c>POST /users/@me/channels</c> with a bot as recipient and the group DM refusal (ADR 0014, § 2 invariant 3, § 4; UR-003).</summary>
public sealed class CreateDmWithTheBotTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50007")]
    public async Task GetDMChannelAsync_TheBotItself_Returns400CannotMessageUserAndCreatesNoChannel()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(discord.ApplicationId, cancellationToken: Ct));

        // Never observed (UR-003, step 2.b): the status observed for another bot, applied by analogy.
        Assert.Equal((HttpStatusCode.BadRequest, 50007), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Cannot send messages to this user", exception.Error.Message);
        Assert.Empty(discord.State.TakeProjection().Channels);
        var attempt = Assert.Single(discord.Recorded.Requests);
        Assert.Equal(HttpStatusCode.BadRequest, attempt.StatusCode);
        discord.Recorded.ShouldHaveRequestedOnce("POST /users/@me/channels");
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50007")]
    public async Task GetDMChannelAsync_AnotherBot_Returns400CannotMessageUserAndCreatesNoChannel()
    {
        await using var discord = FakeDiscord.Create();
        // The public seed has no bot user other than the fake's own: it is written in the state.
        var otherBot = discord.State.CreateUser(new CreateUserInput("other-bot", IsBot: true)).Id;
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(otherBot, cancellationToken: Ct));

        // Observed (UR-003, step 2.c): 400, and no channel is created.
        Assert.Equal((HttpStatusCode.BadRequest, 50007), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal("Cannot send messages to this user", exception.Error.Message);
        Assert.Empty(Drain(subscription));
        Assert.Empty(discord.State.TakeProjection().Channels);
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50033")]
    public async Task GetDMChannelAsync_UnknownUser_Returns400InvalidRecipientsNotA50007()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetDMChannelAsync(424242, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.BadRequest, 50033), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("POST /users/@me/channels")]
    [Parity("50033")]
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

        Assert.Equal((HttpStatusCode.BadRequest, 50033), (exception.StatusCode, exception.Error!.Code));
        Assert.Single(discord.State.TakeProjection().Channels);
    }
}
