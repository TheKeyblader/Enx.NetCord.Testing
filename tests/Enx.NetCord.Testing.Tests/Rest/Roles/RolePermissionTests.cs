using System.Net;
using System.Text;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Ranks;

namespace Enx.NetCord.Testing.Tests.Rest.Roles;

/// <summary>
/// <c>MANAGE_ROLES</c>, the role hierarchy and "only grant what you have" on the role routes (M4-REST-05B, ADR 0019, § 4) through the real
/// NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class RolePermissionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static int PositionOf(Ranks r, ulong roleId) => r.Discord.State.FindRole(roleId)!.Position;

    private static Task Move(Ranks r, params (ulong Role, int Position)[] entries) =>
        r.Rest.ModifyGuildRolePositionsAsync(
            r.Guild.Id,
            entries.Select(entry => new RolePositionProperties(entry.Role) { Position = entry.Position }),
            cancellationToken: Ct
        );

    private static Task Edit(Ranks r, ulong roleId, Action<RoleOptions> change) =>
        r.Rest.ModifyGuildRoleAsync(r.Guild.Id, roleId, change, cancellationToken: Ct);

    private static Task Delete(Ranks r, ulong roleId) => r.Rest.DeleteGuildRoleAsync(r.Guild.Id, roleId, cancellationToken: Ct);

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50013")]
    public async Task RoleRoutes_WithoutManageRoles_Return50013BeforeTheRoleAndChangeNothing()
    {
        await using var r = Ranks.Create(Permissions.ManageGuild | Permissions.BanUsers);

        await Missing(() => r.Rest.CreateGuildRoleAsync(r.Guild.Id, new RoleProperties(), cancellationToken: Ct));
        foreach (var roleId in (ulong[])[r.Low, 1]) // the permission precedes the existence of the role
        {
            await Missing(() => Edit(r, roleId, o => o.Name = "renamed"));
            await Missing(() => Delete(r, roleId));
        }

        await Missing(() => Move(r, (r.Low, 1))); // 403, unlike the hierarchy of this route

        Assert.Equal("Low", r.Discord.State.FindRole(r.Low)!.Name);
        Assert.Equal(4, r.Discord.State.ListGuildRoles(StateCaller.Fixture, r.Guild.Id).Value.Length);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task RoleRoutes_WithManageRolesOnARoleBelowTheBot_Succeed()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);

        var created = await r.Rest.CreateGuildRoleAsync(
            r.Guild.Id,
            new RoleProperties { Permissions = Permissions.ViewChannel },
            cancellationToken: Ct
        );
        await Edit(r, r.Low, o => o.Name = "renamed");
        await Move(r, (r.Low, 1), (created.Id, 1));
        await Delete(r, r.Low);

        Assert.Null(r.Discord.State.FindRole(r.Low));
        Assert.Equal(1, PositionOf(r, created.Id));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_InvalidBodyWithoutManageRoles_Returns50035BeforeThePermission()
    {
        await using var r = Ranks.Create(Permissions.ManageGuild);

        // Under a sub-resource of a guild the body is judged before the permission (ADR 0019, hypothesis H1, UR-192).
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50035, async () =>
        {
            await using var response = await r.Rest.SendRequestAsync(
                HttpMethod.Post,
                new StringContent("""{"color":-1}""", Encoding.UTF8, "application/json"),
                $"/guilds/{r.Guild.Id}/roles",
                cancellationToken: Ct
            );
        });
    }

    [Theory]
    [InlineData("own")]
    [InlineData("higher")]
    [InlineData("everyone, for a bot with no role")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyOrDeleteGuildRoleAsync_RoleNotBelowTheBot_Returns50013(string which)
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);
        if (which.StartsWith("everyone", StringComparison.Ordinal))
        {
            r.Guild.SetRolePermissions(r.Guild.Id, Permissions.ViewChannel | Permissions.ManageRoles);
            r.Guild.SetMemberRoles(r.Bot, []);
        }

        var target = which switch
        {
            "own" => r.Own,
            "higher" => r.High,
            _ => r.Guild.Id,
        };

        await Missing(() => Edit(r, target, o => o.Name = "renamed"));
        await Missing(() => Delete(r, target));

        Assert.NotEqual("renamed", r.Discord.State.FindRole(target)!.Name);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_UnknownRoleWithThePermission_Returns10011()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10011, () => Edit(r, 1, o => o.Name = "renamed"));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyOrDeleteGuildRoleAsync_AdministratorBelowAnAboveBotRole_Returns50013()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var admins = guild.Role("Admins", options: new() { AboveBot = true });
        using var rest = discord.CreateRestClient();

        await Missing(() => rest.ModifyGuildRoleAsync(guild.Id, admins, o => o.Name = "renamed", cancellationToken: Ct));
        await Missing(() => rest.DeleteGuildRoleAsync(guild.Id, admins, cancellationToken: Ct));
        // The administrator's own managed role is not below itself either.
        await Missing(() => rest.ModifyGuildRoleAsync(guild.Id, guild.BotRoleId!.Value, o => o.Name = "x", cancellationToken: Ct));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_RoleAtTheBotsPosition_IsRankedByID()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);
        var younger = r.Guild.Role("Younger");
        var position = PositionOf(r, r.Own);
        r.Discord.State.UpdateRolePositions(
            StateCaller.Fixture,
            r.Guild.Id,
            [new RolePlacement(r.Low, position), new RolePlacement(younger, position)]
        );

        await Missing(() => Delete(r, r.Low)); // created before the bot's role: higher at the same position
        await Delete(r, younger); // created after it: lower

        Assert.Null(r.Discord.State.FindRole(younger));
    }

    [Theory]
    [InlineData("the role")]
    [InlineData("its arrival")]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_RoleOrArrivalNotBelowTheBot_Returns400With50013AndWritesNothing(string what)
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);
        var moved = what == "the role" ? r.High : r.Low;
        var arrival = what == "the role" ? 1 : PositionOf(r, r.High);

        // The valid entry that comes first is not written either.
        var exception = await Assert.ThrowsAsync<RestException>(() => Move(r, (r.Low, 0), (moved, arrival)));

        // Observed for a bot whose role is too low (UR-024); the arrival position alone is a hypothesis (UR-201).
        Assert.Equal((HttpStatusCode.BadRequest, 50013), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal((1, 3), (PositionOf(r, r.Low), PositionOf(r, r.High)));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_JudgesEntryByEntry()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);

        // Observed (UR-024, 4): a role out of reach named before an unknown ID answers 50013; the other order is a hypothesis.
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50013, () => Move(r, (r.High, 2), (1, 1)));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10011, () => Move(r, (1, 1), (r.High, 2)));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_EveryoneEntryForABotWithNoRole_IsIgnored()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles);
        r.Guild.SetRolePermissions(r.Guild.Id, Permissions.ManageRoles);
        r.Guild.SetMemberRoles(r.Bot, []);

        await Move(r, (r.Guild.Id, 5)); // ignored before any check (observed, UR-024)

        Assert.Equal(0, PositionOf(r, r.Guild.Id));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task CreateOrModifyGuildRoleAsync_GrantingAPermissionTheBotLacks_Returns50013AndChangesNothing()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles | Permissions.KickUsers);

        await Missing(() =>
            r.Rest.CreateGuildRoleAsync(r.Guild.Id, new RoleProperties { Permissions = Permissions.BanUsers }, cancellationToken: Ct)
        );
        await Missing(() => Edit(r, r.Low, o => o.Permissions = Permissions.KickUsers | Permissions.BanUsers));

        Assert.Equal(0UL, r.Discord.State.FindRole(r.Low)!.Permissions);
        Assert.Equal(4, r.Discord.State.ListGuildRoles(StateCaller.Fixture, r.Guild.Id).Value.Length);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_KeepingOrRemovingAPermissionTheBotLacks_Succeeds()
    {
        await using var r = Ranks.Create(Permissions.ManageRoles | Permissions.KickUsers);
        r.Guild.SetRolePermissions(r.Low, Permissions.BanUsers | Permissions.ManageGuild);

        await Edit(r, r.Low, o => o.Permissions = Permissions.BanUsers | Permissions.KickUsers);

        Assert.Equal((ulong)(Permissions.BanUsers | Permissions.KickUsers), r.Discord.State.FindRole(r.Low)!.Permissions);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_Administrator_GrantsAnyPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties { Permissions = Permissions.Administrator | Permissions.BanUsers },
            cancellationToken: Ct
        );

        Assert.Equal(Permissions.Administrator | Permissions.BanUsers, role.Permissions);
    }
}
