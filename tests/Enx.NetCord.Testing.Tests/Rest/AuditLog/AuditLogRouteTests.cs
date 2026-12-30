using System.Net;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary><c>GET /guilds/{guild_id}/audit-logs</c> (M4-REST-08A, ADR 0023) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class AuditLogRouteTests
{
    private const string Route = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Route)]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task GetGuildAuditLogAsync_KickBanAndUnban_ReturnsTheirEntriesNewestFirstSignedByTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();

        await rest.KickGuildUserAsync(guild.Id, alice, Reason("flood"), Ct);
        await rest.BanGuildUserAsync(guild.Id, bob, properties: Reason("spam & ads é"), cancellationToken: Ct);
        await rest.UnbanGuildUserAsync(guild.Id, bob, cancellationToken: Ct);
        var entries = await ReadAsync(rest, guild.Id);

        Assert.Equal(
            [
                (AuditLogEvent.GuildUserBanRemove, bob, (string?)null),
                (AuditLogEvent.GuildUserBanAdd, bob, "spam & ads é"),
                (AuditLogEvent.GuildUserKick, alice, "flood"),
            ],
            entries.Select(e => (e.ActionType, e.TargetId!.Value, e.Reason))
        );
        Assert.All(entries, e => Assert.Equal((discord.ApplicationId, guild.Id), (e.UserId!.Value, e.GuildId)));
        Assert.True(entries[0].Id > entries[1].Id && entries[1].Id > entries[2].Id);
        Assert.All(entries, e => Assert.Empty(e.Changes));
        Assert.All(entries, e => Assert.Null(e.Options));

        // The author and every user a target names, each once: NetCord looks the author up there.
        var data = entries[0].Data;
        Assert.Equal(new[] { discord.ApplicationId, alice, bob }.Order(), data.Users.Keys.Order());
        Assert.Equal(discord.ApplicationId, entries[0].User!.Id);
        Assert.Empty(data.Webhooks);
        Assert.Empty(data.Threads);
        Assert.Empty(data.Integrations);
        Assert.Empty(data.ApplicationCommands);
        Assert.Empty(data.AutoModerationRules);
        Assert.Empty(data.GuildScheduledEvents);
    }

    [Fact]
    [Parity(Route)]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BulkBanGuildUsersAsync_SomeAlreadyBanned_WritesOneEntryForEachBannedUserInRequestOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = discord.Seed.User("carol");
        using var rest = discord.CreateRestClient();
        guild.Ban(bob);

        await rest.BanGuildUsersAsync(
            guild.Id,
            [carol, bob, alice, discord.ApplicationId],
            properties: Reason("raid"),
            cancellationToken: Ct
        );
        var entries = await ReadAsync(rest, guild.Id);

        Assert.Equal(
            [(alice, AuditLogEvent.GuildUserBanAdd, "raid"), (carol, AuditLogEvent.GuildUserBanAdd, "raid")],
            entries.Select(e => (e.TargetId!.Value, e.ActionType, e.Reason!))
        );
    }

    [Fact]
    [Parity(Route)]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_AlreadyBanned_WritesNoSecondEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        await rest.BanGuildUserAsync(guild.Id, alice, properties: Reason("first"), cancellationToken: Ct);
        await rest.BanGuildUserAsync(guild.Id, alice, properties: Reason("second"), cancellationToken: Ct);

        Assert.Equal("first", Assert.Single(await ReadAsync(rest, guild.Id)).Reason);
        Assert.Equal("second", (await rest.GetGuildBanAsync(guild.Id, alice, cancellationToken: Ct)).Reason);
    }

    [Fact]
    [Parity(Route)]
    [Parity("DELETE /guilds/{guild_id}/members/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task RefusedCalls_UnknownTargets_WriteNoEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var stranger = discord.Seed.User("stranger");
        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () => rest.KickGuildUserAsync(guild.Id, stranger, cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10026, () => rest.UnbanGuildUserAsync(guild.Id, stranger, cancellationToken: Ct));

        Assert.Empty(await ReadAsync(rest, guild.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_UserAndActionFilters_AreCombined()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        guild.Ban(alice, moderatorId: moderator);
        await rest.KickGuildUserAsync(guild.Id, bob, cancellationToken: Ct);
        await rest.UnbanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);

        var byBot = await ReadAsync(rest, guild.Id, new() { UserId = discord.ApplicationId });
        var bans = await ReadAsync(rest, guild.Id, new() { ActionType = AuditLogEvent.GuildUserBanAdd });
        var both = await ReadAsync(rest, guild.Id, new() { UserId = moderator, ActionType = AuditLogEvent.GuildUserKick });
        var neverWritten = await ReadAsync(rest, guild.Id, new() { ActionType = AuditLogEvent.ChannelCreate });

        Assert.Equal([AuditLogEvent.GuildUserBanRemove, AuditLogEvent.GuildUserKick], byBot.Select(e => e.ActionType));
        Assert.Equal(moderator, Assert.Single(bans).UserId);
        Assert.Empty(both);
        Assert.Empty(neverWritten);
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_TargetIdFilter_KeepsTheEntriesAboutIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        await rest.BanGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        await rest.KickGuildUserAsync(guild.Id, bob, cancellationToken: Ct);

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/audit-logs", $"?target_id={alice}", cancellationToken: Ct),
            Ct
        );

        var entry = Assert.Single(json.RootElement.GetProperty("audit_log_entries").EnumerateArray());
        Assert.Equal(Raw(alice), entry.GetProperty("target_id").GetString());
        Assert.False(entry.TryGetProperty("reason", out _));
        Assert.Equal(
            new[] { discord.ApplicationId, alice }.Order().Select(Raw),
            json.RootElement.GetProperty("users").EnumerateArray().Select(u => u.GetProperty("id").GetString()!)
        );
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_SmallPages_WalksBackwardsAndForwards()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        ulong[] members = [.. Enumerable.Range(0, 5).Select(i => guild.Member($"member{i}"))];
        using var rest = discord.CreateRestClient();
        foreach (var member in members)
        {
            await rest.KickGuildUserAsync(guild.Id, member, cancellationToken: Ct);
        }

        var backwards = await ReadAsync(rest, guild.Id, new() { BatchSize = 2 });
        var forwards = await ReadAsync(rest, guild.Id, new() { BatchSize = 2, Direction = PaginationDirection.After });

        Assert.Equal(members.Reverse(), backwards.Select(e => e.TargetId!.Value));
        Assert.Equal(members, forwards.Select(e => e.TargetId!.Value));
    }

    [Fact]
    [Parity(Route)]
    public async Task SendRequest_BeforeAfterAndLimit_PageTheEntries()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        for (var i = 0; i < 4; i++)
        {
            await rest.KickGuildUserAsync(guild.Id, guild.Member($"member{i}"), cancellationToken: Ct);
        }

        ulong[] ids = [.. (await ReadAsync(rest, guild.Id)).Select(e => e.Id).Order()];

        // Both cursors: before wins and after is ignored.
        Assert.Equal([ids[2], ids[1]], await PageAsync($"?before={ids[3]}&after={ids[2]}&limit=2"));
        // after alone: the oldest of the newer entries, in ascending order.
        Assert.Equal([ids[1], ids[2]], await PageAsync($"?after={ids[0]}&limit=2"));
        Assert.Equal([ids[3]], await PageAsync("?limit=1"));

        async Task<ulong[]> PageAsync(string query)
        {
            using var json = await ReadJsonAsync(
                rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/audit-logs", query, cancellationToken: Ct),
                Ct
            );
            return
            [
                .. json
                    .RootElement.GetProperty("audit_log_entries")
                    .EnumerateArray()
                    .Select(e => ulong.Parse(e.GetProperty("id").GetString()!, System.Globalization.CultureInfo.InvariantCulture)),
            ];
        }
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_MoreThanFiftyEntries_ReturnsFiftyWithoutALimit()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderator = guild.Member("moderator");
        for (var i = 0; i < 51; i++)
        {
            guild.RemoveMember(guild.Member($"member{i}"), moderator);
        }

        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/audit-logs", cancellationToken: Ct),
            Ct
        );

        Assert.Equal(50, json.RootElement.GetProperty("audit_log_entries").GetArrayLength());
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_EntriesOlderThan45Days_AreLeftOut()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new() { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var rest = discord.CreateRestClient();
        await rest.KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        clock.Advance(TimeSpan.FromDays(1));
        await rest.KickGuildUserAsync(guild.Id, bob, cancellationToken: Ct);

        clock.Advance(TimeSpan.FromDays(44));
        Assert.Equal([bob, alice], (await ReadAsync(rest, guild.Id)).Select(e => e.TargetId!.Value));

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(bob, Assert.Single(await ReadAsync(rest, guild.Id)).TargetId);
    }

    [Theory]
    [InlineData("?limit=0", "limit", "NUMBER_TYPE_MIN")]
    [InlineData("?limit=101", "limit", "NUMBER_TYPE_MAX")]
    [InlineData("?action_type=2", "action_type", "BASE_TYPE_CHOICES")]
    [InlineData("?action_type=ban", "action_type", "NUMBER_TYPE_COERCE")]
    [InlineData("?user_id=me", "user_id", "NUMBER_TYPE_COERCE")]
    [InlineData("?target_id=-1", "target_id", "NUMBER_TYPE_COERCE")]
    [InlineData("?before=x", "before", "NUMBER_TYPE_COERCE")]
    [InlineData("?after=x", "after", "NUMBER_TYPE_COERCE")]
    [Parity(Route)]
    [Parity("50035")]
    public async Task SendRequest_InvalidQuery_Returns50035(string query, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{guild.Id}/audit-logs", query, cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
    }

    [Fact]
    [Parity(Route)]
    [Parity("50013")]
    public async Task GetGuildAuditLogAsync_WithoutViewAuditLog_Returns50013()
    {
        await using var fixture = Plain(everyone: 0);

        await Missing(() => ReadAsync(fixture.Rest, fixture.Guild.Id));

        fixture.Grant(Permissions.ViewAuditLog);
        Assert.Empty(await ReadAsync(fixture.Rest, fixture.Guild.Id));
    }

    [Fact]
    [Parity(Route)]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GetGuildAuditLogAsync_UnknownGuildOrWithoutTheBot_Returns10004Or50001()
    {
        await using var discord = FakeDiscord.Create();
        var foreign = discord.Seed.Guild("Foreign", withBot: false);
        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10004, () => ReadAsync(rest, 424242));
        await NoAccess(() => ReadAsync(rest, foreign.Id));
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_WrongToken_Returns401()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = new RestClient(new BotToken("MQ.wrong.token"), discord.CreateRestClientConfiguration());

        var exception = await Assert.ThrowsAsync<RestException>(() => ReadAsync(rest, guild.Id));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    [Fact]
    [Parity(Route)]
    public async Task GetGuildAuditLogAsync_BotWhoLeftAndCameBack_KeepsTheEntries()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        await rest.KickGuildUserAsync(guild.Id, alice, cancellationToken: Ct);
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        guild.Member(discord.ApplicationId);
        guild.SetRolePermissions(guild.Id, Permissions.ViewAuditLog); // the bot's managed role went with its departure

        var entry = Assert.Single(await ReadAsync(rest, guild.Id));

        Assert.Equal(alice, entry.TargetId);
    }

    private static RestRequestProperties Reason(string reason) => new() { AuditLogReason = reason };

    private static Task<List<RestAuditLogEntry>> ReadAsync(
        RestClient rest,
        ulong guildId,
        GuildAuditLogPaginationProperties? page = null
    ) => rest.GetGuildAuditLogAsync(guildId, page).ToListAsync(Ct).AsTask();
}
