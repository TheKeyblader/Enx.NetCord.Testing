using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary><c>GET /guilds/{guild_id}/emojis</c> (M4-REST-04A), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ListGuildEmojisTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    public async Task GetGuildEmojisAsync_SeededEmojis_ReturnsThemInCreationOrderWithTheirCreator()
    {
        // Creation order and `user` always written by this route: hypotheses (UR-078).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var role = guild.Role("Moderators");
        var wave = guild.Emoji("wave");
        var party = guild.Emoji(
            "party",
            options: new()
            {
                Animated = true,
                Available = false,
                CreatorId = alice,
                Roles = [role],
            }
        );
        using var rest = discord.CreateRestClient();

        var emojis = await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([wave, party], emojis.Select(e => e.Id));
        Assert.Equal(["wave", "party"], emojis.Select(e => e.Name));
        Assert.Equal([guild.OwnerId, alice], emojis.Select(e => e.Creator!.Id));
        Assert.Equal([false, true], emojis.Select(e => e.Animated));
        Assert.Equal([true, false], emojis.Select(e => e.Available!.Value));
        Assert.All(emojis, e => Assert.Equal((true, false), (e.RequireColons!.Value, e.Managed!.Value)));
        Assert.All(emojis, e => Assert.Equal(guild.Id, e.GuildId));
        Assert.Empty(emojis[0].AllowedRoles!);
        Assert.Equal([role], emojis[1].AllowedRoles!);
        Assert.Equal(
            ["id", "name", "roles", "require_colons", "managed", "animated", "available", "user"],
            discord.Recorded.Requests[^1].ResponseBody!.Value[0].EnumerateObject().Select(p => p.Name)
        );
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    public async Task GetGuildEmojisAsync_GuildWithoutEmojis_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        discord.Seed.Guild("Other").Emoji("elsewhere");
        discord.Seed.ApplicationEmoji("app");
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GetGuildEmojisAsync_UnknownGuildOrGuildWithoutTheBot_ReturnsTheMatchingError()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojisAsync(424242, cancellationToken: Ct));
        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildEmojisAsync(elsewhere.Id, cancellationToken: Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(hidden, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("50035")]
    public async Task SendRequest_GuildIdThatIsNotASnowflake_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{"abc"}/emojis", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "guild_id")).Code);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/emojis")]
    [Parity("http:401")]
    public async Task GetGuildEmojisAsync_WithoutCredentialsOrWithAnUnknownToken_Returns401()
    {
        using var harness = CreateRealRoutesHarness();
        var guild = harness.Context.State.CreateGuild(new CreateGuildInput("Test", WithBot: true)).Value.Guild;
        using var anonymous = harness.CreateClient(rawToken: null);
        using var stranger = harness.CreateClient("NDM.other.token");

        foreach (var client in new[] { anonymous, stranger })
        {
            var exception = await Assert.ThrowsAsync<RestException>(() => client.GetGuildEmojisAsync(guild.Id, cancellationToken: Ct));

            AssertError(exception, HttpStatusCode.Unauthorized, 0);
        }
    }
}
