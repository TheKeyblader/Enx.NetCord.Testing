using System.Net;
using Enx.NetCord.Testing.State;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Roles;

/// <summary>
/// <c>PATCH /guilds/{guild_id}/roles</c> and <c>DELETE /guilds/{guild_id}/roles/{role_id}</c> (M1-REST-08) through the real NetCord
/// <see cref="RestClient"/>.
/// </summary>
public sealed class PositionsAndDeleteRoleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_Entries_MoveTheRolesReturnAllOfThemAndPublishOneUpdatePerMovedRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        var first = guild.Role("First"); // position 1
        var second = guild.Role("Second"); // position 2
        var third = guild.Role("Third"); // position 3
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var roles = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [
                new RolePositionProperties(first) { Position = 3 },
                new RolePositionProperties(third) { Position = 1 },
                new RolePositionProperties(second) { Position = 2 },
            ],
            cancellationToken: Ct
        );

        Assert.Equal([guild.Id, first, second, third], roles.Select(r => r.Id));
        Assert.Equal([0, 3, 2, 1], roles.Select(r => r.RawPosition));
        Assert.Equal([0, 3, 2, 1], (await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct)).Select(r => r.RawPosition));
        var updates = Drain(subscription).OfType<RoleUpdated>().ToList();
        Assert.Equal([first, third], updates.Select(u => u.Role.Id)); // `second` kept its position: no fact
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[0].StatusCode);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_SamePositionsAndEmptyBatch_PublishNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        var first = guild.Role("First");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var same = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(first) { Position = 1 }, new RolePositionProperties(first)],
            cancellationToken: Ct
        );
        var empty = await rest.ModifyGuildRolePositionsAsync(guild.Id, [], cancellationToken: Ct);

        Assert.Equal(2, same.Count);
        Assert.Equal(2, empty.Count);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_RoleNamedTwice_GetsOneUpdateWithTheLastPosition()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(first) { Position = 5 }, new RolePositionProperties(first) { Position = 7 }],
            cancellationToken: Ct
        );

        var update = Assert.Single(Drain(subscription).OfType<RoleUpdated>());
        Assert.Equal(7, update.Role.Position);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_MovingTheEveryoneRole_IsAcceptedAndLeavesItAtZero()
    {
        // Observed on Discord (UR-024, 1): 200, @everyone stays at 0. Discord also renumbered the other roles (seen once, not modeled);
        // applying the other entries of the batch is an extrapolation.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        var first = guild.Role("First");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var roles = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(first) { Position = 9 }, new RolePositionProperties(guild.Id) { Position = 4 }],
            cancellationToken: Ct
        );

        Assert.Equal([0, 9], roles.Select(r => r.RawPosition));
        Assert.Equal(0, discord.State.FindRole(guild.Id)!.Position);
        var facts = Drain(subscription).WithoutAuditEntry(AuditLogAction.RolePositionUpdate);
        Assert.Equal(first, Assert.IsType<RoleUpdated>(Assert.Single(facts)).Role.Id);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    public async Task ModifyGuildRolePositionsAsync_TheEveryoneRoleKeepingItsPosition_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        using var rest = discord.CreateRestClient();

        var roles = await rest.ModifyGuildRolePositionsAsync(
            guild.Id,
            [new RolePositionProperties(guild.Id) { Position = 0 }, new RolePositionProperties(guild.Id)],
            cancellationToken: Ct
        );

        Assert.Equal([0], roles.Select(r => r.RawPosition));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("10011")]
    public async Task ModifyGuildRolePositionsAsync_UnknownRoleOrRoleOfAnotherGuild_Returns10011AndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("Foreign");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRolePositionsAsync(
                guild.Id,
                [new RolePositionProperties(first) { Position = 9 }, new RolePositionProperties(424242) { Position = 1 }],
                cancellationToken: Ct
            )
        );
        var ofAnotherGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRolePositionsAsync(guild.Id, [new RolePositionProperties(foreign) { Position = 1 }], cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10011);
        AssertError(ofAnotherGuild, HttpStatusCode.NotFound, 10011);
        Assert.Equal(1, discord.State.FindRole(first)!.Position);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task ModifyGuildRolePositionsAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var hidden = elsewhere.Role("Hidden");
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRolePositionsAsync(424242, [new RolePositionProperties(hidden) { Position = 3 }], cancellationToken: Ct)
        );
        var denied = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRolePositionsAsync(elsewhere.Id, [new RolePositionProperties(hidden) { Position = 3 }], cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Equal(1, discord.State.FindRole(hidden)!.Position);
    }

    [Theory]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("50035")]
    [InlineData("""[{"position":1}]""", "0", "id", "BASE_TYPE_REQUIRED")]
    [InlineData("""[{"id":"abc","position":1}]""", "0", "id", "NUMBER_TYPE_COERCE")]
    [InlineData("""[{"id":"1","position":-1}]""", "0", "position", "NUMBER_TYPE_MIN")]
    [InlineData("""[{"id":"1","position":"x"}]""", "0", "position", "NUMBER_TYPE_COERCE")]
    [InlineData("""[{"id":"1"},5]""", "1", "", "MODEL_TYPE_CONVERT")]
    public async Task SendRequest_InvalidPositionsBody_Returns50035AtTheIndexOfTheEntry(
        string body,
        string index,
        string field,
        string code
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );

        var path = field.Length == 0 ? new[] { index } : [index, field];
        Assert.Equal(code, Assert.Single(FieldErrors(exception, path)).Code);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("50035")]
    public async Task SendRequest_GuildIdAndEntryBothInvalid_ReportsOnlyTheGuildId()
    {
        // The form of the path is judged before the body, which is not read (ADR 0005, amendment 05I; to confirm, UR-132).
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""[{"id":"abc"}]"""), $"/guilds/{"abc"}/roles", cancellationToken: Ct)
        );

        Assert.Single(FieldErrors(exception, "guild_id"));
        Assert.False(Channels.ChannelsTestSupport.HasFieldError(exception, "0"));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles")]
    [Parity("50035")]
    public async Task SendRequest_PositionsBodyThatIsNotAnArrayOrNotJson_Returns50035And50109()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var notAnArray = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"id":"1"}"""), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );
        var invalid = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("[{"), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );

        Assert.Equal(("BASE_TYPE_BAD_TYPE", 50035), (Assert.Single(FieldErrors(notAnArray)).Code, notAnArray.Error!.Code));
        AssertError(invalid, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_RoleGivenToMembers_RemovesItEverywhereAndPublishesTheMembersThenTheRole()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var moderators = guild.Role("Moderators");
        var vips = guild.Role("VIPs");
        using var rest = discord.CreateRestClient();
        await rest.AddGuildUserRoleAsync(guild.Id, alice, moderators, cancellationToken: Ct);
        await rest.AddGuildUserRoleAsync(guild.Id, alice, vips, cancellationToken: Ct);
        await rest.AddGuildUserRoleAsync(guild.Id, bob, moderators, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);

        var gone = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct));
        AssertError(gone, HttpStatusCode.NotFound, 10011);
        Assert.Equal([guild.Id, vips], (await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct)).Select(r => r.Id));
        Assert.Equal([vips], (await rest.GetGuildUserAsync(guild.Id, alice, cancellationToken: Ct)).RoleIds);
        Assert.Empty((await rest.GetGuildUserAsync(guild.Id, bob, cancellationToken: Ct)).RoleIds);
        // One MemberUpdated per holder, then RoleDeleted (order observed, UR-024, 5).
        var changes = Drain(subscription).WithoutAuditEntry(AuditLogAction.RoleDelete);
        Assert.Equal(3, changes.Count);
        var members = changes
            .Take(2)
            .Cast<MemberUpdated>()
            .ToDictionary(change => change.User.Id, change => change.Member.RoleIds.ToArray());
        Assert.Equal([vips], members[alice]);
        Assert.Empty(members[bob]);
        var deleted = Assert.IsType<RoleDeleted>(changes[2]);
        Assert.Equal((moderators, guild.Id), (deleted.Role.Id, deleted.Role.GuildId));
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[3].StatusCode);
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    public async Task DeleteGuildRoleAsync_RoleOfAnotherGuildWithTheSameUser_LeavesThatGuildAlone()
    {
        await using var discord = FakeDiscord.Create();
        var first = discord.Seed.Guild("First");
        var second = discord.Seed.Guild("Second");
        var alice = first.Member("alice");
        second.Member(alice);
        var firstRole = first.Role("Role");
        var secondRole = second.Role("Role");
        using var rest = discord.CreateRestClient();
        await rest.AddGuildUserRoleAsync(first.Id, alice, firstRole, cancellationToken: Ct);
        await rest.AddGuildUserRoleAsync(second.Id, alice, secondRole, cancellationToken: Ct);

        await rest.DeleteGuildRoleAsync(first.Id, firstRole, cancellationToken: Ct);

        Assert.Empty(discord.State.FindMember(first.Id, alice)!.RoleIds);
        Assert.Equal([secondRole], discord.State.FindMember(second.Id, alice)!.RoleIds);
        Assert.NotNull(discord.State.FindRole(secondRole));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50028")]
    public async Task DeleteGuildRoleAsync_TheEveryoneRole_Returns50028AndKeepsIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(guild.Id, guild.Id, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.BadRequest, 50028);
        Assert.NotNull(discord.State.FindRole(guild.Id));
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("10011")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task DeleteGuildRoleAsync_DeletedTwiceUnknownRoleRoleOfAnotherGuildUnknownGuildAndGuildWithoutTheBot_Return10011And10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("Foreign");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var hidden = elsewhere.Role("Hidden");
        using var rest = discord.CreateRestClient();
        await rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);

        var twice = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct));
        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(guild.Id, 424242, cancellationToken: Ct));
        var ofAnotherGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildRoleAsync(guild.Id, foreign, cancellationToken: Ct)
        );
        var unknownGuild = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(424242, foreign, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.DeleteGuildRoleAsync(elsewhere.Id, hidden, cancellationToken: Ct));

        AssertError(twice, HttpStatusCode.NotFound, 10011);
        AssertError(unknown, HttpStatusCode.NotFound, 10011);
        AssertError(ofAnotherGuild, HttpStatusCode.NotFound, 10011);
        AssertError(unknownGuild, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.NotNull(discord.State.FindRole(foreign));
        Assert.NotNull(discord.State.FindRole(hidden));
    }

    [Fact]
    [Parity("DELETE /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    public async Task SendRequest_DeleteRouteWithIdsThatAreNotSnowflakes_Returns50035ForEach()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Delete, $"/guilds/{"abc"}/roles/{"def"}", cancellationToken: Ct)
        );

        Assert.Single(FieldErrors(exception, "guild_id"));
        Assert.Single(FieldErrors(exception, "role_id"));
    }
}
