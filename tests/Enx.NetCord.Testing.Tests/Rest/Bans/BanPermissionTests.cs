using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Ranks;

namespace Enx.NetCord.Testing.Tests.Rest.Bans;

/// <summary>
/// The permissions and the role hierarchy of the ban routes (M4-REST-05B, ADR 0019, §§ 2 and 4) through the real NetCord
/// <see cref="RestClient"/>.
/// </summary>
public sealed class BanPermissionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task Ban(Ranks r, ulong userId) => r.Rest.BanGuildUserAsync(r.Guild.Id, userId, cancellationToken: Ct);

    private static Task Unban(Ranks r, ulong userId) => r.Rest.UnbanGuildUserAsync(r.Guild.Id, userId, cancellationToken: Ct);

    private static Task Read(Ranks r, ulong userId) => r.Rest.GetGuildBanAsync(r.Guild.Id, userId, cancellationToken: Ct);

    private static async Task List(Ranks r) => await r.Rest.GetGuildBansAsync(r.Guild.Id).ToListAsync(Ct);

    [Theory]
    [InlineData(Permissions.BanUsers)]
    [InlineData(Permissions.ViewAuditLog)]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    public async Task ReadBans_WithEitherPermission_Succeeds(Permissions held)
    {
        await using var r = Ranks.Create(held);
        var alice = r.Member("alice");
        r.Guild.Ban(alice);

        await List(r);
        await Read(r, alice);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/bans")]
    [Parity("GET /guilds/{guild_id}/bans/{user_id}")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    [Parity("50013")]
    public async Task BanRoutes_WithoutTheirPermission_Return50013BeforeTheUser()
    {
        await using var r = Ranks.Create(Permissions.ManageGuild | Permissions.KickUsers);

        await Missing(() => List(r));
        await Missing(() => Read(r, 1));
        await Missing(() => Ban(r, 1));
        await Missing(() => Unban(r, 1));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanOrUnban_WithViewAuditLogOnly_Returns50013()
    {
        await using var r = Ranks.Create(Permissions.ViewAuditLog);
        var alice = r.Member("alice");

        await Missing(() => Ban(r, alice));
        r.Guild.Ban(alice);
        await Missing(() => Unban(r, alice));
    }

    [Theory]
    [InlineData("higher")]
    [InlineData("equal")]
    [InlineData("owner")]
    [InlineData("bot")]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanGuildUserAsync_MemberNotBelowTheBot_Returns50013AndBansNobody(string who)
    {
        await using var r = Ranks.Create(Permissions.BanUsers);
        var target = r.Target(who);

        await Missing(() => Ban(r, target)); // hypothesis (UR-201)

        Assert.NotNull(r.Discord.State.FindMember(r.Guild.Id, target));
        Assert.Null(r.Discord.State.FindBan(r.Guild.Id, target));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    [Parity("DELETE /guilds/{guild_id}/bans/{user_id}")]
    public async Task BanAndUnban_MemberBelowTheBotOrUserWhoIsNotAMember_Succeed()
    {
        await using var r = Ranks.Create(Permissions.BanUsers);
        var lower = r.Target("lower");
        var stranger = r.Discord.Seed.User("stranger");

        await Ban(r, lower);
        await Ban(r, stranger); // no rank: only the permission is needed
        await Unban(r, stranger);

        Assert.NotNull(r.Discord.State.FindBan(r.Guild.Id, lower));
        Assert.Null(r.Discord.State.FindBan(r.Guild.Id, stranger));
    }

    [Fact]
    [Parity("PUT /guilds/{guild_id}/bans/{user_id}")]
    public async Task SeededBan_OfAMemberAboveTheBot_IsNotJudged()
    {
        await using var r = Ranks.Create(Permissions.ViewAuditLog);
        var boss = r.Target("higher");

        r.Guild.Ban(boss);

        Assert.NotNull(await r.Rest.GetGuildBanAsync(r.Guild.Id, boss, cancellationToken: Ct));
    }

    [Theory]
    [InlineData(Permissions.BanUsers)]
    [InlineData(Permissions.ManageGuild)]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BulkBan_WithoutBothPermissions_Returns50013(Permissions held)
    {
        await using var r = Ranks.Create(held);
        var alice = r.Member("alice");

        await Missing(() => r.Rest.BanGuildUsersAsync(r.Guild.Id, [alice], cancellationToken: Ct));

        Assert.Null(r.Discord.State.FindBan(r.Guild.Id, alice));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BulkBan_MembersOutOfReach_AreFailedUsers()
    {
        await using var r = Ranks.Create(Permissions.BanUsers | Permissions.ManageGuild);
        var lower = r.Target("lower");
        var higher = r.Target("higher");
        var equal = r.Target("equal");

        var result = await r.Rest.BanGuildUsersAsync(r.Guild.Id, [higher, lower, equal, r.Guild.OwnerId, r.Bot], cancellationToken: Ct);

        Assert.Equal([lower], result.BannedUsers); // members out of reach as failed users: a hypothesis (UR-201)
        Assert.Equal([higher, equal, r.Guild.OwnerId, r.Bot], result.FailedUsers);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/bulk-ban")]
    public async Task BulkBan_EveryMemberOutOfReach_Returns500000()
    {
        await using var r = Ranks.Create(Permissions.BanUsers | Permissions.ManageGuild);
        var higher = r.Target("higher");

        await AssertRefusedAsync(HttpStatusCode.InternalServerError, 500000, () =>
            r.Rest.BanGuildUsersAsync(r.Guild.Id, [higher], cancellationToken: Ct)
        );
    }
}
