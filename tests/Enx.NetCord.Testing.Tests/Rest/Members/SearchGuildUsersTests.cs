using System.Globalization;
using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Members;

/// <summary>
/// <c>POST /guilds/{guild_id}/members-search</c> (M1-REST-07B), a route NetCord calls (<c>SearchGuildUsersAsync</c>) that the pinned
/// specification does not document, through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class SearchGuildUsersTests
{
    private const string Route = "POST /guilds/{guild_id}/members-search";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A fake whose clock the test moves, so the members join one minute apart (the bot is the first, at the start).
    private static FakeDiscord CreateWithClock(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        return FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
    }

    private static ulong[] JoinOneMinuteApart(SeededGuild guild, FakeTimeProvider clock, params string[] names)
    {
        var ids = new ulong[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            ids[i] = guild.Member(names[i]);
        }

        return ids;
    }

    private static async Task<List<GuildUserInfo>> CollectAsync(IAsyncEnumerable<GuildUserInfo> infos)
    {
        var all = new List<GuildUserInfo>();
        await foreach (var info in infos.WithCancellation(Ct))
        {
            all.Add(info);
        }

        return all;
    }

    private static async Task<JsonDocument> SendRawAsync(RestClient rest, ulong guildId, string json) =>
        await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Post, Json(json), $"/guilds/{guildId}/members-search", cancellationToken: Ct),
            Ct
        );

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_NoQuery_ReturnsEveryMemberNewestFirstWithTheJoinDefaults()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var ids = JoinOneMinuteApart(guild, clock, "alice", "bob", "carol");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(rest.SearchGuildUsersAsync(guild.Id));

        // The bot and the owner joined together at the start: the owner has the larger ID, so it comes first of the two.
        Assert.Equal([ids[2], ids[1], ids[0], guild.OwnerId, discord.ApplicationId], infos.Select(info => info.User.Id));
        Assert.Equal(["carol", "bob", "alice"], infos.Take(3).Select(info => info.User.Username));
        Assert.All(infos, info =>
        {
            Assert.Null(info.SourceInviteCode);
            Assert.Null(info.InviterId);
            Assert.Equal(guild.Id, info.User.GuildId);
        });
        Assert.Equal(discord.State.FindMember(guild.Id, ids[0])!.JoinedAt, infos[2].User.JoinedAt);
        var attempt = Assert.Single(discord.Recorded.Requests);
        Assert.Equal(HttpStatusCode.OK, attempt.StatusCode);
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_MembersJoinedAtTheSameInstant_AreOrderedByDescendingUserId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(rest.SearchGuildUsersAsync(guild.Id));

        Assert.Equal(new[] { discord.ApplicationId, guild.OwnerId, alice, bob }.OrderDescending(), infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task GetInfoAsync_GuildUser_FindsThemByUserIdWithABatchOfOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var user = await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        var info = await user.GetInfoAsync();

        Assert.Equal(alice, info.User.Id);
        Assert.Equal(1, discord.Recorded.Requests[^1].RequestBody!.Value.GetProperty("limit").GetInt32());
        Assert.Equal(
            alice.ToString(CultureInfo.InvariantCulture),
            discord
                .Recorded.Requests[^1]
                .RequestBody!.Value.GetProperty("and_query")
                .GetProperty("user_id")
                .GetProperty("or_query")[0]
                .ToString()
        );
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_UserIdsInOrQuery_ReturnsOnlyThoseMembers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        var carol = guild.Member("carol");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { OrQuery = [new UserIdsGuildUsersSearchQuery([alice, carol, 424242])] }
            )
        );

        Assert.Equal([carol, alice], infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_UsernamesQuery_MatchesUsernameOrNicknamePrefixIgnoringCase()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        var carol = guild.Member("carol");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildUserAsync(guild.Id, carol, o => o.Nickname = "Ally", cancellationToken: Ct);

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { AndQuery = [new UsernamesGuildUsersSearchQuery(["AL"])] }
            )
        );

        Assert.Equal([carol, alice], infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_AndQueryAndOrQuery_KeepsMembersMeetingBothSides()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        using var rest = discord.CreateRestClient();

        // and_query: one of the named IDs; or_query: a username starting with a or b. Carol fails the or side, the bot the and side.
        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    AndQuery = [new UserIdsGuildUsersSearchQuery([alice, bob, carol])],
                    OrQuery = [new UsernamesGuildUsersSearchQuery(["a", "b"])],
                }
            )
        );

        Assert.Equal([bob, alice], infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_SafetySignalsOfAnOrQuery_MatchesTheTimedOutMemberOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.Member("bob");
        using var rest = discord.CreateRestClient();
        var until = VirtualTimeProvider.DefaultNow.AddHours(2);
        await rest.ModifyGuildUserAsync(guild.Id, alice, o => o.TimeOutUntil = until, cancellationToken: Ct);

        var timedOut = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    OrQuery = [new SafetySignalsGuildUsersSearchQuery { TimedOutUntil = until.AddHours(-1) }],
                }
            )
        );
        var tooLate = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    OrQuery = [new SafetySignalsGuildUsersSearchQuery { TimedOutUntil = until.AddHours(1) }],
                }
            )
        );
        var unusual = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    AndQuery = [new SafetySignalsGuildUsersSearchQuery { UnusualAccountActivity = true }],
                }
            )
        );

        Assert.Equal([alice], timedOut.Select(info => info.User.Id));
        Assert.Empty(tooLate);
        Assert.Empty(unusual);
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_BatchSmallerThanTheMatches_PagesNewestFirstWithAfterCursors()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var ids = JoinOneMinuteApart(guild, clock, "a", "b", "c", "d", "e");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(rest.SearchGuildUsersAsync(guild.Id, new GuildUsersSearchPaginationProperties { BatchSize = 2 }));

        Assert.Equal([.. ids.Reverse(), guild.OwnerId, discord.ApplicationId], infos.Select(info => info.User.Id));
        var requests = discord.Recorded.Requests;
        Assert.Equal(4, requests.Count); // 2 + 2 + 2, then a short page of one (seven members: five joiners, the owner and the bot)
        Assert.False(requests[0].RequestBody!.Value.TryGetProperty("after", out _));
        var cursor = requests[1].RequestBody!.Value.GetProperty("after");
        Assert.Equal(infos[1].User.JoinedAt!.Value.ToUnixTimeMilliseconds(), cursor.GetProperty("guild_joined_at").GetInt64());
        Assert.Equal(infos[1].User.Id.ToString(CultureInfo.InvariantCulture), cursor.GetProperty("user_id").ToString());
        Assert.All(requests, request => Assert.Equal(2, request.RequestBody!.Value.GetProperty("limit").GetInt32()));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_DirectionAfter_PagesOldestFirstWithBeforeCursors()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var ids = JoinOneMinuteApart(guild, clock, "a", "b", "c", "d");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { Direction = PaginationDirection.After, BatchSize = 2 }
            )
        );

        Assert.Equal([discord.ApplicationId, guild.OwnerId, .. ids], infos.Select(info => info.User.Id));
        var requests = discord.Recorded.Requests;
        Assert.True(requests[0].RequestBody!.Value.TryGetProperty("before", out _)); // NetCord starts from the smallest possible cursor
        Assert.False(requests[0].RequestBody!.Value.TryGetProperty("after", out _));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_FromACursor_ReturnsOnlyMembersWhoJoinedBeforeIt()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var ids = JoinOneMinuteApart(guild, clock, "a", "b", "c", "d");
        using var rest = discord.CreateRestClient();
        var c = discord.State.FindMember(guild.Id, ids[2])!;

        var older = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { From = new GuildUsersSearchTimestamp(c.JoinedAt, ids[2]) }
            )
        );
        var newer = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    From = new GuildUsersSearchTimestamp(c.JoinedAt, ids[2]),
                    Direction = PaginationDirection.After,
                }
            )
        );

        Assert.Equal([ids[1], ids[0], guild.OwnerId, discord.ApplicationId], older.Select(info => info.User.Id));
        Assert.Equal([ids[3]], newer.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_CursorWithTheSameInstant_BreaksTheTieOnTheUserId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var a = guild.Member("a");
        var b = guild.Member("b");
        var c = guild.Member("c");
        using var rest = discord.CreateRestClient();
        var joinedAt = discord.State.FindMember(guild.Id, b)!.JoinedAt;

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { From = new GuildUsersSearchTimestamp(joinedAt, b) }
            )
        );

        Assert.Equal([a, guild.OwnerId, discord.ApplicationId], infos.Select(info => info.User.Id));
        Assert.DoesNotContain(c, infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_BreakingAfterTheFirstResults_AsksOneBatchOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var i = 0; i < 6; i++)
        {
            guild.Member($"user{i}");
        }

        using var rest = discord.CreateRestClient();

        var infos = new List<GuildUserInfo>();
        await foreach (
            var info in rest.SearchGuildUsersAsync(guild.Id, new GuildUsersSearchPaginationProperties { BatchSize = 3 })
                .WithCancellation(Ct)
        )
        {
            infos.Add(info);
            if (infos.Count == 3)
            {
                break;
            }
        }

        Assert.Equal(3, infos.Count);
        discord.Recorded.ShouldHaveRequestedOnce($"POST /guilds/{guild.Id}/members-search");
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_EmptyBody_ReturnsTheDefaultPageOf25AndTheCounts()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        for (var i = 0; i < 29; i++)
        {
            guild.Member($"user{i}");
        }

        using var rest = discord.CreateRestClient();

        using var document = await SendRawAsync(rest, guild.Id, "{}");

        var root = document.RootElement;
        Assert.Equal(Raw(guild.Id), root.GetProperty("guild_id").GetString());
        Assert.Equal(25, root.GetProperty("members").GetArrayLength());
        Assert.Equal(25, root.GetProperty("page_result_count").GetInt32());
        Assert.Equal(31, root.GetProperty("total_result_count").GetInt32()); // 29 members, the bot and the owner
        var first = root.GetProperty("members")[0];
        Assert.Equal(0, first.GetProperty("join_source_type").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("source_invite_code").ValueKind);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("inviter_id").ValueKind);
        Assert.Equal("user28", first.GetProperty("member").GetProperty("user").GetProperty("username").GetString());
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_RoleIdsAndJoinRange_FilterTheMembers()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        var ids = JoinOneMinuteApart(guild, clock, "a", "b", "c");
        using var rest = discord.CreateRestClient();
        await rest.AddGuildUserRoleAsync(guild.Id, ids[0], moderators, cancellationToken: Ct);
        await rest.AddGuildUserRoleAsync(guild.Id, ids[2], moderators, cancellationToken: Ct);
        var secondJoin = discord.State.FindMember(guild.Id, ids[1])!.JoinedAt.ToUnixTimeMilliseconds();

        using var withRole = await SendRawAsync(
            rest,
            guild.Id,
            """{"and_query":{"role_ids":{"or_query":["ROLE"]}}}""".Replace("ROLE", Raw(moderators))
        );
        using var rangeAndRole = await SendRawAsync(
            rest,
            guild.Id,
            """{"and_query":{"role_ids":{"and_query":["ROLE"]},"guild_joined_at":{"range":{"gte":JOINED}}}}"""
                .Replace("ROLE", Raw(moderators))
                .Replace("JOINED", secondJoin.ToString(CultureInfo.InvariantCulture))
        );
        using var bounded = await SendRawAsync(
            rest,
            guild.Id,
            """{"or_query":{"guild_joined_at":{"range":{"gte":JOINED,"lte":JOINED}}}}""".Replace(
                "JOINED",
                secondJoin.ToString(CultureInfo.InvariantCulture)
            )
        );

        Assert.Equal([ids[2], ids[0]], withRole.RootElement.GetProperty("members").EnumerateArray().Select(Id));
        Assert.Equal([ids[2]], rangeAndRole.RootElement.GetProperty("members").EnumerateArray().Select(Id));
        Assert.Equal([ids[1]], bounded.RootElement.GetProperty("members").EnumerateArray().Select(Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_BeforeAndAfterCursors_BeforeWinsAndReturnsTheNearestNewerMembers()
    {
        await using var discord = CreateWithClock(out var clock);
        var guild = discord.Seed.Guild("Test");
        var ids = JoinOneMinuteApart(guild, clock, "a", "b", "c", "d", "e");
        using var rest = discord.CreateRestClient();
        var joinedAt = discord.State.FindMember(guild.Id, ids[1])!.JoinedAt.ToUnixTimeMilliseconds();

        using var before = await SendRawAsync(
            rest,
            guild.Id,
            $$$"""{"limit":2,"before":{"guild_joined_at":{{{joinedAt}}},"user_id":"{{{ids[1]}}}"},"after":{"guild_joined_at":1,"user_id":"1"}}"""
        );

        // The two members just above b, still newest first; not the two newest.
        Assert.Equal([ids[3], ids[2]], before.RootElement.GetProperty("members").EnumerateArray().Select(Id));
        Assert.Equal(7, before.RootElement.GetProperty("total_result_count").GetInt32()); // the total ignores the page
    }

    [Fact]
    [Parity(Route)]
    [Parity("10004")]
    [Parity("50001")]
    public async Task SearchGuildUsersAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        elsewhere.Member("carol");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => CollectAsync(rest.SearchGuildUsersAsync(424242)));
        var denied = await Assert.ThrowsAsync<RestException>(() => CollectAsync(rest.SearchGuildUsersAsync(elsewhere.Id)));
        elsewhere.Member(discord.ApplicationId);

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Equal(3, (await CollectAsync(rest.SearchGuildUsersAsync(elsewhere.Id))).Count); // the owner, carol and the bot
    }

    [Fact]
    [Parity(Route)]
    [Parity("50035")]
    public async Task SendRequest_LimitOutOfRangeOrNotANumber_Return50035AtLimit()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var zero = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, """{"limit":0}"""));
        var huge = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, """{"limit":1001}"""));
        var text = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, """{"limit":"many"}"""));
        using var biggest = await SendRawAsync(rest, guild.Id, """{"limit":1000}""");

        Assert.Equal("NUMBER_TYPE_MIN", Assert.Single(FieldErrors(zero, "limit")).Code);
        Assert.Equal("NUMBER_TYPE_MAX", Assert.Single(FieldErrors(huge, "limit")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(text, "limit")).Code);
        Assert.Equal(2, biggest.RootElement.GetProperty("members").GetArrayLength()); // the bot and the owner
    }

    [Fact]
    [Parity(Route)]
    [Parity("50035")]
    public async Task SendRequest_MalformedQueryAndCursor_Return50035AtTheirPaths()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var notObject = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, """{"and_query":"alice"}"""));
        var badId = await Assert.ThrowsAsync<RestException>(() =>
            SendRawAsync(rest, guild.Id, """{"or_query":{"user_id":{"or_query":["1","x"]}}}""")
        );
        var badName = await Assert.ThrowsAsync<RestException>(() =>
            SendRawAsync(rest, guild.Id, """{"or_query":{"usernames":{"or_query":["a",5]}}}""")
        );
        var badRange = await Assert.ThrowsAsync<RestException>(() =>
            SendRawAsync(rest, guild.Id, """{"and_query":{"guild_joined_at":{"range":{"gte":"soon"}}}}""")
        );
        var badFlag = await Assert.ThrowsAsync<RestException>(() =>
            SendRawAsync(rest, guild.Id, """{"and_query":{"safety_signals":{"unusual_account_activity":"yes"}}}""")
        );
        var halfCursor = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, """{"after":{"guild_joined_at":5}}"""));
        var badCursor = await Assert.ThrowsAsync<RestException>(() =>
            SendRawAsync(rest, guild.Id, """{"before":{"guild_joined_at":"x","user_id":"y"}}""")
        );

        Assert.Equal("MODEL_TYPE_CONVERT", Assert.Single(FieldErrors(notObject, "and_query")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(badId, "or_query", "user_id", "or_query", "1")).Code);
        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(badName, "or_query", "usernames", "or_query", "1")).Code);
        Assert.Equal("BIGINT_TYPE_COERCE", Assert.Single(FieldErrors(badRange, "and_query", "guild_joined_at", "range", "gte")).Code);
        Assert.Equal(
            "BOOLEAN_TYPE_CONVERT",
            Assert.Single(FieldErrors(badFlag, "and_query", "safety_signals", "unusual_account_activity")).Code
        );
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(halfCursor, "after", "user_id")).Code);
        Assert.Equal("BIGINT_TYPE_COERCE", Assert.Single(FieldErrors(badCursor, "before", "guild_joined_at")).Code);
        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(badCursor, "before", "user_id")).Code);
    }

    [Fact]
    [Parity(Route)]
    [Parity("50035")]
    [Parity("50109")]
    public async Task SendRequest_GuildIdNotASnowflakeNoBodyAndNotAnObject_Return50035Or50109()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var badGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("{}"), $"/guilds/{"abc"}/members-search", cancellationToken: Ct)
        );
        var noBody = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, $"/guilds/{guild.Id}/members-search", cancellationToken: Ct)
        );
        var array = await Assert.ThrowsAsync<RestException>(() => SendRawAsync(rest, guild.Id, "[]"));

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(badGuild, "guild_id")).Code);
        AssertError(noBody, HttpStatusCode.BadRequest, 50109);
        AssertError(array, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(
            "MODEL_TYPE_CONVERT",
            discord
                .Recorded.Requests[^1]
                .ResponseBody!.Value.GetProperty("errors")
                .GetProperty("_errors")[0]
                .GetProperty("code")
                .GetString()
        );
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_UsernamesQuery_AlsoMatchesTheDisplayName()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var zed = discord.State.CreateUser(new CreateUserInput("zed", GlobalName: "Alpha")).Id;
        discord.State.AddMember(StateCaller.Fixture, new AddMemberInput(guild.Id, zed, null, []));
        guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties { OrQuery = [new UsernamesGuildUsersSearchQuery(["alp"])] }
            )
        );

        Assert.Equal([zed], infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_UnusualDmActivityAndQuarantinedUsername_MatchNobody()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var until = VirtualTimeProvider.DefaultNow.AddDays(-1);

        var dm = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    AndQuery = [new SafetySignalsGuildUsersSearchQuery { UnusualDMActivityUntil = until }],
                }
            )
        );
        var quarantined = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    OrQuery = [new SafetySignalsGuildUsersSearchQuery { AutoModerationQuarantinedUsername = true }],
                }
            )
        );

        Assert.Empty(dm);
        Assert.Empty(quarantined);
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_NoUnusualAccountActivityRequested_MatchesEveryone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    AndQuery = [new SafetySignalsGuildUsersSearchQuery { UnusualAccountActivity = false }],
                }
            )
        );

        Assert.Equal([alice, guild.OwnerId, discord.ApplicationId], infos.Select(info => info.User.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_EmptyUserIdListInOrQuery_MatchesNobody()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        guild.Member("alice");
        using var rest = discord.CreateRestClient();

        using var document = await SendRawAsync(rest, guild.Id, """{"or_query":{"user_id":{"or_query":[]}}}""");

        Assert.Equal(0, document.RootElement.GetProperty("members").GetArrayLength());
        Assert.Equal(0, document.RootElement.GetProperty("total_result_count").GetInt32());
    }

    [Fact]
    [Parity(Route)]
    public async Task SearchGuildUsersAsync_TwoQueriesOfTheSameType_OnlyOneSetOfTermsCounts()
    {
        // NetCord writes one `user_id` property per query, so the body has the key twice; System.Text.Json keeps one of them and the fake
        // never merges the two lists. Pinned so a change of behavior is noticed (see the parity row).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        var infos = await CollectAsync(
            rest.SearchGuildUsersAsync(
                guild.Id,
                new GuildUsersSearchPaginationProperties
                {
                    AndQuery = [new UserIdsGuildUsersSearchQuery([alice]), new UserIdsGuildUsersSearchQuery([bob])],
                }
            )
        );

        Assert.Equal([bob], infos.Select(info => info.User.Id)); // the last `user_id` wins
    }

    private static ulong Id(JsonElement entry) =>
        ulong.Parse(entry.GetProperty("member").GetProperty("user").GetProperty("id").GetString()!, CultureInfo.InvariantCulture);
}
