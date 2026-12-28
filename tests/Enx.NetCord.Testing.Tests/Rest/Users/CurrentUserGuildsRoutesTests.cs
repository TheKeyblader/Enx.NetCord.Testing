using System.Globalization;
using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Users;

public sealed class CurrentUserGuildsRoutesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Text(ulong id) => id.ToString(CultureInfo.InvariantCulture);

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_SeededGuilds_ListsTheGuildsOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct);

        Assert.Equal([first.Id, second.Id], guilds.Select(guild => guild.Id));
        Assert.Equal(["First", "Second"], guilds.Select(guild => guild.Name));
        Assert.All(guilds, guild =>
        {
            Assert.Null(guild.IconHash);
            Assert.Null(guild.BannerHash);
            Assert.False(guild.IsOwner);
            Assert.Empty(guild.Features);
            Assert.Null(guild.ApproximateUserCount);
            Assert.Null(guild.ApproximatePresenceCount);
        });
        discord.Recorded.ShouldHaveRequestedOnce("GET /users/@me/guilds");
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_NoGuild_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_GuildWithoutTheBot_IsNotListed()
    {
        await using var discord = FakeDiscord.Create();
        var home = discord.Seed.Guild("Home");
        discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct);

        Assert.Equal(home.Id, Assert.Single(guilds).Id);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_WithCounts_ReportsTheMemberCountAndNoPresence()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var listed = Assert.Single(
            await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { WithCounts = true }).ToListAsync(Ct)
        );

        Assert.Equal(4, listed.ApproximateUserCount); // the bot (amendment 04B) and the owner (amendment 04D) are members too
        Assert.Equal(0, listed.ApproximatePresenceCount);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_SeededIconAndBanner_AreReported()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildAsync(
            guild.Id,
            options =>
            {
                options.Icon = new ImageProperties(ImageFormat.Png, new byte[] { 1, 2, 3 });
                options.Banner = new ImageProperties(ImageFormat.Png, new byte[] { 4, 5, 6 });
            },
            cancellationToken: Ct
        );
        var expected = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);

        var listed = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));

        Assert.NotNull(expected.IconHash);
        Assert.Equal(expected.IconHash, listed.IconHash);
        Assert.Equal(expected.BannerHash, listed.BannerHash);
        Assert.NotNull(listed.BannerHash);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_DefaultGuild_ReportsEveryPermissionOfTheAdministratorBot()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var listed = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));

        Assert.Equal(FakeDiscordState.AllPermissions, (ulong)listed.Permissions!.Value);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_BotWithoutPermissions_ReportsTheEveryonePermissionsOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test", botPermissions: 0);
        using var rest = discord.CreateRestClient();

        var listed = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));

        Assert.Equal(FakeDiscordState.DefaultEveryonePermissions, (ulong)listed.Permissions!.Value);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_BotWithARole_AddsTheRolePermissions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var moderators = guild.Role("Moderators", options: new() { Permissions = (Permissions)(1UL << 40) });
        using var rest = discord.CreateRestClient();
        await rest.AddGuildUserRoleAsync(guild.Id, discord.ApplicationId, moderators, cancellationToken: Ct);

        var listed = Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));

        Assert.Equal(FakeDiscordState.DefaultEveryonePermissions | (1UL << 40), (ulong)listed.Permissions!.Value);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_GuildOwnedByTheBot_ReportsOwner()
    {
        await using var discord = FakeDiscord.Create();
        var owned = discord.Seed.Guild("Owned", ownerId: discord.ApplicationId);
        discord.Seed.Guild("Plain");
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct);

        Assert.True(Assert.Single(guilds, guild => guild.Id == owned.Id).IsOwner);
        Assert.False(Assert.Single(guilds, guild => guild.Id != owned.Id).IsOwner);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_BatchSize_PagesForwardInIdOrderWithAfter()
    {
        await using var discord = FakeDiscord.Create();
        var ids = Enumerable.Range(1, 5).Select(index => discord.Seed.Guild($"Guild {index}").Id).ToArray();
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { BatchSize = 2 }).ToListAsync(Ct);

        Assert.Equal(ids, guilds.Select(guild => guild.Id));
        var pages = discord.Recorded.Requests.Where(request => request.RouteTemplate == "/users/@me/guilds").ToList();
        Assert.Equal(3, pages.Count); // 2 + 2 + 1
        Assert.Equal(Text(ids[3]), Assert.Single(pages[2].Query, pair => pair.Key == "after").Value);
        Assert.Equal("2", Assert.Single(pages[2].Query, pair => pair.Key == "limit").Value);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_From_StartsAfterThatGuild()
    {
        await using var discord = FakeDiscord.Create();
        var ids = Enumerable.Range(1, 4).Select(index => discord.Seed.Guild($"Guild {index}").Id).ToArray();
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { From = ids[1] }).ToListAsync(Ct);

        Assert.Equal(ids[2..], guilds.Select(guild => guild.Id));
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_DirectionBefore_PagesBackwardInDescendingIdOrder()
    {
        await using var discord = FakeDiscord.Create();
        var ids = Enumerable.Range(1, 5).Select(index => discord.Seed.Guild($"Guild {index}").Id).ToArray();
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(
                new GuildsPaginationProperties { Direction = PaginationDirection.Before, BatchSize = 2 }
            )
            .ToListAsync(Ct);

        Assert.Equal(ids.Reverse(), guilds.Select(guild => guild.Id));
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_BeforeAGuild_ListsOnlyTheGuildsUnderIt()
    {
        await using var discord = FakeDiscord.Create();
        var ids = Enumerable.Range(1, 4).Select(index => discord.Seed.Guild($"Guild {index}").Id).ToArray();
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(
                new GuildsPaginationProperties { Direction = PaginationDirection.Before, From = ids[2] }
            )
            .ToListAsync(Ct);

        Assert.Equal([ids[1], ids[0]], guilds.Select(guild => guild.Id));
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task SendRequest_GetGuildsWithoutLimit_ReturnsUpTo200()
    {
        await using var discord = FakeDiscord.Create();
        for (var index = 0; index < 201; index++)
        {
            discord.Seed.Guild($"Guild {index}");
        }

        using var rest = discord.CreateRestClient();

        using var first = await ReadJsonAsync(rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", cancellationToken: Ct), Ct);
        using var limited = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", "?limit=3", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(200, first.RootElement.GetArrayLength());
        Assert.Equal(3, limited.RootElement.GetArrayLength());
    }

    [Theory]
    [Parity("GET /users/@me/guilds")]
    [Parity("50035")]
    [InlineData("?limit=0", "limit", "NUMBER_TYPE_MIN")]
    [InlineData("?limit=201", "limit", "NUMBER_TYPE_MAX")]
    [InlineData("?limit=many", "limit", "NUMBER_TYPE_COERCE")]
    [InlineData("?before=abc", "before", "NUMBER_TYPE_COERCE")]
    [InlineData("?after=-5", "after", "NUMBER_TYPE_COERCE")]
    [InlineData("?with_counts=maybe", "with_counts", "BOOLEAN_TYPE_CONVERT")] // Extrapolated from GET /guilds/{id} (UR-004, second run).
    [InlineData("?shard=-1", "shard", "NUMBER_TYPE_MIN")]
    public async Task SendRequest_GetGuildsWithAnInvalidQuery_Returns50035OnTheParameter(string query, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", query, cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    [Parity("50035")]
    public async Task SendRequest_GetGuildsWithSeveralInvalidParameters_ReportsEachOneAndAConversionCutsTheBounds()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var constraints = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", "?limit=0&before=x", cancellationToken: Ct)
        );
        var conversions = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", "?limit=x&before=y", cancellationToken: Ct)
        );

        // UR-074 (extrapolated outside guild channels and guilds): the conversion of `before` cuts the bound of `limit`.
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(constraints, "before")).Code);
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(constraints, "limit"));
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(conversions, "limit")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(conversions, "before")).Code);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task GetCurrentUserGuildsAsync_Shard_IsAcceptedAndListsEveryGuild()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var guilds = await rest.GetCurrentUserGuildsAsync(new GuildsPaginationProperties { Shard = 0 }).ToListAsync(Ct);

        Assert.Single(guilds);
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    public async Task SendRequest_GetGuilds_ReturnsTheMyGuildResponseShape()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/users/@me/guilds", "?with_counts=true", cancellationToken: Ct),
            Ct
        );

        var entry = json.RootElement[0];
        Assert.Equal(Text(guild.Id), entry.GetProperty("id").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, entry.GetProperty("icon").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, entry.GetProperty("banner").ValueKind);
        Assert.False(entry.GetProperty("owner").GetBoolean());
        Assert.Equal(System.Text.Json.JsonValueKind.String, entry.GetProperty("permissions").ValueKind);
        Assert.Equal(0, entry.GetProperty("features").GetArrayLength());
        Assert.Equal(2, entry.GetProperty("approximate_member_count").GetInt32()); // the bot and the owner
        Assert.Equal(0, entry.GetProperty("approximate_presence_count").GetInt32());
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("http:204")]
    public async Task LeaveGuildAsync_Member_Returns204AndTheGuildIsNoLongerListed()
    {
        await using var discord = FakeDiscord.Create();
        var kept = discord.Seed.Guild("Kept");
        var left = discord.Seed.Guild("Left");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(left.Id, cancellationToken: Ct);

        Assert.Equal(kept.Id, Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct)).Id);
        var attempt = Assert.Single(discord.Recorded.Requests, request => request.RouteTemplate == "/users/@me/guilds/{guild_id}");
        Assert.Equal(HttpStatusCode.NoContent, attempt.StatusCode);
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_Member_KeepsTheGuildInTheStateAndRemovesOnlyTheBotMembership()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        Assert.NotNull(discord.State.FindGuild(guild.Id));
        Assert.NotNull(discord.State.FindChannel(general.Id));
        Assert.Null(discord.State.FindMember(guild.Id, discord.ApplicationId));
        Assert.NotNull(discord.State.FindMember(guild.Id, alice));
        Assert.NotNull(discord.State.FindUser(discord.ApplicationId));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_Member_CommitsOneMemberRemovedOfTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        var change = Assert.IsType<MemberRemoved>(Assert.Single(Drain(subscription)));
        Assert.Equal(guild.Id, change.Member.GuildId);
        Assert.Equal(discord.ApplicationId, change.User.Id);
        Assert.True(change.User.IsBot);
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task LeaveGuildAsync_Member_MakesTheGuildHiddenAndItsSubresourcesForbidden()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildAsync(guild.Id, cancellationToken: Ct));
        Assert.Equal((HttpStatusCode.NotFound, 10004), (hidden.StatusCode, hidden.Error!.Code));
        var channels = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildChannelsAsync(guild.Id, cancellationToken: Ct));
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (channels.StatusCode, channels.Error!.Code));
        var message = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendMessageAsync(general.Id, new MessageProperties { Content = "hi" }, cancellationToken: Ct)
        );
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (message.StatusCode, message.Error!.Code));
        // Reading a member hides the guild like the guild itself (observed, UR-001); the member list, not observed, does not.
        var member = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildUserAsync(guild.Id, discord.ApplicationId, cancellationToken: Ct)
        );
        Assert.Equal((HttpStatusCode.NotFound, 10004), (member.StatusCode, member.Error!.Code));
        var members = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildUsersAsync(guild.Id).ToListAsync(Ct).AsTask());
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (members.StatusCode, members.Error!.Code));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("10004")]
    public async Task LeaveGuildAsync_SecondLeave_Returns10004AndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("10004")]
    public async Task LeaveGuildAsync_UnknownGuild_Returns10004()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(123456789, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("10004")]
    public async Task LeaveGuildAsync_GuildWithoutTheBot_Returns10004AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var alice = elsewhere.Member("alice");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(elsewhere.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.NotFound, 10004), (exception.StatusCode, exception.Error!.Code));
        Assert.NotNull(discord.State.FindMember(elsewhere.Id, alice));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("50035")]
    public async Task SendRequest_LeaveGuildWithANonSnowflake_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Delete, $"/users/@me/guilds/{"abc"}", cancellationToken: Ct)
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "guild_id")).Code);
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("50055")]
    public async Task LeaveGuildAsync_GuildOwnedByTheBot_Returns50055AndKeepsTheMembership()
    {
        await using var discord = FakeDiscord.Create();
        var owned = discord.Seed.Guild("Owned", ownerId: discord.ApplicationId);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.LeaveGuildAsync(owned.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.BadRequest, 50055), (exception.StatusCode, exception.Error!.Code));
        Assert.NotNull(discord.State.FindMember(owned.Id, discord.ApplicationId));
        Assert.Equal(owned.Id, Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct)).Id);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_GuildWithAnOwnerOtherThanTheBot_IsAllowed()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var guild = discord.Seed.Guild("Alice's", ownerId: alice);
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
        Assert.NotNull(discord.State.FindMember(guild.Id, alice)); // the owner stays a member
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_DefaultSeededGuild_IsAllowedBecauseTheOwnerIsNotTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct));
        Assert.NotNull(discord.State.FindMember(guild.Id, guild.OwnerId));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("GET /users/@me/guilds")]
    public async Task SeedMember_BotAfterLeaving_ReenrollsItAndTheGuildIsVisibleAgain()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        Assert.Equal(discord.ApplicationId, guild.Member(discord.ApplicationId));

        Assert.Equal("Test", (await rest.GetGuildAsync(guild.Id, cancellationToken: Ct)).Name);
        Assert.Equal(guild.Id, Assert.Single(await rest.GetCurrentUserGuildsAsync().ToListAsync(Ct)).Id);
        var facts = Drain(subscription);
        Assert.Equal(2, facts.Count); // MemberAdded, then BotJoinedGuild (M3-02)
        Assert.Equal(discord.ApplicationId, Assert.IsType<MemberAdded>(facts[0]).User.Id);
        Assert.Equal(guild.Id, Assert.IsType<BotJoinedGuild>(Assert.Single(facts.Skip(1))).Guild.Guild.Id);
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct); // and it can leave again
    }

    [Fact]
    [Parity("GET /users/@me/guilds")]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("http:401")]
    public async Task GuildsRoutes_WithoutCredentialsOrWithAnUnknownToken_Return401()
    {
        using var harness = CreateRealRoutesHarness();
        using var anonymous = harness.CreateClient(rawToken: null);
        using var stranger = harness.CreateClient("NDM.other.token");

        foreach (var client in new[] { anonymous, stranger })
        {
            var attempts = new Func<Task>[]
            {
                () => client.GetCurrentUserGuildsAsync().ToListAsync(Ct).AsTask(),
                () => client.LeaveGuildAsync(1, cancellationToken: Ct),
            };
            foreach (var attempt in attempts)
            {
                var exception = await Assert.ThrowsAsync<RestException>(attempt);
                Assert.Equal((HttpStatusCode.Unauthorized, 0), (exception.StatusCode, exception.Error!.Code));
            }
        }
    }

    [Fact]
    [Parity("GET /users/@me/guilds/{guild_id}/member")]
    [Parity("http:401")]
    public async Task GetCurrentUserGuildUserAsync_BotToken_Returns401BecauseTheRouteNeedsAnOAuth2Token()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetCurrentUserGuildUserAsync(guild.Id, cancellationToken: Ct));

        Assert.Equal((HttpStatusCode.Unauthorized, 0), (exception.StatusCode, exception.Error!.Code));
        var attempt = Assert.Single(discord.Recorded.Requests);
        Assert.Equal("/users/@me/guilds/{guild_id}/member", attempt.RouteTemplate);
        Assert.Equal(HttpStatusCode.Unauthorized, attempt.StatusCode);
    }
}
