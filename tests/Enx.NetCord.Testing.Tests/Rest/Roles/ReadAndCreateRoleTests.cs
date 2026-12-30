using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Roles;

/// <summary>
/// <c>GET /guilds/{guild_id}/roles</c>, <c>GET …/roles/{role_id}</c> and <c>POST /guilds/{guild_id}/roles</c> (M1-REST-08) through the real
/// NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class ReadAndCreateRoleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImageProperties Image(params byte[] data) => new(ImageFormat.Png, data);

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    public async Task GetGuildRolesAsync_GuildWithRoles_ReturnsEveryoneFirstThenTheSeededRolesWithTheirPositions()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var moderators = guild.Role("Moderators");
        var vips = guild.Role("VIPs");
        using var rest = discord.CreateRestClient();

        var roles = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([guild.Id, moderators, vips], roles.Select(r => r.Id));
        Assert.Equal(["@everyone", "Moderators", "VIPs"], roles.Select(r => r.Name));
        Assert.Equal([0, 1, 2], roles.Select(r => r.RawPosition));
        Assert.Equal((Permissions)FakeDiscordState.DefaultEveryonePermissions, roles[0].Permissions);
        discord.Recorded.ShouldHaveRequestedOnce($"GET /guilds/{guild.Id}/roles");
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    public async Task GetGuildRolesAsync_AfterTheRolesChange_TheGuildObjectCarriesTheSameRoles()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Name = "Fresh" }, cancellationToken: Ct);

        var viaGuild = await rest.GetGuildAsync(guild.Id, cancellationToken: Ct);
        var viaRoles = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal(viaRoles.Select(r => r.Id).Order(), viaGuild.Roles.Keys.Order());
        Assert.Equal("Fresh", viaGuild.Roles[created.Id].Name);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles")]
    [Parity("10004")]
    public async Task GetGuildRolesAsync_UnknownGuildAndGuildWithoutTheBot_Return10004()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var unknown = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(424242, cancellationToken: Ct));
        var hidden = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRolesAsync(elsewhere.Id, cancellationToken: Ct));

        // Observed (UR-001, step 2): the guild without the bot is unknown to this route.
        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(hidden, HttpStatusCode.NotFound, 10004);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50001")]
    public async Task GetGuildRoleAsync_GuildWithoutTheBot_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var role = elsewhere.Role("Role");
        using var rest = discord.CreateRestClient();

        var denied = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(elsewhere.Id, role, cancellationToken: Ct));

        // Not observed: a single role keeps the answer of a sub-resource (UR-001).
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    public async Task GetGuildRoleAsync_SeededRoleAndEveryone_ReturnThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();

        var role = await rest.GetGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        var everyone = await rest.GetGuildRoleAsync(guild.Id, guild.Id, cancellationToken: Ct);

        Assert.Equal(("Moderators", 1, false, false), (role.Name, role.RawPosition, role.Hoist, role.Mentionable));
        Assert.Equal(guild.Id, role.GuildId);
        Assert.Equal(("@everyone", 0), (everyone.Name, everyone.RawPosition));
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("10011")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GetGuildRoleAsync_UnknownRoleRoleOfAnotherGuildUnknownGuildAndGuildWithoutTheBot_Return10011And10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("Foreign");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var hidden = elsewhere.Role("Hidden");
        using var rest = discord.CreateRestClient();

        var unknownRole = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(guild.Id, 424242, cancellationToken: Ct));
        var roleOfAnotherGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildRoleAsync(guild.Id, foreign, cancellationToken: Ct)
        );
        var unknownGuild = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(424242, foreign, cancellationToken: Ct));
        var denied = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildRoleAsync(elsewhere.Id, hidden, cancellationToken: Ct));

        AssertError(unknownRole, HttpStatusCode.NotFound, 10011);
        AssertError(roleOfAnotherGuild, HttpStatusCode.NotFound, 10011);
        AssertError(unknownGuild, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
    }

    [Fact]
    [Parity("GET /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    public async Task SendRequest_RoleRouteWithIdsThatAreNotSnowflakes_Returns50035ForEach()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Get, $"/guilds/{"abc"}/roles/{"def"}", cancellationToken: Ct)
        );

        Assert.Single(FieldErrors(exception, "guild_id"));
        Assert.Single(FieldErrors(exception, "role_id"));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_NoFields_CreatesTheDocumentedDefaultsReadsBackAndPublishesRoleCreated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        guild.Role("Existing");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var role = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties(), cancellationToken: Ct);

        Assert.Equal("new role", role.Name);
        Assert.Equal((Permissions)FakeDiscordState.DefaultEveryonePermissions, role.Permissions); // the permissions of @everyone, not none
        Assert.Equal((false, false, false, 0), (role.Hoist, role.Mentionable, role.Managed, role.Colors.PrimaryColor.RawValue));
        // Position 1, nothing renumbered: the existing role keeps it too and no RoleUpdated is published (observed, UR-024, 2).
        Assert.Equal(1, role.RawPosition);
        Assert.Equal([0, 1, 1], (await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct)).Select(r => r.RawPosition));
        Assert.Equal("new role", (await rest.GetGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct)).Name);
        var created = Assert.IsType<RoleCreated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.RoleCreate)));
        Assert.Equal((role.Id, guild.Id), (created.Role.Id, created.Role.GuildId));
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[0].StatusCode);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task SeededRoles_AfterARoleCreatedByTheBot_StillStackOnTop()
    {
        // The seed is not a creation by Discord: each seeded role goes above the others, so declaration order is the hierarchy.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var first = guild.Role("First");
        var second = guild.Role("Second");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties(), cancellationToken: Ct);
        var third = guild.Role("Third");

        Assert.Equal(
            (1, 2, 1, 3),
            (
                discord.State.FindRole(first)!.Position,
                discord.State.FindRole(second)!.Position,
                discord.State.FindRole(created.Id)!.Position,
                discord.State.FindRole(third)!.Position
            )
        );
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_EveryField_IsStoredAndReturned()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties
            {
                Name = "Moderators",
                Permissions = Permissions.ManageMessages | Permissions.KickUsers,
                Colors = new RoleColorsProperties(new Color(0x112233)) { SecondaryColor = new Color(0x445566) },
                Hoist = true,
                Mentionable = true,
                Icon = Image(1, 2, 3),
                UnicodeIcon = "🛡️",
            },
            cancellationToken: Ct
        );

        Assert.Equal("Moderators", role.Name);
        Assert.Equal(Permissions.ManageMessages | Permissions.KickUsers, role.Permissions);
        Assert.Equal((0x112233, 0x445566), (role.Colors.PrimaryColor.RawValue, role.Colors.SecondaryColor!.Value.RawValue));
        Assert.Null(role.Colors.TertiaryColor);
        Assert.Equal((true, true, "🛡️"), (role.Hoist, role.Mentionable, role.UnicodeEmoji));
        Assert.False(string.IsNullOrEmpty(role.IconHash));
        var read = await rest.GetGuildRoleAsync(guild.Id, role.Id, cancellationToken: Ct);
        Assert.Equal((role.IconHash, role.Permissions), (read.IconHash, read.Permissions));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task CreateGuildRoleAsync_TertiaryColor_ForcesTheHolographicStyleOfTheDocs()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties { Colors = new RoleColorsProperties(new Color(1)) { TertiaryColor = new Color(2) } },
            cancellationToken: Ct
        );

        Assert.Equal(
            (11127295, 16759788, 16761760),
            (role.Colors.PrimaryColor.RawValue, role.Colors.SecondaryColor!.Value.RawValue, role.Colors.TertiaryColor!.Value.RawValue)
        );
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task SendRequest_DeprecatedColorAndIntegerPermissions_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"name":"Legacy","color":255,"permissions":8}"""),
                $"/guilds/{guild.Id}/roles",
                cancellationToken: Ct
            ),
            Ct
        );

        var root = json.RootElement;
        Assert.Equal(
            ("Legacy", "8", 255),
            (root.GetProperty("name").GetString(), root.GetProperty("permissions").GetString(), root.GetProperty("color").GetInt32())
        );
        Assert.Equal(255, root.GetProperty("colors").GetProperty("primary_color").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("icon").ValueKind);
    }

    [Theory]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("50035")]
    [InlineData("""{"name":""}""", "name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"name":"x"}""", null, null)]
    [InlineData("""{"permissions":"abc"}""", "permissions", "NUMBER_TYPE_COERCE")] // Observed on Discord (UR-024, 6).
    [InlineData("""{"permissions":"-1"}""", "permissions", "NUMBER_TYPE_COERCE")] // Extrapolated.
    [InlineData("""{"color":16777216}""", "color", "NUMBER_TYPE_MAX")]
    [InlineData("""{"color":-1}""", "color", "NUMBER_TYPE_MIN")]
    [InlineData("""{"hoist":"yes"}""", "hoist", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"mentionable":2}""", "mentionable", "BOOLEAN_TYPE_CONVERT")] // Other numbers than 0 and 1: hypothesis (MP-UR004C).
    [InlineData("""{"icon":"not an image"}""", "icon", "IMAGE_INVALID")]
    [InlineData("""{"name":5}""", "name", "BASE_TYPE_BAD_TYPE")]
    public async Task SendRequest_InvalidCreateBody_Returns50035OnTheField(string body, string? field, string? code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        using var rest = discord.CreateRestClient();

        var attempt = rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/guilds/{guild.Id}/roles", cancellationToken: Ct);

        if (field is null)
        {
            await using var stream = await attempt; // a valid body: the control of the theory
            Assert.Equal(2, discord.State.ListGuildRoles(StateCaller.Fixture, guild.Id).Value.Length);
            return;
        }

        var exception = await Assert.ThrowsAsync<RestException>(() => attempt);
        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Single(discord.State.ListGuildRoles(StateCaller.Fixture, guild.Id).Value); // only @everyone: nothing was created
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    public async Task SendRequest_CreateWithTheNumberOneAsMentionable_CreatesAMentionableRole()
    {
        // The number 1 is a boolean: observed on Discord for {"nsfw":1}, 2026-12-03 (UR-004, second run, § 6.a); same reader for every body.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await using (
            await rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"name":"vip","mentionable":1}"""),
                $"/guilds/{guild.Id}/roles",
                cancellationToken: Ct
            )
        ) { }

        var roles = await rest.GetGuildRolesAsync(guild.Id, cancellationToken: Ct);
        var created = Assert.Single(roles, r => r.Name == "vip");
        Assert.True(created.Mentionable);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("50035")]
    public async Task SendRequest_TooLongNameEmojiAndColorsObject_Return50035OnTheirPaths()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var body = """{"name":"NAME","unicode_emoji":"EMOJI","colors":{"primary_color":16777216}}"""
            .Replace("NAME", new string('n', 101), StringComparison.Ordinal)
            .Replace("EMOJI", new string('e', 101), StringComparison.Ordinal);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json(body), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "name")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "unicode_emoji")).Code);
        Assert.Equal("NUMBER_TYPE_MAX", Assert.Single(FieldErrors(exception, "colors", "primary_color")).Code);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("50035")]
    public async Task SendRequest_CreateBodyThatIsNotAnObject_Returns50035AndInvalidJsonIs50109()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var notAnObject = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("[]"), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );
        var invalid = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Post, Json("{name:"), $"/guilds/{guild.Id}/roles", cancellationToken: Ct)
        );

        Assert.Equal(50035, notAnObject.Error!.Code);
        AssertError(invalid, HttpStatusCode.BadRequest, 50109);
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task CreateGuildRoleAsync_UnknownGuildAndGuildWithoutTheBot_Return10004And50001AndCreateNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unknown = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildRoleAsync(424242, new RoleProperties(), cancellationToken: Ct)
        );
        var denied = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildRoleAsync(elsewhere.Id, new RoleProperties(), cancellationToken: Ct)
        );

        AssertError(unknown, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Single(discord.State.ListGuildRoles(StateCaller.Fixture, elsewhere.Id).Value);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("POST /guilds/{guild_id}/roles")]
    [Parity("30005")]
    public async Task CreateGuildRoleAsync_GuildWithTheMaximumNumberOfRoles_Returns30005AndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0); // the bot may do anything
        for (var i = 1; i < FakeDiscordState.MaxRolesPerGuild; i++) // @everyone counts as the first
        {
            guild.Role($"role-{i}");
        }

        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Name = "one too many" }, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 30005);
        Assert.Equal(FakeDiscordState.MaxRolesPerGuild, discord.State.ListGuildRoles(StateCaller.Fixture, guild.Id).Value.Length);
        Assert.Empty(Drain(subscription));
    }
}
