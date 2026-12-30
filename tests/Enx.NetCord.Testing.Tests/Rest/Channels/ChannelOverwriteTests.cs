using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Channels;

/// <summary>
/// The permission overwrites of a channel as a resource (M4-REST-05C, ADR 0019, § 5): what they are written with, what a channel is born
/// with, how a category passes its list on, what removes one and what is published, through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class ChannelOverwriteTests
{
    private const string Put = "PUT /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Remove = "DELETE /channels/{channel_id}/permissions/{overwrite_id}";
    private const string Patch = "PATCH /channels/{channel_id}";
    private const string Create = "POST /guilds/{guild_id}/channels";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PermissionOverwriteProperties ForRole(ulong roleId, Permissions allow = default, Permissions deny = default) =>
        new(roleId, PermissionOverwriteType.Role) { Allowed = allow, Denied = deny };

    private static (ulong Target, PermissionOverwriteKind Kind, Permissions Allow, Permissions Deny)[] Stored(
        FakeDiscord discord,
        ulong channelId
    ) => [.. discord.State.FindChannel(channelId)!.Overwrites.Select(o => (o.TargetId, o.Kind, (Permissions)o.Allow, (Permissions)o.Deny))];

    private static ulong[] Updated(IEnumerable<StateChange> changes) => [.. changes.Cast<ChannelUpdated>().Select(c => c.Channel.Id)];

    [Fact]
    [Parity(Put)]
    [Parity("GET /channels/{channel_id}")]
    public async Task ModifyGuildChannelPermissionsAsync_RoleAndUser_ReplacesTheEntryOfTheTarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var role = guild.Role("role");
        var stranger = discord.Seed.User("stranger"); // an overwrite may name a user who is not a member
        using var rest = discord.CreateRestClient();

        await rest.ModifyGuildChannelPermissionsAsync(general.Id, ForRole(role, allow: Permissions.SendMessages), cancellationToken: Ct);
        await rest.ModifyGuildChannelPermissionsAsync(
            general.Id,
            new PermissionOverwriteProperties(stranger, PermissionOverwriteType.User) { Denied = Permissions.ViewChannel },
            cancellationToken: Ct
        );
        await rest.ModifyGuildChannelPermissionsAsync(general.Id, ForRole(role, deny: Permissions.AddReactions), cancellationToken: Ct);

        var channel = (TextGuildChannel)await rest.GetChannelAsync(general.Id, cancellationToken: Ct);
        Assert.Equal(2, channel.PermissionOverwrites.Count);
        Assert.Equal(
            (PermissionOverwriteType.Role, default(Permissions), Permissions.AddReactions),
            (channel.PermissionOverwrites[role].Type, channel.PermissionOverwrites[role].Allowed, channel.PermissionOverwrites[role].Denied)
        );
        Assert.Equal(PermissionOverwriteType.User, channel.PermissionOverwrites[stranger].Type);
        Assert.All(discord.Recorded.Requests.Where(r => r.Method == "PUT"), r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
    }

    [Theory]
    [InlineData("""{}""", PermissionOverwriteKind.Role, 0, 0)]
    [InlineData("""{"allow":null,"deny":null}""", PermissionOverwriteKind.Role, 0, 0)]
    [InlineData("""{"type":0,"allow":2048,"deny":"64"}""", PermissionOverwriteKind.Role, 2048, 64)]
    [Parity(Put)]
    public async Task SendRequest_OverwriteOfARole_ReadsBothFormsAndDeducesAMissingType(string body, object kind, long allow, long deny)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        await rest.SendRequestAsync(HttpMethod.Put, Json(body), $"/channels/{general.Id}/permissions/{guild.Id}", cancellationToken: Ct);

        Assert.Equal([(guild.Id, (PermissionOverwriteKind)kind, (Permissions)allow, (Permissions)deny)], Stored(discord, general.Id));
    }

    [Theory]
    [InlineData("""{"type":2}""", "type", "ENUM_TYPE_COERCE")]
    [InlineData("""{"allow":"abc"}""", "allow", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"deny":-1}""", "deny", "NUMBER_TYPE_COERCE")]
    [Parity(Put)]
    [Parity("50035")]
    public async Task SendRequest_InvalidOverwrite_Returns50035OnTheFieldAndWritesNothing(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Put, Json(body), $"/channels/{general.Id}/permissions/{guild.Id}", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Empty(Stored(discord, general.Id));
    }

    [Theory]
    [InlineData("""{"permission_overwrites":[{"type":0}]}""", "0", "id", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"permission_overwrites":[{"id":"x"}]}""", "0", "id", "NUMBER_TYPE_COERCE")]
    [InlineData("""{"permission_overwrites":[{"id":"1","allow":"x"}]}""", "0", "allow", "NUMBER_TYPE_COERCE")]
    [Parity(Patch)]
    [Parity("50035")]
    public async Task SendRequest_InvalidEntryOfAList_Returns50035OnTheEntry(string body, string index, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/channels/{general.Id}", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, "permission_overwrites", index, field)).Code);
    }

    [Theory]
    [InlineData(PermissionOverwriteType.Role, 10011)]
    [InlineData(PermissionOverwriteType.User, 10013)]
    [Parity(Put)]
    [Parity("10011")]
    [Parity("10013")]
    public async Task ModifyGuildChannelPermissionsAsync_UnknownTarget_Returns404(PermissionOverwriteType type, int code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var elsewhere = discord.Seed.Guild("Other").Role("role"); // a role of another guild is not a role of this one
        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.NotFound, code, () =>
            rest.ModifyGuildChannelPermissionsAsync(general.Id, new PermissionOverwriteProperties(elsewhere, type), cancellationToken: Ct)
        );
        Assert.Empty(Stored(discord, general.Id));
    }

    [Fact]
    [Parity(Put)]
    [Parity(Remove)]
    [Parity("10003")]
    [Parity("50001")]
    [Parity("50003")]
    public async Task OverwriteRoutes_UnknownHiddenOrPrivateChannel_AreRefused()
    {
        await using var discord = FakeDiscord.Create();
        var hidden = discord.Seed.Guild("Hidden", withBot: false).TextChannel("general");
        var dm = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();
        Task Set(ulong id) => rest.ModifyGuildChannelPermissionsAsync(id, ForRole(1), cancellationToken: Ct);
        Task Delete(ulong id) => rest.DeleteGuildChannelPermissionAsync(id, 1, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => Set(1));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => Delete(1));
        await NoAccess(() => Set(hidden.Id));
        await NoAccess(() => Delete(hidden.Id));
        var put = await Assert.ThrowsAsync<RestException>(() => Set(dm.Id));
        var delete = await Assert.ThrowsAsync<RestException>(() => Delete(dm.Id));
        Assert.Equal((50003, 50003), (put.Error!.Code, delete.Error!.Code));
    }

    [Fact]
    [Parity(Put)]
    [Parity(Patch)]
    [Parity("30060")]
    public async Task Overwrites_AboveThousand_Returns30060()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        for (var index = 0; index < 1000; index++)
        {
            general.SetPermissionOverwrite(discord.Seed.User($"user{index}"), deny: Permissions.SendMessages);
        }

        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 30060, () =>
            rest.ModifyGuildChannelPermissionsAsync(general.Id, ForRole(guild.Id), cancellationToken: Ct)
        );
        var seeded = Assert.Throws<InvalidOperationException>(() => general.SetPermissionOverwrite(guild.Id));
        Assert.Contains("already has 1000 permission overwrites", seeded.Message, StringComparison.Ordinal);
        // Replacing one of the thousand is not adding one.
        var first = discord.State.FindChannel(general.Id)!.Overwrites.First().TargetId;
        general.SetPermissionOverwrite(first, allow: Permissions.SendMessages);
        Assert.Equal(1000, Stored(discord, general.Id).Length);
    }

    [Fact]
    [Parity(Create)]
    public async Task CreateGuildChannelAsync_InACategory_CopiesItsOverwritesUnlessTheListIsSent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("category");
        category.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        var role = guild.Role("role");
        using var rest = discord.CreateRestClient();
        Task<IGuildChannel> New(params PermissionOverwriteProperties[]? overwrites) =>
            rest.CreateGuildChannelAsync(
                guild.Id,
                new GuildChannelProperties("new", ChannelType.TextGuildChannel)
                {
                    ParentId = category.Id,
                    PermissionOverwrites = overwrites,
                },
                cancellationToken: Ct
            );

        var copy = await New(null);
        var seeded = category.TextChannel("seeded");
        var own = await New(ForRole(role, allow: Permissions.AddReactions));
        var empty = await New();

        var inherited = Stored(discord, category.Id);
        Assert.Equal(inherited, Stored(discord, copy.Id));
        Assert.Equal(inherited, Stored(discord, seeded.Id));
        Assert.Equal([(role, PermissionOverwriteKind.Role, Permissions.AddReactions, default)], Stored(discord, own.Id));
        Assert.Empty(Stored(discord, empty.Id));
        Assert.Equal([guild.Id], copy.PermissionOverwrites.Keys);
    }

    [Fact]
    [Parity(Put)]
    [Parity(Remove)]
    [Parity(Patch)]
    public async Task WritingACategory_PassesTheListOnToTheChildrenThatHadTheSameOne()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("category");
        var synced = category.TextChannel("synced");
        var apart = category.VoiceChannel("apart");
        apart.SetPermissionOverwrite(guild.Id, deny: Permissions.Connect);
        var role = guild.Role("role");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelPermissionsAsync(category.Id, ForRole(role, Permissions.SendMessages), cancellationToken: Ct);
        Assert.Equal([category.Id, synced.Id], Updated(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelOverwriteCreate)));
        Assert.Equal(Stored(discord, category.Id), Stored(discord, synced.Id));

        await rest.DeleteGuildChannelPermissionAsync(category.Id, role, cancellationToken: Ct);
        Assert.Equal([category.Id, synced.Id], Updated(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelOverwriteDelete)));
        Assert.Empty(Stored(discord, synced.Id));

        await rest.ModifyGuildChannelAsync(
            category.Id,
            options => options.PermissionOverwrites = [ForRole(role, deny: Permissions.AddReactions)],
            cancellationToken: Ct
        );
        // A PATCH whose only change is an overwrite: the entry of the overwrite, none for the channel.
        Assert.Equal([category.Id, synced.Id], Updated(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelOverwriteCreate)));
        Assert.Equal(Stored(discord, category.Id), Stored(discord, synced.Id));
        Assert.Equal([(guild.Id, PermissionOverwriteKind.Role, default, Permissions.Connect)], Stored(discord, apart.Id));
    }

    [Fact]
    [Parity(Put)]
    public async Task WritingACategory_ChildWithTheSameEntriesInAnotherOrder_IsStillSynchronised()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("role");
        var category = guild.Category("category");
        category.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        category.SetPermissionOverwrite(role, allow: Permissions.AddReactions);
        var child = category.TextChannel("child");
        child.RemovePermissionOverwrite(guild.Id);
        child.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages); // now after the one of the role
        Assert.NotEqual(Stored(discord, category.Id), Stored(discord, child.Id));
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelPermissionsAsync(category.Id, ForRole(role, Permissions.Speak), cancellationToken: Ct);

        Assert.Equal([category.Id, child.Id], Updated(Drain(subscription).WithoutAuditEntry(AuditLogAction.ChannelOverwriteUpdate)));
        Assert.Equal(Stored(discord, category.Id), Stored(discord, child.Id));
    }

    [Fact]
    [Parity(Put)]
    [Parity(Patch)]
    public async Task WritingTheSameList_PublishesNothingForAPutAndTheChannelAloneForAPatch()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("category");
        category.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        _ = category.TextChannel("synced");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildChannelPermissionsAsync(
            category.Id,
            ForRole(guild.Id, deny: Permissions.SendMessages),
            cancellationToken: Ct
        );
        Assert.Empty(Drain(subscription));

        await rest.ModifyGuildChannelAsync(
            category.Id,
            options => options.PermissionOverwrites = [ForRole(guild.Id, deny: Permissions.SendMessages)],
            cancellationToken: Ct
        );
        Assert.Equal([category.Id], Updated(Drain(subscription)));
    }

    [Fact]
    [Parity(Remove)]
    [Parity("10009")]
    public async Task DeleteGuildChannelPermissionAsync_NoOverwriteForTheTarget_Returns10009AndPublishesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10009, () =>
            rest.DeleteGuildChannelPermissionAsync(general.Id, guild.Id, cancellationToken: Ct)
        );
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_RoleWithOverwrites_RemovesThemAndAnnouncesEachChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var role = guild.Role("role");
        var alice = guild.Member("alice", options: new() { RoleIds = [role] });
        var first = guild.TextChannel("first");
        var untouched = guild.TextChannel("untouched");
        var second = guild.VoiceChannel("second");
        first.SetPermissionOverwrite(role, deny: Permissions.SendMessages);
        first.SetPermissionOverwrite(alice, deny: Permissions.SendMessages);
        second.SetPermissionOverwrite(role, allow: Permissions.Speak);
        untouched.SetPermissionOverwrite(guild.Id, deny: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteGuildRoleAsync(guild.Id, role, cancellationToken: Ct);

        // The overwrites that go with the role have no audit log entry of their own.
        var changes = Drain(subscription).WithoutAuditEntry(AuditLogAction.RoleDelete);
        Assert.Equal(
            [typeof(MemberUpdated), typeof(ChannelUpdated), typeof(ChannelUpdated), typeof(RoleDeleted)],
            changes.Select(change => change.GetType())
        );
        Assert.Equal([first.Id, second.Id], Updated(changes.OfType<ChannelUpdated>()));
        Assert.Equal([alice], Stored(discord, first.Id).Select(o => o.Target));
        Assert.Empty(Stored(discord, second.Id));
    }

    [Fact]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    public async Task LeaveGuildAsync_OverwriteOfTheManagedRole_IsRemovedWithIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.SetPermissionOverwrite(guild.BotRoleId!.Value, allow: Permissions.SendMessages);
        general.SetPermissionOverwrite(discord.ApplicationId, allow: Permissions.SendMessages);
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        // The overwrite of a member who leaves stays.
        Assert.Equal([discord.ApplicationId], Stored(discord, general.Id).Select(o => o.Target));
    }
}
