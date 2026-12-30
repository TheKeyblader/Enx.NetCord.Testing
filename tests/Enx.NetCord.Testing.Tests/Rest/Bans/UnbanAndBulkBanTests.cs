using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Bans;

/// <summary><c>DELETE /guilds/{guild_id}/bans/{user_id}</c> and <c>POST /guilds/{guild_id}/bulk-ban</c> (M1-REST-09) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class UnbanAndBulkBanTests
{
    private static readonly DateTimeOffset Now = VirtualTimeProvider.DefaultNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task UnbanGuildUserAsync_BannedUser_Returns204RemovesTheBanAndPublishesBanRemoved()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice, "oops");
        using var subscription = discord.State.SubscribeGateway();

        await rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10026);
        Assert.Empty(await rest.GetGuildBansAsync(guild.Id).ToListAsync(Ct));
        var facts = Drain(subscription);
        Assert.Equal([typeof(BanRemoved), typeof(AuditLogEntryCreated)], facts.Select(fact => fact.GetType()));
        var removed = Assert.IsType<BanRemoved>(facts[0]);
        Assert.Equal(
            (guild.Id, alice, "oops", "alice"),
            (removed.Ban.GuildId, removed.Ban.UserId, removed.Ban.Reason, removed.User.Username)
        );
        Assert.Null(discord.State.FindMember(guild.Id, alice)); // the user does not come back by themselves
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests.Single(r => r.Method == "DELETE").StatusCode);
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task UnbanGuildUserAsync_ThenSeedingTheUserAgain_AllowsTheMembership()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice);
        await rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        guild.Member(alice);

        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10026")]
    public async Task UnbanGuildUserAsync_UserWhoIsNotBanned_Returns10026AndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10026);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task UnbanGuildUserAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        elsewhere.Ban(carol);
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.UnbanGuildUserAsync(424242, carol, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.UnbanGuildUserAsync(elsewhere.Id, carol, cancellationToken: Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.NotNull(discord.State.FindBan(elsewhere.Id, carol)); // the refused unban lifted nothing
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BanGuildUsersAsync_SeveralUsers_BansThemAndReportsTheFailedOnes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var stranger = discord.Seed.User("stranger");
        var already = guild.Member("already");
        var recent = general.Message("recent", alice, IdAt(Now - TimeSpan.FromMinutes(5), 1));
        var old = general.Message("old", alice, IdAt(Now - TimeSpan.FromHours(5), 2));
        using var rest = discord.CreateRestClient();
        guild.Ban(already, "first");
        using var subscription = discord.State.SubscribeGateway();

        var result = await rest.BanGuildUsersAsync(
            guild.Id,
            [bob, 424242, alice, already, stranger, discord.ApplicationId],
            3600,
            new RestRequestProperties { AuditLogReason = "raid" },
            Ct
        );

        Assert.Equal([bob, alice, stranger], result.BannedUsers);
        Assert.Equal([424242UL, already, discord.ApplicationId], result.FailedUsers); // unknown, already banned, the bot
        Assert.Equal("raid", (await rest.GetGuildBanAsync(guild.Id, bob, cancellationToken: Ct)).Reason);
        Assert.Equal("first", (await rest.GetGuildBanAsync(guild.Id, already, cancellationToken: Ct)).Reason); // an existing ban is untouched
        Assert.Null(discord.State.FindMember(guild.Id, alice));
        Assert.Null(discord.State.FindMember(guild.Id, bob));
        Assert.NotNull(discord.State.FindMember(guild.Id, discord.ApplicationId));
        Assert.Equal(old, Assert.Single(await rest.GetMessagesAsync(general.Id).ToListAsync(Ct)).Id);
        Assert.Null(discord.State.FindMessage(general.Id, recent));
        var facts = Drain(subscription);

        // bob, then alice (and her recent message), then stranger, then one audit log entry for each of them
        Assert.Equal(
            [
                typeof(MemberRemoved),
                typeof(BanAdded),
                typeof(MemberRemoved),
                typeof(BanAdded),
                typeof(MessageDeleted),
                typeof(BanAdded),
                typeof(AuditLogEntryCreated),
                typeof(AuditLogEntryCreated),
                typeof(AuditLogEntryCreated),
            ],
            facts.Select(f => f.GetType()).ToArray()
        );
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests.Last().StatusCode);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("500000")]
    public async Task BanGuildUsersAsync_NobodyCanBeBanned_Returns500000AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice);
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BanGuildUsersAsync(guild.Id, [alice, 424242, discord.ApplicationId], cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.InternalServerError, 500000);
        Assert.Equal("Failed to ban users", exception.Error!.Message);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("500000")]
    public async Task BanGuildUsersAsync_EmptyList_Returns500000()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUsersAsync(guild.Id, [], cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.InternalServerError, 500000);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BanGuildUsersAsync_TheGuildOwner_IsAFailedUser()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var bob = discord.Seed.User("bob");
        var owned = discord.Seed.Guild("Owned", ownerId: alice);
        using var rest = discord.CreateRestClient();

        var result = await rest.BanGuildUsersAsync(owned.Id, [alice, bob], cancellationToken: Ct);

        Assert.Equal([bob], result.BannedUsers);
        Assert.Equal([alice], result.FailedUsers);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BanGuildUsersAsync_TheBotAndTheDefaultOwner_AreFailedUsers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = discord.Seed.User("bob");
        using var rest = discord.CreateRestClient();

        var result = await rest.BanGuildUsersAsync(guild.Id, [guild.OwnerId, bob, discord.ApplicationId], cancellationToken: Ct);

        Assert.Equal([bob], result.BannedUsers);
        Assert.Equal([guild.OwnerId, discord.ApplicationId], result.FailedUsers);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BanGuildUsersAsync_MaximumOf200Users_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 200).Select(i => discord.Seed.User($"u{i}")).ToArray();
        using var rest = discord.CreateRestClient();

        var result = await rest.BanGuildUsersAsync(guild.Id, users, 604800, cancellationToken: Ct);

        Assert.Equal(users, result.BannedUsers);
        Assert.Empty(result.FailedUsers);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task BanGuildUsersAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var carol = elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUsersAsync(424242, [carol], cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUsersAsync(elsewhere.Id, [carol], cancellationToken: Ct));

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.NotNull(discord.State.FindMember(elsewhere.Id, carol));
        Assert.Null(discord.State.FindBan(elsewhere.Id, carol));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("50035")]
    public async Task BanGuildUsersAsync_MoreThan200Users_Returns50035AndBansNobody()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var users = Enumerable.Range(1, 201).Select(i => discord.Seed.User($"u{i}")).ToArray();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.BanGuildUsersAsync(guild.Id, users, cancellationToken: Ct));

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "user_ids")).Code);
        Assert.Null(discord.State.FindBan(guild.Id, users[0]));
    }

    [Theory]
    [InlineData("""{}""", "user_ids", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"user_ids":null}""", "user_ids", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"user_ids":"1"}""", "user_ids", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"user_ids":["1","1"]}""", "user_ids", "BASE_TYPE_ARRAY_UNIQUE")]
    [InlineData("""{"user_ids":["abc"]}""", "user_ids.0", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"user_ids":[],"delete_message_seconds":604801}""", "delete_message_seconds", "NUMBER_TYPE_MAX")]
    [InlineData("""{"user_ids":[],"delete_message_seconds":-1}""", "delete_message_seconds", "NUMBER_TYPE_MIN")]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("50035")]
    public async Task SendRequest_BulkBanWithInvalidBody_Returns50035(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/guilds/{guild.Id}/bulk-ban", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field.Split('.'))).Code);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    [Parity("50109")]
    public async Task SendRequest_BulkBanWithNoBody_Returns50109()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, $"/guilds/{guild.Id}/bulk-ban", cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50109);
    }
}
