using System.Net;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The structural validation of a command (M2-07, <c>50035</c>): names, descriptions, options, choices, bounds and the other fields of
/// <c>ApplicationCommandCreateRequest</c>. Most requests come from NetCord's own property types; what NetCord cannot send is written by hand.
/// </summary>
public sealed class CommandValidationTests
{
    private const string CreateRoute = "POST /applications/{application_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandOptionProperties Option(
        ApplicationCommandOptionType type,
        string name = "opt",
        bool required = false
    ) => new(type, name, "An option") { Required = required };

    private static async Task<RestException> CreateFailsAsync(FakeDiscord discord, ApplicationCommandProperties command)
    {
        using var rest = discord.CreateRestClient();
        return await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, command, cancellationToken: Ct)
        );
    }

    private static async Task<RestException> SendJsonFailsAsync(FakeDiscord discord, HttpMethod method, string json)
    {
        using var rest = discord.CreateRestClient();
        return await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                method,
                new StringContent(json, Encoding.UTF8, "application/json"),
                $"/applications/{discord.ApplicationId}/commands",
                cancellationToken: Ct
            )
        );
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData("Upper")]
    [InlineData("with space")]
    [InlineData("dot.name")]
    [InlineData("emoji😀")]
    public async Task CreateGlobalApplicationCommandAsync_SlashNameThatDoesNotMatchThePattern_Returns50035OnName(string name)
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(discord, new SlashCommandProperties(name, "A command"));

        var error = Assert.Single(FieldErrors(exception, "name"));
        Assert.Equal("STRING_TYPE_REGEX", error.Code);
    }

    [Theory]
    [Parity(CreateRoute)]
    [InlineData("snake_case")]
    [InlineData("kebab-case")]
    [InlineData("numéro1")]
    [InlineData("你好")]
    [InlineData("привет")]
    [InlineData("क्या")]
    public async Task CreateGlobalApplicationCommandAsync_SlashNameThatMatchesThePattern_IsAccepted(string name)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties(name, "A command"),
            cancellationToken: Ct
        );

        Assert.Equal(name, created.Name);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdefg")]
    public async Task CreateGlobalApplicationCommandAsync_NameOutsideOneToThirtyTwo_Returns50035BadLength(string name)
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(discord, new SlashCommandProperties(name, "A command"));

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "name")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_ContextMenuNameWithCapitalsAndSpaces_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var user = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new UserCommandProperties("Report User"),
            cancellationToken: Ct
        );
        var message = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new MessageCommandProperties("Pin This One"),
            cancellationToken: Ct
        );

        Assert.Equal(["Report User", "Pin This One"], new[] { user.Name, message.Name });
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData("")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task CreateGlobalApplicationCommandAsync_SlashDescriptionOutsideOneToOneHundred_Returns50035BadLength(string description)
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(discord, new SlashCommandProperties("greet", description));

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "description")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_SlashCommandWithoutDescriptionNorName_ReportsBothAsRequired()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(discord, HttpMethod.Post, "{}");

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "name")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "description")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_NullDescriptionOnASlashCommand_ReportsRequired()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(discord, HttpMethod.Post, """{"name":"greet","description":null}""");

        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(exception, "description")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_UnknownType_Returns50035Choices()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(discord, HttpMethod.Post, """{"name":"greet","description":"d","type":7}""");

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "type")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50109")]
    public async Task CreateGlobalApplicationCommandAsync_InvalidJson_Returns50109()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(discord, HttpMethod.Post, "{ not json");

        Assert.Equal((HttpStatusCode.BadRequest, 50109), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_NonNumericApplicationId_Returns50035OnTheRouteParameter()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                HttpMethod.Post,
                new StringContent("""{"name":"a","description":"d"}""", Encoding.UTF8, "application/json"),
                $"/applications/{"not-a-snowflake"}/commands",
                cancellationToken: Ct
            )
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "application_id")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_MoreThanTwentyFiveOptions_Returns50035OnOptions()
    {
        await using var discord = FakeDiscord.Create();
        var options = Enumerable.Range(0, 26).Select(i => Option(ApplicationCommandOptionType.String, $"opt{i}")).ToArray();

        var exception = await CreateFailsAsync(discord, new SlashCommandProperties("greet", "d") { Options = options });

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "options")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_RequiredOptionAfterAnOptionalOne_Returns50035OnThatOption()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    Option(ApplicationCommandOptionType.String, "first"),
                    Option(ApplicationCommandOptionType.String, "second", required: true),
                ],
            }
        );

        Assert.Equal(
            "APPLICATION_COMMAND_OPTIONS_REQUIRED_INVALID_ORDER",
            Assert.Single(FieldErrors(exception, "options", "1", "required")).Code
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_TwoOptionsWithTheSameName_Returns50035OnTheSecond()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d")
            {
                Options = [Option(ApplicationCommandOptionType.String, "same"), Option(ApplicationCommandOptionType.Integer, "same")],
            }
        );

        Assert.Single(FieldErrors(exception, "options", "1", "name"));
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_OptionNameWithACapital_Returns50035OnTheOptionName()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d") { Options = [Option(ApplicationCommandOptionType.String, "Bad")] }
        );

        Assert.Equal("STRING_TYPE_REGEX", Assert.Single(FieldErrors(exception, "options", "0", "name")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_MoreThanTwentyFiveChoices_Returns50035OnChoices()
    {
        await using var discord = FakeDiscord.Create();
        var choices = Enumerable.Range(0, 26).Select(i => new ApplicationCommandOptionChoiceProperties($"c{i}", $"v{i}")).ToArray();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "pick", "Pick") { Choices = choices },
                ],
            }
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "options", "0", "choices")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_ChoiceWithTheWrongValueType_Returns50035OnTheValue()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(
            discord,
            HttpMethod.Post,
            """
            {"name":"greet","description":"d","options":[{"type":4,"name":"n","description":"d","choices":[{"name":"one","value":"not a number"}]}]}
            """
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "options", "0", "choices", "0", "value")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_AutocompleteWithChoices_Returns50035OnAutocomplete()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "pick", "Pick")
                    {
                        Autocomplete = true,
                        Choices = [new ApplicationCommandOptionChoiceProperties("a", "a")],
                    },
                ],
            }
        );

        Assert.Single(FieldErrors(exception, "options", "0", "autocomplete"));
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData("min_length", -1, "NUMBER_TYPE_MIN")]
    [InlineData("min_length", 6001, "NUMBER_TYPE_MAX")]
    [InlineData("max_length", 0, "NUMBER_TYPE_MIN")]
    [InlineData("max_length", 6001, "NUMBER_TYPE_MAX")]
    public async Task CreateGlobalApplicationCommandAsync_StringLengthBoundOutOfRange_Returns50035(string field, int value, string code)
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(
            discord,
            HttpMethod.Post,
            $$"""
            {"name":"greet","description":"d","options":[{"type":3,"name":"s","description":"d","{{field}}":{{value}}}]}
            """
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, "options", "0", field)).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_BoundsAndLengthsAtTheirLimits_AreAcceptedAndReadBack()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("limits", "d")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "text", "d")
                    {
                        MinLength = 0,
                        MaxLength = 6000,
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Double, "ratio", "d")
                    {
                        MinValue = -0.5,
                        MaxValue = 1.5,
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Channel, "where", "d")
                    {
                        ChannelTypes = [ChannelType.TextGuildChannel, ChannelType.VoiceGuildChannel],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Attachment, "file", "d")
                    {
                        FileTypes = ["image", ".pdf"],
                    },
                ],
            },
            cancellationToken: Ct
        );

        Assert.Equal((0, 6000), (created.Options[0].MinLength, created.Options[0].MaxLength));
        Assert.Equal((-0.5, 1.5), (created.Options[1].MinValue, created.Options[1].MaxValue));
        Assert.Equal([ChannelType.TextGuildChannel, ChannelType.VoiceGuildChannel], created.Options[2].ChannelTypes);
        Assert.Equal(["image", ".pdf"], created.Options[3].FileTypes);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_IntegerBoundThatIsNotAnInteger_Returns50035()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(
            discord,
            HttpMethod.Post,
            """
            {"name":"greet","description":"d","options":[{"type":4,"name":"n","description":"d","min_value":1.5}]}
            """
        );

        Assert.Equal("NUMBER_TYPE_COERCE", Assert.Single(FieldErrors(exception, "options", "0", "min_value")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_SubcommandGroup_IsReadBackWithItsNestedOptions()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("settings", "Settings")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "channel", "Channel settings")
                    {
                        Options =
                        [
                            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "set", "Set it")
                            {
                                Options = [Option(ApplicationCommandOptionType.Channel, "target", required: true)],
                            },
                        ],
                    },
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "reset", "Reset"),
                ],
            },
            cancellationToken: Ct
        );

        var group = created.Options[0];
        Assert.Equal((ApplicationCommandOptionType.SubCommandGroup, "channel"), (group.Type, group.Name));
        var set = Assert.Single(group.Options!);
        Assert.Equal("target", Assert.Single(set.Options!).Name);
        Assert.Equal(ApplicationCommandOptionType.SubCommand, created.Options[1].Type);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_GroupInsideAGroup_Returns50035OnThatOptionType()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("settings", "Settings")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "outer", "Outer")
                    {
                        Options = [new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "inner", "Inner")],
                    },
                ],
            }
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "options", "0", "options", "0", "type")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_ValueOptionInsideASubcommandGroup_Returns50035OnThatOptionType()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("settings", "Settings")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "group", "Group")
                    {
                        Options = [Option(ApplicationCommandOptionType.String, "text")],
                    },
                ],
            }
        );

        var error = Assert.Single(FieldErrors(exception, "options", "0", "options", "0", "type"));
        Assert.Equal("BASE_TYPE_CHOICES", error.Code);

        // One value: printed as a tuple with a trailing comma (FormValidation.FormatChoices; M1-03C, hypothesis for this route).
        Assert.Equal("Value must be one of (1,).", error.Message);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_SubcommandMixedWithAValueOption_Returns50035OnOptions()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("settings", "Settings")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "sub", "Sub"),
                    Option(ApplicationCommandOptionType.String, "text"),
                ],
            }
        );

        Assert.Equal("APPLICATION_COMMAND_OPTIONS_TYPE_INVALID", Assert.Single(FieldErrors(exception, "options")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_LocalizationWithAnUnknownLocale_Returns50035OnThatLocale()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d") { NameLocalizations = new Dictionary<string, string> { ["xx-XX"] = "salut" } }
        );

        Assert.Equal("BASE_TYPE_CHOICES", Assert.Single(FieldErrors(exception, "name_localizations", "xx-XX")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_LocalizedNameTooLong_Returns50035OnThatLocale()
    {
        await using var discord = FakeDiscord.Create();

        var exception = await CreateFailsAsync(
            discord,
            new SlashCommandProperties("greet", "d") { NameLocalizations = new Dictionary<string, string> { ["fr"] = new string('a', 33) } }
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "name_localizations", "fr")).Code);
    }

    [Theory]
    [Parity(CreateRoute)]
    [Parity("50035")]
    [InlineData("""{"name":"a","description":"d","contexts":[3]}""", "contexts", "0")]
    [InlineData("""{"name":"a","description":"d","contexts":[]}""", "contexts", "")]
    [InlineData("""{"name":"a","description":"d","integration_types":[2]}""", "integration_types", "0")]
    [InlineData("""{"name":"a","description":"d","contexts":[0,0]}""", "contexts", "")]
    public async Task CreateGlobalApplicationCommandAsync_ContextsOrIntegrationTypesOutOfRange_Returns50035(
        string json,
        string field,
        string index
    )
    {
        await using var discord = FakeDiscord.Create();

        var exception = await SendJsonFailsAsync(discord, HttpMethod.Post, json);

        var path = index.Length == 0 ? new[] { field } : [field, index];
        Assert.Single(FieldErrors(exception, path));
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_ContextsIntegrationTypesAndDefaultPermissions_AreStoredAndReadBack()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("profile", "Your profile")
            {
                Contexts = [InteractionContextType.BotDMChannel, InteractionContextType.DMChannel],
                IntegrationTypes = [ApplicationIntegrationType.UserInstall],
                DefaultGuildPermissions = (Permissions)0,
            },
            cancellationToken: Ct
        );

        Assert.Equal([InteractionContextType.BotDMChannel, InteractionContextType.DMChannel], created.Contexts);
        Assert.Equal([ApplicationIntegrationType.UserInstall], created.IntegrationTypes);
        Assert.Equal((Permissions)0, created.DefaultGuildPermissions);
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_NoContextNorIntegrationType_DefaultsToEverywhereAndGuildInstall()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("hello", "Hello"),
            cancellationToken: Ct
        );

        Assert.Equal(
            [InteractionContextType.Guild, InteractionContextType.BotDMChannel, InteractionContextType.DMChannel],
            created.Contexts
        );
        Assert.Equal([ApplicationIntegrationType.GuildInstall], created.IntegrationTypes);
        Assert.Null(created.DefaultGuildPermissions);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    public async Task ModifyGlobalApplicationCommandAsync_NullsSentByHand_ClearLocalizationsOptionsAndPermissions()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d")
            {
                NameLocalizations = new Dictionary<string, string> { ["fr"] = "salut" },
                Options = [Option(ApplicationCommandOptionType.String)],
                DefaultGuildPermissions = Permissions.ManageGuild,
            },
            cancellationToken: Ct
        );

        await rest.SendRequestAsync(
            HttpMethod.Patch,
            new StringContent(
                """{"name_localizations":null,"options":null,"default_member_permissions":null}""",
                Encoding.UTF8,
                "application/json"
            ),
            $"/applications/{discord.ApplicationId}/commands/{created.Id}",
            cancellationToken: Ct
        );

        var read = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        Assert.Null(read.NameLocalizations);
        Assert.Empty(read.Options);
        Assert.Null(read.DefaultGuildPermissions);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_DescriptionTooLongOnASlashCommand_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                o => o.Description = new string('x', 101),
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "description")).Code);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_EmptyDescriptionOnASlashCommand_Returns50035FromTheState()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "d"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                o => o.Description = string.Empty,
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "description")).Code);
    }
}
