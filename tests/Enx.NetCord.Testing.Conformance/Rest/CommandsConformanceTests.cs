using System.Collections.Immutable;
using System.Net;
using Enx.NetCord.Testing.Conformance.Contract;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The application command routes (M2-07) driven through the real NetCord <see cref="RestClient"/>, with every response checked against the OpenAPI
/// contract in strict mode: <c>ApplicationCommandResponse</c> with every kind of option, <c>CommandPermissionsResponse</c> and the lists of them.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class CommandsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // One slash command with every option type, choices, bounds, localizations and the other optional fields: the widest response the fake writes.
    private static SlashCommandProperties EveryKindOfOption() =>
        new("everything", "A command with every kind of option")
        {
            NameLocalizations = new Dictionary<string, string> { ["fr"] = "tout" },
            DescriptionLocalizations = new Dictionary<string, string> { ["fr"] = "Une commande complète" },
            DefaultGuildPermissions = Permissions.ManageGuild,
            Contexts = [InteractionContextType.Guild, InteractionContextType.BotDMChannel],
            IntegrationTypes = [ApplicationIntegrationType.GuildInstall],
            Nsfw = true,
            Options =
            [
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "text", "Text")
                {
                    Required = true,
                    MinLength = 1,
                    MaxLength = 50,
                    Choices =
                    [
                        new ApplicationCommandOptionChoiceProperties("Hello", "hello")
                        {
                            NameLocalizations = new Dictionary<string, string> { ["fr"] = "Bonjour" },
                        },
                    ],
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "count", "Count")
                {
                    MinValue = 1,
                    MaxValue = 10,
                    Autocomplete = true,
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Double, "ratio", "Ratio")
                {
                    MinValue = 0.5,
                    MaxValue = 2.5,
                    Choices = [new ApplicationCommandOptionChoiceProperties("half", 0.5)],
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Boolean, "flag", "Flag"),
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.User, "who", "User"),
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "where", "Channel")
                {
                    ChannelTypes = [ChannelType.TextGuildChannel],
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Role, "which", "Role"),
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Mentionable, "any", "Mentionable"),
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Attachment, "file", "Attachment")
                {
                    FileTypes = ["image", ".pdf"],
                },
            ],
        };

    private static SlashCommandProperties WithSubcommands() =>
        new("settings", "Settings")
        {
            Options =
            [
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "channel", "Channel settings")
                {
                    Options =
                    [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "set", "Set it")
                        {
                            Options =
                            [
                                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "target", "Target")
                                {
                                    Required = true,
                                },
                            ],
                        },
                    ],
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "reset", "Reset"),
            ],
        };

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_EveryKindOfOption_ReturnsItAndConformsToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var command = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, EveryKindOfOption(), cancellationToken: Ct);

        Assert.Equal(9, command.Options.Count);
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    public async Task CreateGlobalApplicationCommandAsync_SubcommandsUserAndEntryPointCommands_ConformToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, WithSubcommands(), cancellationToken: Ct);
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, new UserCommandProperties("Inspect"), cancellationToken: Ct);
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new MessageCommandProperties("Report"),
            cancellationToken: Ct
        );
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new EntryPointCommandProperties("launch", "Launch", EntryPointCommandHandler.ApplicationHandler),
            cancellationToken: Ct
        );
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("settings", "Settings again"),
            cancellationToken: Ct
        );

        ContractAssert.Conforms(discord, "POST /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_InvalidName_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("Not Valid", "d"),
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands")]
    public async Task GetGlobalApplicationCommandsAsync_SeveralCommands_ReturnsThemAndConformsToTheListOfApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, EveryKindOfOption(), cancellationToken: Ct);
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, new UserCommandProperties("Inspect"), cancellationToken: Ct);

        var commands = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);

        Assert.Equal(["everything", "Inspect"], commands.Select(c => c.Name));
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands")]
    public async Task GetGlobalApplicationCommandsAsync_LocaleSent_WritesLocalizedFieldsThatConformToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, EveryKindOfOption(), cancellationToken: Ct);

        var commands = await rest.GetGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            new RestRequestProperties { Localization = "fr" },
            Ct
        );

        Assert.Single(commands);
        var written = discord.Recorded.Requests[^1].ResponseBody!.Value[0];
        Assert.Equal("tout", written.GetProperty("name_localized").GetString());
        Assert.Equal("Bonjour", written.GetProperty("options")[0].GetProperty("choices")[0].GetProperty("name_localized").GetString());
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task GetGuildApplicationCommandsAsync_LocaleSent_WritesLocalizedFieldsThatConformToTheContract()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, EveryKindOfOption(), cancellationToken: Ct);

        var commands = await rest.GetGuildApplicationCommandsAsync(
            discord.ApplicationId,
            guild.Id,
            new RestRequestProperties { Localization = "fr" },
            Ct
        );

        Assert.Single(commands);
        Assert.Equal(
            "Une commande complète",
            discord.Recorded.Requests[^1].ResponseBody!.Value[0].GetProperty("description_localized").GetString()
        );
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_CommandTooLarge_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var choices = Enumerable
            .Range(0, 25)
            .Select(i => new ApplicationCommandOptionChoiceProperties($"{i:D3}".PadRight(100, 'x'), new string('v', 100)))
            .ToArray();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("big", "d")
                {
                    Options =
                    [
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "a", "d") { Choices = choices },
                        new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "b", "d") { Choices = choices },
                    ],
                },
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/commands")]
    [Parity("30034")]
    public async Task CreateGlobalApplicationCommandAsync_TwoHundredAndFirstCreateOfTheDay_Returns30034WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        for (var i = 0; i < 200; i++)
        {
            var created = await rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("churn", "d"),
                cancellationToken: Ct
            );
            await rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        }

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(
                discord.ApplicationId,
                new SlashCommandProperties("one-more", "d"),
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.BadRequest, 30034), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_SeveralCommands_ReturnsThemAndConformsToTheListOfApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [EveryKindOfOption(), WithSubcommands(), new UserCommandProperties("Inspect")],
            cancellationToken: Ct
        );

        Assert.Equal(["everything", "settings", "Inspect"], commands.Select(c => c.Name));
        ContractAssert.Conforms(discord, "PUT /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("30032")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_TooManyCommands_Returns30032WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(
                discord.ApplicationId,
                Enumerable.Range(0, 101).Select(i => (ApplicationCommandProperties)new SlashCommandProperties($"cmd{i}", "d")),
                cancellationToken: Ct
            )
        );

        Assert.Equal(30032, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /applications/{application_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands/{command_id}")]
    public async Task GetGlobalApplicationCommandAsync_ExistingCommand_ReturnsItAndConformsToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, EveryKindOfOption(), cancellationToken: Ct);

        var command = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);

        Assert.Equal("everything", command.Name);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task GetGlobalApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.NotFound, 10063), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    public async Task ModifyGlobalApplicationCommandAsync_Options_ReturnsTheCommandAndConformsToApplicationCommandResponse()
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
            o =>
            {
                o.Description = "Say hi";
                o.Options = EveryKindOfOption().Options;
            },
            cancellationToken: Ct
        );

        Assert.Equal(9, modified.Options.Count);
        ContractAssert.Conforms(discord, "PATCH /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task ModifyGlobalApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(discord.ApplicationId, 424242, o => o.Nsfw = true, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/commands/{command_id}")]
    public async Task DeleteGlobalApplicationCommandAsync_ExistingCommand_Answers204AndConforms()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        await rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, "DELETE /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task DeleteGlobalApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGlobalApplicationCommandAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /applications/{application_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task CreateGuildApplicationCommandAsync_EveryKindOfOption_ReturnsItAndConformsToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            EveryKindOfOption(),
            cancellationToken: Ct
        );

        Assert.Equal(guild.Id, command.GuildId);
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task CreateGuildApplicationCommandAsync_GuildTheBotIsNotIn_Returns50001WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(
                discord.ApplicationId,
                elsewhere.Id,
                new SlashCommandProperties("greet", "d"),
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "POST /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task GetGuildApplicationCommandsAsync_SeveralCommands_ReturnsThemAndConformsToTheListOfApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, EveryKindOfOption(), cancellationToken: Ct);

        var commands = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);

        Assert.Equal(["everything"], commands.Select(c => c.Name));
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task GetGuildApplicationCommandsAsync_UnknownGuild_Returns50001WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        // Observed (UR-001): a guild that does not exist answers 403 50001 on a command route.
        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_SeveralCommands_ReturnsThemAndConformsToTheListOfApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGuildApplicationCommandsAsync(
            discord.ApplicationId,
            guild.Id,
            [EveryKindOfOption(), WithSubcommands(), new MessageCommandProperties("Report")],
            cancellationToken: Ct
        );

        Assert.Equal(["everything", "settings", "Report"], commands.Select(c => c.Name));
        ContractAssert.Conforms(discord, "PUT /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_DuplicateNames_Returns50035WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(
                discord.ApplicationId,
                guild.Id,
                [new SlashCommandProperties("same", "one"), new SlashCommandProperties("same", "two")],
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PUT /applications/{application_id}/guilds/{guild_id}/commands");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task GetGuildApplicationCommandAsync_ExistingCommand_ReturnsItAndConformsToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            EveryKindOfOption(),
            cancellationToken: Ct
        );

        var command = await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal(created.Id, command.Id);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task GetGuildApplicationCommandAsync_InstalledWithoutBot_ReturnsItAndConformsToApplicationCommandResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        guild.InstallApplication();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            EveryKindOfOption(),
            cancellationToken: Ct
        );

        var command = await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        Assert.Equal((created.Id, guild.Id), (command.Id, command.GuildId));
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task GetGuildApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, 424242, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task ModifyGuildApplicationCommandAsync_Description_ReturnsTheCommandAndConformsToApplicationCommandResponse()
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

        Assert.Equal("Say hi", modified.Description);
        ContractAssert.Conforms(discord, "PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task ModifyGuildApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, 424242, o => o.Nsfw = true, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    public async Task DeleteGuildApplicationCommandAsync_ExistingCommand_Answers204AndConforms()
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

        await rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, "DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("10063")]
    public async Task DeleteGuildApplicationCommandAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.DeleteGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, 424242, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "DELETE /applications/{application_id}/guilds/{guild_id}/commands/{command_id}");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/permissions")]
    public async Task GetApplicationCommandsGuildPermissionsAsync_ArrangedOverwrites_ReturnsThemAndConformsToTheListOfCommandPermissionsResponse()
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
        guild.SetCommandPermissions(
            command.Id,
            [new ApplicationCommandGuildPermissionProperties(alice, ApplicationCommandGuildPermissionType.User, true)]
        );

        var all = await rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);

        Assert.Equal(command.Id, Assert.Single(all).CommandId);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/permissions");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/permissions")]
    [Parity("50001")]
    public async Task GetApplicationCommandsGuildPermissionsAsync_UnknownGuild_Returns50001WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandsGuildPermissionsAsync(discord.ApplicationId, 424242, cancellationToken: Ct)
        );

        Assert.Equal(50001, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/permissions");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions")]
    public async Task GetApplicationCommandGuildPermissionsAsync_ArrangedOverwrites_ReturnsThemAndConformsToCommandPermissionsResponse()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var command = await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );
        guild.SetCommandPermissions(
            command.Id,
            [
                new ApplicationCommandGuildPermissionProperties(general.Id, ApplicationCommandGuildPermissionType.Channel, false),
                new ApplicationCommandGuildPermissionProperties(guild.Id, ApplicationCommandGuildPermissionType.Role, true),
            ]
        );

        var permissions = await rest.GetApplicationCommandGuildPermissionsAsync(
            discord.ApplicationId,
            guild.Id,
            command.Id,
            cancellationToken: Ct
        );

        Assert.Equal(2, permissions.Permissions.Count);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions");
    }

    [Fact]
    [Parity("GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions")]
    [Parity("10063")]
    public async Task GetApplicationCommandGuildPermissionsAsync_UnknownCommand_Returns10063WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetApplicationCommandGuildPermissionsAsync(discord.ApplicationId, guild.Id, 424242, cancellationToken: Ct)
        );

        Assert.Equal(10063, exception.Error!.Code);
        ContractAssert.Conforms(discord, "GET /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions");
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions")]
    [Parity("20001")]
    public async Task OverwriteApplicationCommandGuildPermissionsAsync_BotToken_Returns403WithTheDiscordErrorEnvelope()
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
        ContractAssert.Conforms(discord, "PUT /applications/{application_id}/guilds/{guild_id}/commands/{command_id}/permissions");
    }
}
