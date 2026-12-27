using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The global application command routes (M2-07) driven by the real NetCord <see cref="RestClient"/>: create (the upsert's 201 and 200), read,
/// list, edit and delete, and the refusals that do not depend on a guild.
/// </summary>
public sealed class GlobalCommandRouteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_NewSlashCommand_Answers201AndIsReadBack()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "who", "Who to greet") { Required = true },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Boolean, "loud", "Shout"),
                ],
                DefaultGuildPermissions = Permissions.ManageGuild,
            },
            cancellationToken: Ct
        );

        var request = discord.Recorded.ShouldHaveRequestedOnce("POST /applications/{application_id}/commands");
        Assert.Equal(HttpStatusCode.Created, request.StatusCode);
        Assert.Equal(
            (discord.ApplicationId, ApplicationCommandType.ChatInput, "greet", "Say hello"),
            (created.ApplicationId, created.Type, created.Name, created.Description)
        );
        Assert.Equal(Permissions.ManageGuild, created.DefaultGuildPermissions);
        Assert.Equal(["who", "loud"], created.Options.Select(o => o.Name));
        Assert.True(created.Options[0].Required);
        Assert.NotEqual(0UL, created.Version);

        var read = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        Assert.Equal((created.Id, created.Version, "greet"), (read.Id, read.Version, read.Name));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_SameNameAndType_Answers200KeepsTheIdAndReplacesTheDefinition()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var second = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hi") { Nsfw = true },
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal(first.Id, second.Id);
        Assert.NotEqual(first.Version, second.Version);
        Assert.Equal(("Say hi", true), (second.Description, second.Nsfw));
        var all = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(["greet"], all.Select(c => c.Name));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_IdenticalDefinition_Answers200WithTheSameVersion()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var second = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal((first.Id, first.Version), (second.Id, second.Version));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_SameNameDifferentType_CreatesASecondCommand()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var slash = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("report", "Report"),
            cancellationToken: Ct
        );
        var user = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new UserCommandProperties("report"),
            cancellationToken: Ct
        );
        var message = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new MessageCommandProperties("Report Message"),
            cancellationToken: Ct
        );

        Assert.Equal(3, new[] { slash.Id, user.Id, message.Id }.Distinct().Count());
        Assert.Equal((ApplicationCommandType.User, ""), (user.Type, user.Description));
        Assert.Equal("Report Message", message.Name);
        var all = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(3, all.Count);
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_EntryPoint_StoresTheHandler()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new EntryPointCommandProperties("launch", "Launch the activity", EntryPointCommandHandler.DiscordLaunchActivity),
            cancellationToken: Ct
        );

        Assert.Equal(ApplicationCommandType.EntryPoint, created.Type);
        await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        var body = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.Equal(2, body.GetProperty("handler").GetInt32());
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands")]
    public async Task GetGlobalApplicationCommandsAsync_FreshApplication_ReturnsAnEmptyList()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var commands = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);

        Assert.Empty(commands);
        discord.Recorded.ShouldHaveRequestedOnce("GET /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands")]
    public async Task GetGlobalApplicationCommandsAsync_SeveralCommands_ReturnsThemInCreationOrderWithoutGuildCommands()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("zebra", "z"),
            cancellationToken: Ct
        );
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("alpha", "a"),
            cancellationToken: Ct
        );
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("local", "l"),
            cancellationToken: Ct
        );

        var commands = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);

        Assert.Equal(["zebra", "alpha"], commands.Select(c => c.Name));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands/{command_id}")]
    public async Task GetGlobalApplicationCommandAsync_ExistingCommand_ReturnsItsOptionsAndLocalizations()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("roll", "Roll a die")
            {
                NameLocalizations = new Dictionary<string, string> { ["fr"] = "lancer" },
                DescriptionLocalizations = new Dictionary<string, string> { ["fr"] = "Lance un dé" },
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "sides", "Number of sides")
                    {
                        MinValue = 2,
                        MaxValue = 100,
                        Choices =
                        [
                            new ApplicationCommandOptionChoiceProperties("six", 6),
                            new ApplicationCommandOptionChoiceProperties("twenty", 20),
                        ],
                    },
                ],
            },
            cancellationToken: Ct
        );

        var command = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);

        Assert.Equal("lancer", command.NameLocalizations!["fr"]);
        Assert.Equal("Lance un dé", command.DescriptionLocalizations!["fr"]);
        var sides = Assert.Single(command.Options);
        Assert.Equal((ApplicationCommandOptionType.Integer, 2d, 100d), (sides.Type, sides.MinValue, sides.MaxValue));
        Assert.Equal([6d, 20d], sides.Choices!.Select(c => c.ValueNumeric!.Value));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task GetGlobalApplicationCommandAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10063), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task GetGlobalApplicationCommandAsync_GuildCommandId_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var local = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("local", "l"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, local.Id, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands")]
    [Parity("50001")]
    public async Task GetGlobalApplicationCommandsAsync_ForeignApplication_Returns50001()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId + 1, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    public async Task ModifyGlobalApplicationCommandAsync_DescriptionAndOptions_ReplacesThemAndChangesTheVersion()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello")
            {
                Options = [new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "who", "Who")],
            },
            cancellationToken: Ct
        );

        var modified = await rest.ModifyGlobalApplicationCommandAsync(
            discord.ApplicationId,
            created.Id,
            o =>
            {
                o.Description = "Say hi";
                o.Options = [new ApplicationCommandOptionProperties(ApplicationCommandOptionType.User, "target", "Target")];
            },
            cancellationToken: Ct
        );

        Assert.Equal(created.Id, modified.Id);
        Assert.NotEqual(created.Version, modified.Version);
        Assert.Equal(("greet", "Say hi"), (modified.Name, modified.Description));
        Assert.Equal(["target"], modified.Options.Select(o => o.Name));
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    public async Task ModifyGlobalApplicationCommandAsync_NothingChanges_KeepsTheVersion()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var modified = await rest.ModifyGlobalApplicationCommandAsync(
            discord.ApplicationId,
            created.Id,
            o => o.Description = "Say hello",
            cancellationToken: Ct
        );

        Assert.Equal(created.Version, modified.Version);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    public async Task ModifyGlobalApplicationCommandAsync_Rename_ChangesTheName()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var modified = await rest.ModifyGlobalApplicationCommandAsync(
            discord.ApplicationId,
            created.Id,
            o => o.Name = "welcome",
            cancellationToken: Ct
        );

        Assert.Equal("welcome", modified.Name);
        var all = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(["welcome"], all.Select(c => c.Name));
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task ModifyGlobalApplicationCommandAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, 424242, o => o.Nsfw = true, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_RenameToAnExistingName_Returns50035OnName()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );
        var other = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("wave", "Wave"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, other.Id, o => o.Name = "greet", cancellationToken: Ct)
        );

        Assert.Equal("APPLICATION_COMMAND_NAME_ALREADY_EXISTS", Assert.Single(FieldErrors(exception, "name")).Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_UppercaseNameOnASlashCommand_Returns50035OnName()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, o => o.Name = "Greet", cancellationToken: Ct)
        );

        Assert.Equal("STRING_TYPE_REGEX", Assert.Single(FieldErrors(exception, "name")).Code);
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/commands/{command_id}")]
    public async Task DeleteGlobalApplicationCommandAsync_ExistingCommand_Answers204AndRemovesIt()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        await rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);

        var request = discord.Recorded.ShouldHaveRequestedOnce("DELETE /applications/{application_id}/commands/{command_id}");
        Assert.Equal(HttpStatusCode.NoContent, request.StatusCode);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct)
        );
        Assert.Equal(10063, exception.Error!.Code);
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task DeleteGlobalApplicationCommandAsync_UnknownCommand_Returns10063()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10063), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    [Parity("30032")]
    public async Task CreateGlobalApplicationCommandAsync_ThePositionAfterTheLastAllowedUserCommand_Returns30032()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        for (var i = 0; i < 15; i++)
        {
            await rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new UserCommandProperties($"user {i}"),
                cancellationToken: Ct
            );
        }

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new UserCommandProperties("one too many"),
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.BadRequest, 30032), (exception.StatusCode, exception.Error!.Code));

        // A replacement is not a creation: the scope is full, yet the upsert of an existing name still works.
        var again = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new UserCommandProperties("user 3") { Nsfw = true },
            cancellationToken: Ct
        );
        Assert.True(again.Nsfw);
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_WithoutAuthorization_Returns401()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateAnonymousRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("greet", "Say hello"),
                cancellationToken: Ct
            )
        );

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }
}
