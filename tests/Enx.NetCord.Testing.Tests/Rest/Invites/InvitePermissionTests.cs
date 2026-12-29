using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Invites;

/// <summary>The permissions of the invite routes of the bot (M4-REST-03C, ADR 0019), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class InvitePermissionTests
{
    private const string ListChannel = "GET /channels/{channel_id}/invites";
    private const string Create = "POST /channels/{channel_id}/invites";
    private const string ListGuild = "GET /guilds/{guild_id}/invites";
    private const string Get = "GET /invites/{code}";
    private const string Delete = "DELETE /invites/{code}";

    private const Permissions Inviter = Permissions.ViewChannel | Permissions.CreateInstantInvite;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<RestInvite> CreateInvite(Fixture f, ulong channelId, InviteProperties? properties = null) =>
        f.Rest.CreateGuildChannelInviteAsync(channelId, properties, cancellationToken: Ct);

    // An invite of another user, created without the permissions of the bot.
    private static string Invite(Fixture f, ulong channelId) =>
        f
            .Discord.State.CreateChannelInvite(StateCaller.Fixture, new CreateInviteInput(channelId, f.Discord.ApplicationId, Unique: true))
            .ValueOrThrow()
            .Invite.Code;

    private static int CountInvites(Fixture f) => f.Discord.State.ListGuildInvites(StateCaller.Fixture, f.Guild.Id).ValueOrThrow().Length;

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_WithoutCreateInstantInvite_Returns50013BeforeTheBodyAndTheTypeAndWritesNothing()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ManageChannels | Permissions.ManageGuild);
        var category = f.Guild.Category("category");

        await Missing(() => CreateInvite(f, f.General.Id));
        await Missing(() => CreateInvite(f, f.General.Id, new InviteProperties { MaxUses = 1000 })); // H1
        await Missing(() => CreateInvite(f, category.Id)); // before the type of the channel
        Assert.Equal(0, CountInvites(f));

        f.Grant(Inviter);
        await CreateInvite(f, f.General.Id);
        Assert.Equal(1, CountInvites(f));
    }

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_ChannelOverwrite_DecidesWhereTheBotMayInvite()
    {
        await using var f = Plain(Inviter);
        var closed = f.Guild.TextChannel("closed");
        closed.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.CreateInstantInvite);

        await Missing(() => CreateInvite(f, closed.Id));
        await CreateInvite(f, f.General.Id);

        f.Grant(Permissions.ViewChannel);
        closed.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.CreateInstantInvite);
        await Missing(() => CreateInvite(f, f.General.Id));
        await CreateInvite(f, closed.Id);
    }

    [Fact]
    [Parity(ListChannel)]
    [Parity("50013")]
    public async Task ListChannel_WithoutManageChannelsInTheChannel_Returns50013()
    {
        await using var f = Plain(Inviter | Permissions.ManageGuild);
        var managed = f.Guild.TextChannel("managed");
        managed.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageChannels);
        Invite(f, f.General.Id);
        var mine = Invite(f, managed.Id);

        await Missing(() => f.Rest.GetGuildChannelInvitesAsync(f.General.Id, cancellationToken: Ct));
        var listed = await f.Rest.GetGuildChannelInvitesAsync(managed.Id, cancellationToken: Ct);

        var invite = Assert.Single(listed);
        Assert.Equal((mine, 0), (invite.Code, invite.Uses));
    }

    [Theory]
    [InlineData(Permissions.ManageGuild, true)]
    [InlineData(Permissions.ViewAuditLog, false)]
    [InlineData(Permissions.ManageGuild | Permissions.ViewAuditLog, true)]
    [Parity(ListGuild)]
    public async Task ListGuild_WithEitherPermission_ShowsTheMetadataWithManageGuildOnly(Permissions granted, bool metadata)
    {
        await using var f = Plain(Permissions.ViewChannel | granted);
        var code = Invite(f, f.General.Id);

        var invite = Assert.Single(await f.Rest.GetGuildInvitesAsync(f.Guild.Id, cancellationToken: Ct));

        Assert.Equal((code, f.General.Id), (invite.Code, invite.Channel!.Id));
        Assert.Equal(
            (metadata, metadata, metadata, metadata, metadata),
            (
                invite.Uses is not null,
                invite.MaxUses is not null,
                invite.MaxAge is not null,
                invite.Temporary is not null,
                invite.CreatedAt is not null
            )
        );
        Assert.NotNull(invite.ExpiresAt);
    }

    [Fact]
    [Parity(ListGuild)]
    [Parity("50013")]
    public async Task ListGuild_WithoutManageGuildNorViewAuditLog_Returns50013()
    {
        await using var f = Plain(Inviter | Permissions.ManageChannels);
        // A permission of a channel does not open the list of the guild.
        f.General.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageGuild | Permissions.ViewAuditLog);

        await Missing(() => f.Rest.GetGuildInvitesAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Theory]
    [InlineData(Permissions.ManageGuild)]
    [InlineData(Permissions.ViewAuditLog)]
    [Parity(ListGuild)]
    public async Task ListGuild_InviteOfAChannelTheBotDoesNotView_IsListed(Permissions granted)
    {
        await using var f = Plain(Permissions.ViewChannel | granted);
        var hidden = f.Guild.TextChannel("hidden");
        hidden.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        var code = Invite(f, hidden.Id);

        var invite = Assert.Single(await f.Rest.GetGuildInvitesAsync(f.Guild.Id, cancellationToken: Ct));

        // Hypothesis (UR-216): the list of the guild does not depend on what the bot views.
        Assert.Equal((code, hidden.Id), (invite.Code, invite.Channel!.Id));
    }

    [Fact]
    [Parity(Get)]
    public async Task Get_BotWithoutAnyPermission_ReadsTheInvite()
    {
        await using var f = Plain(default);
        var code = Invite(f, f.General.Id);

        var invite = await f.Rest.GetInviteAsync(code, cancellationToken: Ct);

        Assert.Equal((code, null), (invite.Code, invite.Uses));
    }

    [Fact]
    [Parity(Delete)]
    [Parity("50013")]
    [Parity("10006")]
    public async Task Delete_WithoutPermission_Returns50013AfterTheUnknownCodeAndDeletesNothing()
    {
        await using var f = Plain(Inviter | Permissions.ViewAuditLog);
        var code = Invite(f, f.General.Id);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10006, () => f.Rest.DeleteInviteAsync("unknown", cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteInviteAsync(code, cancellationToken: Ct));

        Assert.NotNull(f.Discord.State.FindInvite(code));
    }

    [Fact]
    [Parity(Delete)]
    [Parity("50013")]
    public async Task Delete_ManageChannelsInOneChannel_DeletesItsInvitesOnly()
    {
        await using var f = Plain(Inviter);
        var managed = f.Guild.TextChannel("managed");
        managed.SetPermissionOverwrite(f.Discord.ApplicationId, allow: Permissions.ManageChannels);
        var elsewhere = Invite(f, f.General.Id);
        var mine = Invite(f, managed.Id);

        await Missing(() => f.Rest.DeleteInviteAsync(elsewhere, cancellationToken: Ct));
        await f.Rest.DeleteInviteAsync(mine, cancellationToken: Ct);

        Assert.NotNull(f.Discord.State.FindInvite(elsewhere));
        Assert.Null(f.Discord.State.FindInvite(mine));
    }

    [Fact]
    [Parity(Delete)]
    public async Task Delete_ManageGuild_DeletesTheInviteOfAChannelTheBotDoesNotView()
    {
        await using var f = Plain(Inviter | Permissions.ManageGuild);
        var hidden = f.Guild.TextChannel("hidden");
        hidden.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        var code = Invite(f, hidden.Id);

        var deleted = await f.Rest.DeleteInviteAsync(code, cancellationToken: Ct);

        Assert.Equal(code, deleted.Code);
        Assert.Null(f.Discord.State.FindInvite(code));
    }

    [Fact]
    [Parity(Delete)]
    [Parity("50013")]
    public async Task Delete_ManageChannelsInAChannelTheBotDoesNotView_Returns50013()
    {
        await using var f = Plain(Inviter | Permissions.ManageChannels);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        var code = Invite(f, f.General.Id);

        // Hypothesis (UR-216): without VIEW_CHANNEL no permission applies in the channel, and the route has no scope to answer 50001.
        await Missing(() => f.Rest.DeleteInviteAsync(code, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_RoleIds_NeedManageRolesInTheGuildAndRolesBelowTheBot()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: Permissions.CreateInstantInvite);
        var general = guild.TextChannel("general");
        var below = guild.Role("below");
        var above = guild.Role("above", options: new() { AboveBot = true });
        using var rest = discord.CreateRestClient();
        Task<RestInvite> With(params ulong[] roles) =>
            rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { RoleIds = roles, Unique = true }, cancellationToken: Ct);

        await Missing(() => With(below));
        // MANAGE_ROLES of a channel does not give the roles of the guild (hypothesis, UR-216).
        general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.ManageRoles);
        await Missing(() => With(below));
        await With(); // no role to give

        guild.SetRolePermissions(guild.BotRoleId!.Value, Permissions.CreateInstantInvite | Permissions.ManageRoles);
        await Missing(() => With(above));
        await Missing(() => With(below, above));
        await Missing(() => With(guild.BotRoleId.Value)); // not below itself
        await With(below);
        await With(guild.Id, 424242); // @everyone and an unknown ID are ignored

        Assert.Equal(3, discord.State.ListGuildInvites(StateCaller.Fixture, guild.Id).ValueOrThrow().Length);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_AdministratorBot_ObeysTheHierarchyOfRoleIds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var above = guild.Role("above", options: new() { AboveBot = true });
        using var rest = discord.CreateRestClient();

        await Missing(() =>
            rest.CreateGuildChannelInviteAsync(general.Id, new InviteProperties { RoleIds = [above] }, cancellationToken: Ct)
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity(ListChannel)]
    [Parity(Create)]
    [Parity(ListGuild)]
    [Parity(Delete)]
    public async Task InviteRoutes_OwnerOrAdministrator_IgnoreRolesAndOverwrites(bool owner)
    {
        await using var discord = FakeDiscord.Create();
        var guild = owner ? discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0) : discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, default);
        general.SetPermissionOverwrite(
            discord.ApplicationId,
            deny: Permissions.ViewChannel | Permissions.CreateInstantInvite | Permissions.ManageChannels
        );
        using var rest = discord.CreateRestClient();

        var invite = await rest.CreateGuildChannelInviteAsync(general.Id, cancellationToken: Ct);
        Assert.Single(await rest.GetGuildChannelInvitesAsync(general.Id, cancellationToken: Ct));
        var listed = Assert.Single(await rest.GetGuildInvitesAsync(guild.Id, cancellationToken: Ct));
        await rest.DeleteInviteAsync(invite.Code, cancellationToken: Ct);

        Assert.Equal(0, listed.Uses);
    }

    [Fact]
    [Parity(Create)]
    [Parity(ListChannel)]
    [Parity(ListGuild)]
    public async Task Intercept_RequestRefusedByThePermissionOfTheScope_LeavesTheRuleArmed()
    {
        await using var f = Plain(Permissions.ViewChannel);
        using var create = f.Discord.Rest.Intercept(Create, RestEffect.Error(HttpStatusCode.InternalServerError));
        using var list = f.Discord.Rest.Intercept(ListChannel, RestEffect.Error(HttpStatusCode.InternalServerError));
        using var guild = f.Discord.Rest.Intercept(ListGuild, RestEffect.Error(HttpStatusCode.InternalServerError));

        await Missing(() => CreateInvite(f, f.General.Id));
        await Missing(() => f.Rest.GetGuildChannelInvitesAsync(f.General.Id, cancellationToken: Ct));
        await Missing(() => f.Rest.GetGuildInvitesAsync(f.Guild.Id, cancellationToken: Ct));
        f.Grant(Inviter | Permissions.ManageChannels | Permissions.ManageGuild);

        Func<Task>[] calls =
        [
            () => CreateInvite(f, f.General.Id),
            () => f.Rest.GetGuildChannelInvitesAsync(f.General.Id, cancellationToken: Ct),
            () => f.Rest.GetGuildInvitesAsync(f.Guild.Id, cancellationToken: Ct),
        ];
        foreach (var call in calls)
        {
            var injected = await Assert.ThrowsAsync<RestException>(call);
            Assert.Equal(HttpStatusCode.InternalServerError, injected.StatusCode);
        }
    }

    [Fact]
    [Parity(Create)]
    [Parity("50013")]
    public async Task Create_PermissionRemovedAfterTheScope_TheHandlerRefusesAndCreatesNothing()
    {
        var clock = new FakeTimeProvider(RestTestHarness.Start);
        var armed = new TimerProbe(clock);
        await using var f = Plain(Inviter, new FakeDiscordOptions { TimeProvider = armed });
        using var rule = f.Discord.Rest.Intercept(Create, RestEffect.Delay(TimeSpan.FromSeconds(1)));

        var pending = Missing(() => CreateInvite(f, f.General.Id));
        await armed.Armed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        f.Grant(Permissions.ViewChannel);
        clock.Advance(TimeSpan.FromSeconds(1));
        await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        Assert.Empty(f.Discord.State.ListGuildInvites(StateCaller.Fixture, f.Guild.Id).ValueOrThrow());
    }
}
