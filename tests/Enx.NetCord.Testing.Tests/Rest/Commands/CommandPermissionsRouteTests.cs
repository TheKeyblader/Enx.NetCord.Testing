using System.Collections.Immutable;
using System.Net;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The command permission routes (M2-07). Reading is real; <c>PUT</c> cannot succeed (Discord needs a Bearer token, the fake has no OAuth2), so a test
/// arranges permissions with <c>guild.SetCommandPermissions</c> (M2-07D), which also publishes the fact that becomes <c>APPLICATION_COMMAND_PERMISSIONS_UPDATE</c>.
/// The tests of the state operation itself (facts, the guard of 100) call it directly.
/// </summary>
public sealed class CommandPermissionsRouteTests
{
    private const string ListRoute = "GET /applications/{application_id}/guilds/{guild_id}/commands/permissions";
    private const string GetRoute = "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions";
    private const string PutRoute = "PUT /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CommandPermissionEntry Entry(ulong id, int type, bool permission) => new(id, type, permission);

    private static ApplicationCommandGuildPermissionProperties Overwrite(ulong id, int type, bool permission) =>
        new(id, (ApplicationCommandGuildPermissionType)type, permission);

    private static void Arrange(SeededGuild guild, ulong command, params ApplicationCommandGuildPermissionProperties[] overwrites) =>
        guild.SetCommandPermissions(command, overwrites);

    private static void ArrangeState(FakeDiscord discord, ulong guild, ulong command, params CommandPermissionEntry[] entries) =>
        discord.State.SetCommandPermissions(StateCaller.Fixture, discord.ApplicationId, guild, command, [.. entries]).ValueOrThrow();

