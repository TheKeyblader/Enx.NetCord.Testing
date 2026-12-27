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

/// <summary><c>PATCH /guilds/{guild_id}/roles/{role_id}</c> (M1-REST-08) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ModifyRoleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ImageProperties Image(params byte[] data) => new(ImageFormat.Png, data);

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_Fields_AreStoredReadBackAndPublishedAsRoleUpdated()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var updated = await rest.ModifyGuildRoleAsync(
            guild.Id,
            moderators,
            o =>
            {
                o.Name = "Admins";
                o.Permissions = Permissions.ManageGuild;
                o.Colors = new RoleColorsProperties(new Color(0xABCDEF));
                o.Hoist = true;
                o.Mentionable = true;
                o.Icon = Image(9, 9);
                o.UnicodeIcon = "👑";
            },
            cancellationToken: Ct
        );

        Assert.Equal(
            ("Admins", Permissions.ManageGuild, true, true, "👑"),
            (updated.Name, updated.Permissions, updated.Hoist, updated.Mentionable, updated.UnicodeEmoji)
        );
        Assert.Equal(0xABCDEF, updated.Colors.PrimaryColor.RawValue);
        Assert.NotNull(updated.IconHash);
        var read = await rest.GetGuildRoleAsync(guild.Id, moderators, cancellationToken: Ct);
        Assert.Equal(("Admins", Permissions.ManageGuild, updated.IconHash), (read.Name, read.Permissions, read.IconHash));
        var change = Assert.IsType<RoleUpdated>(Assert.Single(Drain(subscription).OfType<RoleUpdated>()));
        Assert.Equal(("Admins", moderators), (change.Role.Name, change.Role.Id));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_ValuesThatAreAlreadyTheCurrentOnes_PublishNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var updated = await rest.ModifyGuildRoleAsync(
            guild.Id,
            moderators,
            o =>
            {
                o.Name = "Moderators";
                o.Hoist = false;
                o.Permissions = default;
            },
            cancellationToken: Ct
        );

        Assert.Equal("Moderators", updated.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_OnlyTheNamedFields_LeaveTheOthersAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties
            {
                Name = "Keep",
                Permissions = Permissions.ManageMessages,
                Hoist = true,
                Mentionable = true,
                UnicodeIcon = "🔥",
            },
            cancellationToken: Ct
        );

        var updated = await rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Name = "Renamed", cancellationToken: Ct);

        Assert.Equal(
            ("Renamed", Permissions.ManageMessages, true, true, "🔥"),
            (updated.Name, updated.Permissions, updated.Hoist, updated.Mentionable, updated.UnicodeEmoji)
        );
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task SendRequest_NullFields_LeaveTheRoleExceptIconAndEmojiWhichTheyClear()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties
            {
                Name = "Keep",
                Permissions = Permissions.ManageMessages,
                Hoist = true,
                Icon = Image(1),
                UnicodeIcon = "🔥",
            },
            cancellationToken: Ct
        );

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Patch,
                Json(
                    """{"name":null,"permissions":null,"color":null,"colors":null,"hoist":null,"mentionable":null,"icon":null,"unicode_emoji":null}"""
                ),
                $"/guilds/{guild.Id}/roles/{role.Id}",
                cancellationToken: Ct
            ),
            Ct
        );

        var root = json.RootElement;
        Assert.Equal(("Keep", true), (root.GetProperty("name").GetString(), root.GetProperty("hoist").GetBoolean()));
        Assert.Equal(
            ((ulong)Permissions.ManageMessages).ToString(System.Globalization.CultureInfo.InvariantCulture),
            root.GetProperty("permissions").GetString()
        );
        Assert.Equal(JsonValueKind.Null, root.GetProperty("icon").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("unicode_emoji").ValueKind);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_EmptyImage_ClearsTheIcon()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var role = await rest.CreateGuildRoleAsync(guild.Id, new RoleProperties { Icon = Image(1, 2) }, cancellationToken: Ct);
        Assert.NotNull(role.IconHash);

        var cleared = await rest.ModifyGuildRoleAsync(guild.Id, role.Id, o => o.Icon = ImageProperties.Empty, cancellationToken: Ct);

        Assert.Null(cleared.IconHash);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_DeprecatedColor_SetsThePrimaryColorAndKeepsTheOthers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var role = await rest.CreateGuildRoleAsync(
            guild.Id,
            new RoleProperties { Colors = new RoleColorsProperties(new Color(1)) { SecondaryColor = new Color(2) } },
            cancellationToken: Ct
        );

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"color":99}"""), $"/guilds/{guild.Id}/roles/{role.Id}", cancellationToken: Ct),
            Ct
        );

        var colors = json.RootElement.GetProperty("colors");
        Assert.Equal(
            (99, 99, 2),
            (
                json.RootElement.GetProperty("color").GetInt32(),
                colors.GetProperty("primary_color").GetInt32(),
                colors.GetProperty("secondary_color").GetInt32()
            )
        );
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    public async Task ModifyGuildRoleAsync_TheEveryoneRole_CanBeEdited()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var updated = await rest.ModifyGuildRoleAsync(
            guild.Id,
            guild.Id,
            o => o.Permissions = Permissions.ViewChannel,
            cancellationToken: Ct
        );

        Assert.Equal((guild.Id, Permissions.ViewChannel), (updated.Id, updated.Permissions));
        Assert.Equal(Permissions.ViewChannel, (await rest.GetGuildRoleAsync(guild.Id, guild.Id, cancellationToken: Ct)).Permissions);
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("10011")]
    [Parity("10004")]
    [Parity("50001")]
    public async Task ModifyGuildRoleAsync_UnknownRoleRoleOfAnotherGuildUnknownGuildAndGuildWithoutTheBot_Return10011And10004And50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var other = discord.Seed.Guild("Other");
        var foreign = other.Role("Foreign");
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        var hidden = elsewhere.Role("Hidden");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var unknownRole = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRoleAsync(guild.Id, 424242, o => o.Name = "x", cancellationToken: Ct)
        );
        var roleOfAnotherGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRoleAsync(guild.Id, foreign, o => o.Name = "x", cancellationToken: Ct)
        );
        var unknownGuild = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRoleAsync(424242, foreign, o => o.Name = "x", cancellationToken: Ct)
        );
        var denied = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildRoleAsync(elsewhere.Id, hidden, o => o.Name = "x", cancellationToken: Ct)
        );

        AssertError(unknownRole, HttpStatusCode.NotFound, 10011);
        AssertError(roleOfAnotherGuild, HttpStatusCode.NotFound, 10011);
        AssertError(unknownGuild, HttpStatusCode.NotFound, 10004);
        AssertError(denied, HttpStatusCode.Forbidden, 50001);
        Assert.Equal("Foreign", discord.State.FindRole(foreign)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Theory]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    [InlineData("""{"name":""}""", "name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"permissions":"abc"}""", "permissions", "NUMBER_TYPE_COERCE")] // Observed on Discord (UR-024, 6).
    [InlineData("""{"permissions":true}""", "permissions", "NUMBER_TYPE_COERCE")] // Extrapolated.
    [InlineData("""{"color":16777216}""", "color", "NUMBER_TYPE_MAX")]
    [InlineData("""{"hoist":"yes"}""", "hoist", "BOOLEAN_TYPE_CONVERT")]
    [InlineData("""{"icon":5}""", "icon", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"unicode_emoji":7}""", "unicode_emoji", "BASE_TYPE_BAD_TYPE")]
    [InlineData("""{"colors":"red"}""", "colors", "MODEL_TYPE_CONVERT")]
    public async Task SendRequest_InvalidModifyBody_Returns50035OnTheFieldAndChangesNothing(string body, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var moderators = guild.Role("Moderators");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json(body), $"/guilds/{guild.Id}/roles/{moderators}", cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, field)).Code);
        Assert.Equal("Moderators", discord.State.FindRole(moderators)!.Name);
        Assert.Empty(Drain(subscription));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    public async Task SendRequest_UnreadablePermissionsOnAnUnknownRole_ReturnsTheFormErrorBeforeTheLookup()
    {
        // Observed on Discord (UR-024, 6): the form is judged before the role is searched, with this exact message.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("""{"permissions":"abc"}"""), $"/guilds/{guild.Id}/roles/1", cancellationToken: Ct)
        );

        var error = Assert.Single(FieldErrors(exception, "permissions"));
        Assert.Equal(("NUMBER_TYPE_COERCE", "Value \"abc\" is not int."), (error.Code, error.Message));
    }

    [Fact]
    [Parity("PATCH /guilds/{guild_id}/roles/{role_id}")]
    [Parity("50035")]
    public async Task SendRequest_ModifyRouteWithIdsThatAreNotSnowflakes_Returns50035ForEach()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(HttpMethod.Patch, Json("{}"), $"/guilds/{"abc"}/roles/{"def"}", cancellationToken: Ct)
        );

        Assert.Single(FieldErrors(exception, "guild_id"));
        Assert.Single(FieldErrors(exception, "role_id"));
    }
}
