using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The guild application command routes (M2-07) driven by the real NetCord <see cref="RestClient"/>: the same operations as the global ones in a
/// scope of their own, and the visibility rules of ADR 0004, amendment 04B (<c>10004</c> for a guild that does not exist, <c>50001</c> for one the
/// bot is not in).
/// </summary>
public sealed class GuildCommandRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task CreateGuildApplicationCommandAsync_NewCommand_Answers201WithItsGuildAndStaysOutOfTheGlobalList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var request = discord.Recorded.ShouldHaveRequestedOnce("POST /applications/{application_id}/guilds/{guild_id}/commands");
        Assert.Equal(HttpStatusCode.Created, request.StatusCode);
        Assert.Equal((guild.Id, discord.ApplicationId, "greet"), (created.GuildId, created.ApplicationId, created.Name));
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
        var listed = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        Assert.Equal([created.Id], listed.Select(c => c.Id));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task CreateGuildApplicationCommandAsync_SameNameInGlobalAndGuildScopes_AreTwoCommands()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Global"),
            cancellationToken: Ct
        );
        var local = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Local"),
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.Created, discord.Recorded.Requests[^1].StatusCode);
        Assert.NotEqual(global.Id, local.Id);
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task CreateGuildApplicationCommandAsync_SameNameTwice_Answers200AndKeepsTheId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "One"),
            cancellationToken: Ct
        );

        var second = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Two"),
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal("Two", second.Description);
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50035")]
    public async Task CreateGuildApplicationCommandAsync_EntryPoint_IsRefusedInAGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                guild.Id,
                new EntryPointCommandProperties("launch", "Launch", EntryPointCommandHandler.ApplicationHandler),
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task CreateGuildApplicationCommandAsync_UnknownGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                424242,
                new SlashCommandProperties("greet", "Say hello"),
                cancellationToken: Ct
            )
        );

        // A command route does not tell an unknown guild from one the application is not in (observed on the listing, UR-001).
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task CreateGuildApplicationCommandAsync_GuildTheBotIsNotIn_Returns50001AndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                elsewhere.Id,
                new SlashCommandProperties("greet", "Say hello"),
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(discord.State.ListApplicationCommands(StateCaller.Fixture, discord.ApplicationId, elsewhere.Id).Value);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task GetGuildApplicationCommandsAsync_GuildWithoutCommands_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var commands = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);

        Assert.Empty(commands);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task GetGuildApplicationCommandsAsync_UnknownGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        // Observed (UR-001, step 4): 403, not 404.
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task GetGuildApplicationCommandsAsync_GuildTheBotIsNotIn_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, elsewhere.Id, cancellationToken: Ct)
        );

        Assert.Equal(50001, exception.Error!.Code);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task GetGuildApplicationCommandAsync_ExistingCommand_ReturnsIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        var command = await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal((created.Id, ApplicationCommandType.User, "Inspect"), (command.Id, command.Type, command.Name));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task GetGuildApplicationCommandAsync_GlobalCommandId_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, global.Id, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10063), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task ModifyGuildApplicationCommandAsync_Description_ReplacesItAndChangesTheVersion()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var modified = await rest.ModifyGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            created.Id,
            o => o.Description = "Say hi",
            cancellationToken: Ct
        );

        Assert.Equal(("Say hi", created.Id), (modified.Description, modified.Id));
        Assert.NotEqual(created.Version, modified.Version);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task ModifyGuildApplicationCommandAsync_DescriptionOnAUserCommand_IsIgnored()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        var modified = await rest.ModifyGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            created.Id,
            o => o.Description = "ignored",
            cancellationToken: Ct
        );

        Assert.Equal(string.Empty, modified.Description);
        Assert.Equal(created.Version, modified.Version);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task ModifyGuildApplicationCommandAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, 424242, o => o.Nsfw = true, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("50001")]
    public async Task ModifyGuildApplicationCommandAsync_GuildTheBotIsNotIn_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildApplicationCommandAsync(discord.ApplicationId, elsewhere.Id, 424242, o => o.Nsfw = true, cancellationToken: Ct)
        );

        Assert.Equal(50001, exception.Error!.Code);
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task DeleteGuildApplicationCommandAsync_ExistingCommand_Answers204AndLeavesTheGlobalOneAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var global = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Global"),
            cancellationToken: Ct
        );
        var local = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Local"),
            cancellationToken: Ct
        );

        await rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, local.Id, cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);
        Assert.Empty(await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
        Assert.Equal(
            [global.Id],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Id)
        );
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task DeleteGuildApplicationCommandAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, 424242, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("50001")]
    public async Task DeleteGuildApplicationCommandAsync_UnknownGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, 424242, 424243, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    // ----- Application installed without the bot (ADR 0004, amendment 04L) --------------------

    private static SeededGuild InstalledWithoutBot(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        guild.InstallApplication();
        return guild;
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task GuildApplicationCommands_InstalledWithoutBot_AreCreatedListedAndRead()
    {
        await using var discord = FakeDiscord.Create();
        var guild = InstalledWithoutBot(discord);
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );
        Assert.Equal(HttpStatusCode.Created, discord.Recorded.Requests[^1].StatusCode);
        var listed = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        var read = await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal((guild.Id, "greet"), (created.GuildId, created.Name));
        Assert.Equal([created.Id], listed.Select(c => c.Id));
        Assert.Equal(created.Id, read.Id);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task GuildApplicationCommands_InstalledWithoutBot_AreOverwrittenModifiedAndDeleted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = InstalledWithoutBot(discord);
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGuildApplicationCommandsAsync(
            discord.ApplicationId,
            guild.Id,
            [new SlashCommandProperties("greet", "Say hello")],
            cancellationToken: Ct
        );
        var command = Assert.Single(commands);
        var modified = await rest.ModifyGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            o => o.Description = "Say hi",
            cancellationToken: Ct
        );
        await rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct);

        Assert.Equal("Say hi", modified.Description);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);
        Assert.Empty(await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/permissions")]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions")]
    public async Task GuildApplicationCommandPermissions_InstalledWithoutBot_AreReadable()
    {
        await using var discord = FakeDiscord.Create();
        var guild = InstalledWithoutBot(discord);
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var all = await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        var one = await rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, command.Id, cancellationToken: Ct);

        Assert.Empty(all);
        Assert.Equal((command.Id, guild.Id), (one.CommandId, one.GuildId));
        Assert.Empty(one.Permissions);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("50001")]
    public async Task GuildApplicationCommand_BotJoinsThenIsRemoved_Returns50001UntilReinstalledWithTheSameCommand()
    {
        await using var discord = FakeDiscord.Create();
        var guild = InstalledWithoutBot(discord);
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );
        guild.Member(discord.ApplicationId);

        // Hypothesis, to confirm (UR-135): the departure of the bot ends the installation, although it preceded the bot.
        guild.RemoveMember(discord.ApplicationId);
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct)
        );
        guild.InstallApplication();
        var read = await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (refused.StatusCode, refused.Error!.Code));
        Assert.Equal(created.Id, read.Id);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("DELETE /users/@me/guilds/{guild_id}")]
    [Parity("50001")]
    public async Task GuildApplicationCommands_BotLeavesItsGuild_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        var refused = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (refused.StatusCode, refused.Error!.Code));
    }
}