    [Fact]
    [Parity(GetRoute)]
    public async Task GetApplicationCommandGuildPermissionsAsync_CommandWithoutOverwrites_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );

        Assert.Equal(
            (command.Id, discord.ApplicationId, guild.Id),
            (permissions.CommandId, permissions.ApplicationId, permissions.GuildId)
        );
        Assert.Empty(permissions.Permissions);
    }

    [Fact]
    [Parity(GetRoute)]
    public async Task GetApplicationCommandGuildPermissionsAsync_ArrangedOverwrites_AreReturnedKeyedById()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        Arrange(guild, command.Id, Overwrite(alice, 2, true), Overwrite(general.Id, 3, false), Overwrite(guild.Id, 1, false));

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );

        Assert.Equal(3, permissions.Permissions.Count);
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.User, true),
            (permissions.Permissions[alice].Type, permissions.Permissions[alice].Permission)
        );
        Assert.Equal(
            (ApplicationCommandGuildPermissionType.Channel, false),
            (permissions.Permissions[general.Id].Type, permissions.Permissions[general.Id].Permission)
        );
        Assert.Equal(ApplicationCommandGuildPermissionType.Role, permissions.Permissions[guild.Id].Type);
    }

    [Fact]
    [Parity(GetRoute)]
    public async Task GetApplicationCommandGuildPermissionsAsync_GlobalCommandAndTheApplicationId_AreReadable()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        Arrange(guild, global.Id, Overwrite(guild.Id - 1, 3, false));
        Arrange(guild, discord.ApplicationId, Overwrite(guild.Id, 1, false));

        var forCommand = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            global.Id,
            cancellationToken: Ct
        );
        var forApplication = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            discord.ApplicationId,
            cancellationToken: Ct
        );

        Assert.Equal(guild.Id - 1, Assert.Single(forCommand.Permissions).Key);
        Assert.Equal((discord.ApplicationId, guild.Id), (forApplication.CommandId, Assert.Single(forApplication.Permissions).Key));
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("10063")]
    public async Task GetApplicationCommandGuildPermissionsAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, 424242, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10063), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("50001")]
    public async Task GetApplicationCommandGuildPermissionsAsync_UnknownGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, 424242, 424243, cancellationToken: Ct)
        );

        // Extrapolated from the command listing (UR-001).
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("50001")]
    public async Task GetApplicationCommandGuildPermissionsAsync_GuildTheBotIsNotIn_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, elsewhere.Id, 424243, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(ListRoute)]
    public async Task GetApplicationCommandsGuildPermissionsAsync_OnlyCommandsWithOverwrites_AreListedByCommandId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("one", "d"),
            cancellationToken: Ct
        );
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("two", "d"),
            cancellationToken: Ct
        );
        var third = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("three", "d"),
            cancellationToken: Ct
        );
        Arrange(guild, third.Id, Overwrite(alice, 2, false));
        Arrange(guild, first.Id, Overwrite(alice, 2, true));

        var all = await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);

        Assert.Equal([first.Id, third.Id], all.Select(p => p.CommandId));
    }

    [Fact]
    [Parity(ListRoute)]
    public async Task GetApplicationCommandsGuildPermissionsAsync_NoOverwrites_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        Assert.Empty(await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(ListRoute)]
    [Parity("50001")]
    public async Task GetApplicationCommandsGuildPermissionsAsync_UnknownGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(ListRoute)]
    [Parity("50001")]
    public async Task GetApplicationCommandsGuildPermissionsAsync_GuildTheBotIsNotIn_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, elsewhere.Id, cancellationToken: Ct)
        );

        Assert.Equal(50001, exception.Error!.Code);
    }

    [Fact]
    [Parity(PutRoute)]
    [Parity("20001")]
    public async Task OverwriteApplicationCommandGuildPermissionsAsync_BotToken_Returns403AndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.OverwriteApplicationCommandGuildPermissionsAsync(
                discord.ApplicationId,
                guild.Id,
                command.Id,
                [new ApplicationCommandGuildPermissionProperties(alice, ApplicationCommandGuildPermissionType.User, true)],
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 20001), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct)
            ).Permissions
        );
    }

    [Fact]
    [Parity(PutRoute)]
    [Parity("20001")]
    public async Task OverwriteApplicationCommandGuildPermissionsAsync_InstalledWithoutBot_Returns20001AsEverywhere()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        guild.InstallApplication();
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.OverwriteApplicationCommandGuildPermissionsAsync(
                discord.ApplicationId,
                guild.Id,
                discord.ApplicationId,
                [new ApplicationCommandGuildPermissionProperties(alice, ApplicationCommandGuildPermissionType.User, true)],
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 20001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(PutRoute)]
    [Parity("50035")]
    public async Task OverwriteApplicationCommandGuildPermissionsAsync_NonNumericCommandId_Returns50035BeforeTheBotIsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                HttpMethod.Put,
                new StringContent("""{"permissions":[]}""", System.Text.Encoding.UTF8, "application/json"),
                $"/applications/{discord.ApplicationId}/guilds/{guild.Id}/commands/{"nope"}/permissions",
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "command_id")).Code);
    }

    [Fact]
    public async Task SetCommandPermissions_ChangedOverwrites_PublishOneFactAndAnIdenticalSetPublishesNone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        using var subscription = discord.State.SubscribeGateway();

        ArrangeState(discord, guild.Id, command.Id, Entry(alice, 2, true));
        ArrangeState(discord, guild.Id, command.Id, Entry(alice, 2, true));
        ArrangeState(discord, guild.Id, command.Id, Entry(alice, 2, false));

        var facts = new List<StateChange>();
        while (subscription.Reader.TryRead(out var change))
        {
            facts.Add(change);
        }

        var updates = facts.OfType<CommandPermissionsUpdated>().ToList();
        Assert.Equal(2, updates.Count);
        Assert.False(Assert.Single(updates[1].Permissions.Permissions).Permission);
    }

    [Fact]
    [Parity("10063")]
    public async Task DeleteApplicationCommandAsync_CommandWithOverwrites_DropsThemWithIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        Arrange(guild, command.Id, Overwrite(alice, 2, true));

        await rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct);

        Assert.Empty(await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct)
        );
        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task ModifyGuildApplicationCommandAsync_Rename_DropsItsOverwritesButAnEditOfTheDescriptionKeepsThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        Arrange(guild, command.Id, Overwrite(alice, 2, true));

        await rest.ModifyGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            o => o.Description = "new description",
            cancellationToken: Ct
        );
        Assert.Single(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct)
            ).Permissions
        );

        await rest.ModifyGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            o => o.Name = "welcome",
            cancellationToken: Ct
        );
        Assert.Empty(
            (
                await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct)
            ).Permissions
        );
    }

    [Fact]
    public async Task SetCommandPermissions_MoreThanOneHundredOverwrites_ThrowsArgumentException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var overwrites = Enumerable.Range(1, 101).Select(i => new CommandPermissionEntry((ulong)i, 2, true)).ToImmutableArray();

        Assert.Throws<ArgumentException>(() =>
            discord.State.SetCommandPermissions(StateCaller.Fixture, discord.ApplicationId, guild.Id, discord.ApplicationId, overwrites)
        );
    }

    [Fact]
    public void FromStateFailure_CommandKinds_MapTheirCatalogErrors()
    {
        Assert.Equal((HttpStatusCode.NotFound, 10063, "Unknown application command"), Describe(StateFailureKind.UnknownApplicationCommand));
        Assert.Equal(
            (HttpStatusCode.BadRequest, 30032, "Maximum number of application commands reached"),
            Describe(StateFailureKind.MaxApplicationCommands)
        );
        Assert.Equal(50035, Describe(StateFailureKind.InvalidCommandName).Code);
        Assert.Equal(50035, Describe(StateFailureKind.DuplicateCommandName).Code);
        Assert.Equal(50035, Describe(StateFailureKind.InvalidCommandDescription).Code);
        Assert.Equal(
            (HttpStatusCode.Forbidden, 20001, "Bots cannot use this endpoint"),
            (
                DiscordError.BotsCannotUseThisEndpoint().Status,
                DiscordError.BotsCannotUseThisEndpoint().Code,
                DiscordError.BotsCannotUseThisEndpoint().Message
            )
        );
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.NotFound, 10063, out _));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.BadRequest, 30032, out _));
        Assert.True(DiscordError.TryCreateSimple(HttpStatusCode.Forbidden, 20001, out _));

        static (HttpStatusCode Status, int Code, string Message) Describe(StateFailureKind kind)
        {
            var error = DiscordError.FromStateFailure(new StateFailure(kind, 1));
            return (error.Status, error.Code, error.Message);
        }
    }
}
