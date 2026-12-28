using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Guilds;

/// <summary>The permission of <c>PATCH /guilds/{guild_id}</c> (M4-REST-05D, ADR 0019), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class GuildSettingsPermissionTests
{
    private const string Modify = "PATCH /guilds/{guild_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task Rename(Fixture f, string name = "renamed") =>
        f.Rest.ModifyGuildAsync(f.Guild.Id, options => options.Name = name, cancellationToken: Ct);

    private static string NameOf(Fixture f) => f.Discord.State.FindGuild(f.Guild.Id)!.Name;

    [Fact]
    [Parity(Modify)]
    [Parity("50013")]
    public async Task ModifyGuild_WithoutManageGuild_Returns50013BeforeTheBodyAndChangesNothing()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ManageChannels);

        await Missing(() => Rename(f));
        await Missing(() => Rename(f, "")); // H1: before the body on the guild itself

        Assert.Equal("Test", NameOf(f));
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuild_WithManageGuild_Succeeds()
    {
        await using var f = Plain(Permissions.ManageGuild);

        await Rename(f);

        Assert.Equal("renamed", NameOf(f));
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuild_BotInTimeout_Returns50013()
    {
        await using var f = Plain(Permissions.ManageGuild);
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => Rename(f)); // H8
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuild_BotOwnerOfTheGuild_NeedsNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0);
        guild.SetRolePermissions(guild.Id, 0);
        using var rest = discord.CreateRestClient();

        var updated = await rest.ModifyGuildAsync(guild.Id, options => options.Name = "renamed", cancellationToken: Ct);

        Assert.Equal("renamed", updated.Name);
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyGuild_RefusedPermission_DoesNotConsumeAnInterceptRule()
    {
        await using var f = Plain(0);
        using var rule = f.Discord.Rest.Intercept(Modify, RestEffect.Error(HttpStatusCode.InternalServerError));

        await Missing(() => Rename(f));
        f.Grant(Permissions.ManageGuild);

        var injected = await Assert.ThrowsAsync<RestException>(() => Rename(f));
        Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
    }
}
