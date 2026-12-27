using System.Net;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Bans;

/// <summary><c>GET /guilds/{guild_id}/bans</c> and <c>/bans/{user_id}</c> (M1-REST-09) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ReadBansTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    public async Task GetGuildBanAsync_BannedUser_ReturnsTheUserAndTheReason()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice, "rude");

        var ban = await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct);

        Assert.Equal((alice, "alice", "rude", guild.Id), (ban.User.Id, ban.User.Username, ban.Reason, ban.GuildId));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10026")]
    public async Task GetGuildBanAsync_UserWhoIsNotBanned_Returns10026()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var member = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct));
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(guild.Id, 424242, cancellationToken: Ct));

        AssertError(member, HttpStatusCode.NotFound, 10026);
        AssertError(unknown, HttpStatusCode.NotFound, 10026);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task ReadBans_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(424242, carol, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(elsewhere.Id, carol, cancellationToken: Ct));
        var listUnknown = await Assert.ThrowsAsync<RestException>(async () => await rest.GetGuildBansAsync(424242).ToListAsync(Ct));
        var listDenied = await Assert.ThrowsAsync<RestException>(async () => await rest.GetGuildBansAsync(elsewhere.Id).ToListAsync(Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        AssertError(listUnknown, HttpStatusCode.NotFound, 10004);
        AssertError(listDenied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task GetGuildBansAsync_NoBan_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task GetGuildBansAsync_SeveralBans_AreListedByAscendingUserIdWithTheirReasons()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var users = new[] { discord.Seed.User("u1"), discord.Seed.User("u2"), discord.Seed.User("u3") };
        using var rest = discord.CreateRestClient();
        foreach (var user in users.AsEnumerable().Reverse()) // banned in descending order: the listing must not follow the ban order
        {
            guild.Ban(user, $"r{user}");
        }

        other.Ban(users[0]);

        var bans = await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct);
        Assert.Equal(users, bans.Select(b => b.User.Id));
        Assert.Equal(users.Select(u => $"r{u}"), bans.Select(b => b.Reason));
        Assert.Single(await rest.GetGuildBansAsync(other.Id).ToListAsync(Ct));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task GetGuildBansAsync_BatchesAfter_PagesForwardInUserIdOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 5).Select(i => discord.Seed.User($"u{i}")).ToArray();
        using var rest = discord.CreateRestClient();
        foreach (var user in users)
        {
            guild.Ban(user);
        }

        var bans = await rest.GetGuildBansAsync(guild.Id, new PaginationProperties<ulong> { BatchSize = 2 }).ToListAsync(Ct);

        Assert.Equal(users, bans.Select(b => b.User.Id));
        Assert.Equal(3, discord.Recorded.Requests.Count(r => r.Method == "GET")); // 2 + 2 + 1
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task GetGuildBansAsync_BatchesBefore_PagesBackwardFromTheClosestUsers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 5).Select(i => discord.Seed.User($"u{i}")).ToArray();
        using var rest = discord.CreateRestClient();
        foreach (var user in users)
        {
            guild.Ban(user);
        }

        var bans = await rest.GetGuildBansAsync(
                guild.Id,
                new PaginationProperties<ulong>
                {
                    Direction = PaginationDirection.Before,
                    From = users[4],
                    BatchSize = 2,
                }
            )
            .ToListAsync(Ct);

        // NetCord reverses each page: the page before u5 is [u3, u4], then [u1, u2], then nothing.
        Assert.Equal([users[3], users[2], users[1], users[0]], bans.Select(b => b.User.Id));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    public async Task SendRequest_BeforeAndAfter_OnlyBeforeIsRespectedAndTheDefaultLimitIs1000()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 4).Select(i => discord.Seed.User($"u{i}")).ToArray();
        using var rest = discord.CreateRestClient();
        foreach (var user in users)
        {
            guild.Ban(user);
        }

        using var both = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Get,
                $"/guilds/{guild.Id}/bans",
                $"?before={users[2]}&after={users[0]}",
                cancellationToken: Ct
            ),
            Ct
        );
        using var all = await ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/bans", cancellationToken: Ct), Ct);
        using var after = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/bans", $"?after={users[1]}&limit=1", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(
            [users[0], users[1]],
            both.RootElement.EnumerateArray()
                .Select(b =>
                    ulong.Parse(b.GetProperty("user").GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                )
        );
        Assert.Equal(4, all.RootElement.GetArrayLength());
        Assert.Equal(
            users[2].ToString(System.Globalization.CultureInfo.InvariantCulture),
            Assert.Single(after.RootElement.EnumerateArray()).GetProperty("user").GetProperty("id").GetString()
        );
    }

    [Theory]
    [InlineData("?limit=0", "limit", "NUMBER_TYPE_MIN")]
    [InlineData("?limit=1001", "limit", "NUMBER_TYPE_MAX")]
    [InlineData("?limit=many", "limit", "NUMBER_TYPE_COERCE")]
    [InlineData("?before=abc", "before", "NUMBER_TYPE_COERCE")]
    [InlineData("?after=abc", "after", "NUMBER_TYPE_COERCE")]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("50035")]
    public async Task SendRequest_ListWithInvalidQuery_Returns50035(string query, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/bans", query, cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50035")]
    public async Task SendRequest_BadGuildOrUserId_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var list = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{"abc"}/bans", cancellationToken: Ct)
        );
        var one = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{"1"}/bans/{"xyz"}", cancellationToken: Ct)
        );
        var unban = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Delete, $"/guilds/{"1"}/bans/{"xyz"}", cancellationToken: Ct)
        );
        var unbanGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Delete, $"/guilds/{"abc"}/bans/{"1"}", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(list, "guild_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(one, "user_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(unban, "user_id")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(unbanGuild, "guild_id")).Code);
    }
}
