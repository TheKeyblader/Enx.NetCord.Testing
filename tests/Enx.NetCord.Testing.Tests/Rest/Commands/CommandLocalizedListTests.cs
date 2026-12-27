using System.Text.Json;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// "Retrieving localized commands" (M2-07B, <c>application-commands.mdx</c>): the two list routes write <c>name_localized</c> and
/// <c>description_localized</c> for the requester's locale (<c>X-Discord-Locale</c>, then <c>Accept-Language</c>) instead of the full dictionaries, which
/// <c>with_localizations=true</c> brings back. NetCord (at the pinned commit) has no <c>with_localizations</c> parameter and its models do not read
/// the <c>*_localized</c> fields: the query and the raw JSON are used where it cannot express them. Its <c>RestRequestProperties.Localization</c> sends
/// <c>Accept-Language</c>.
/// </summary>
public sealed class CommandLocalizedListTests
{
    private const string GlobalList = "GET /applications/{application_id}/commands";
    private const string GuildList = "GET /applications/{application_id}/guilds/{guild_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SlashCommandProperties Birthday() =>
        new("birthday", "Wish a friend a happy birthday")
        {
            NameLocalizations = new Dictionary<string, string> { ["zh-CN"] = "生日", ["fr"] = "anniversaire" },
            DescriptionLocalizations = new Dictionary<string, string>
            {
                ["zh-CN"] = "祝你朋友生日快乐",
                ["fr"] = "Souhaitez un bon anniversaire",
            },
            Options =
            [
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.Integer, "age", "Your friend's age")
                {
                    NameLocalizations = new Dictionary<string, string> { ["zh-CN"] = "岁数" },
                    DescriptionLocalizations = new Dictionary<string, string> { ["zh-CN"] = "你朋友的岁数" },
                },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "flavor", "Flavor")
                {
                    Choices =
                    [
                        new ApplicationCommandOptionChoiceProperties("Cake", "cake")
                        {
                            NameLocalizations = new Dictionary<string, string> { ["zh-CN"] = "蛋糕" },
                        },
                        new ApplicationCommandOptionChoiceProperties("Pie", "pie"),
                    ],
                },
            ],
        };

    private static RestRequestProperties? In(string? locale) => locale is null ? null : new RestRequestProperties { Localization = locale };

    private static async Task<JsonDocument> ListGlobalAsync(
        RestClient rest,
        FakeDiscord discord,
        string? query = null,
        string? locale = null
    ) =>
        await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Get,
                $"/applications/{discord.ApplicationId}/commands",
                query,
                properties: In(locale),
                cancellationToken: Ct
            ),
            Ct
        );

    private static bool Has(JsonElement element, string property) => element.TryGetProperty(property, out _);

    [Fact]
    [Parity(GlobalList)]
    public async Task GetGlobalApplicationCommandsAsync_LocaleSent_WritesTheLocalizedFieldsAndNoDictionaries()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        var commands = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, In("zh-CN"), Ct);

        Assert.Single(commands);
        using var json = await ListGlobalAsync(rest, discord, locale: "zh-CN");
        var command = json.RootElement[0];
        Assert.Equal("生日", command.GetProperty("name_localized").GetString());
        Assert.Equal("祝你朋友生日快乐", command.GetProperty("description_localized").GetString());
        Assert.False(Has(command, "name_localizations"));
        Assert.False(Has(command, "description_localizations"));
        var age = command.GetProperty("options")[0];
        Assert.Equal(
            ("岁数", "你朋友的岁数"),
            (age.GetProperty("name_localized").GetString(), age.GetProperty("description_localized").GetString())
        );
        Assert.False(Has(age, "name_localizations"));
        var flavor = command.GetProperty("options")[1];
        Assert.False(Has(flavor, "name_localized"));
        Assert.Equal("蛋糕", flavor.GetProperty("choices")[0].GetProperty("name_localized").GetString());
        Assert.False(Has(flavor.GetProperty("choices")[0], "name_localizations"));
        Assert.False(Has(flavor.GetProperty("choices")[1], "name_localized"));
    }

    [Fact]
    [Parity(GlobalList)]
    public async Task GetGlobalApplicationCommandsAsync_NoLocale_WritesNeitherTheLocalizedFieldsNorTheDictionaries()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        var commands = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);

        Assert.Null(Assert.Single(commands).NameLocalizations);
        using var json = await ListGlobalAsync(rest, discord);
        var command = json.RootElement[0];
        Assert.Equal("birthday", command.GetProperty("name").GetString());
        Assert.False(Has(command, "name_localized"));
        Assert.False(Has(command, "name_localizations"));
        Assert.False(Has(command, "description_localizations"));
        Assert.False(Has(command.GetProperty("options")[1].GetProperty("choices")[0], "name_localizations"));
    }

    [Fact]
    [Parity(GlobalList)]
    public async Task GetGlobalApplicationCommandsAsync_LocaleTheFieldDoesNotTranslate_WritesNoLocalizedField()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        using var json = await ListGlobalAsync(rest, discord, locale: "de");

        Assert.False(Has(json.RootElement[0], "name_localized"));
        Assert.False(Has(json.RootElement[0], "description_localized"));
    }

    [Theory]
    [Parity(GlobalList)]
    [InlineData("zh-cn")]
    [InlineData("ZH-CN")]
    public async Task GetGlobalApplicationCommandsAsync_LocaleInAnotherCase_StillMatches(string locale)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        using var json = await ListGlobalAsync(rest, discord, locale: locale);

        Assert.Equal("生日", json.RootElement[0].GetProperty("name_localized").GetString());
    }

    [Theory]
    [Parity(GlobalList)]
    [InlineData("?with_localizations=true")]
    [InlineData("?with_localizations=True")]
    [InlineData("?with_localizations=1")]
    public async Task GetGlobalApplicationCommandsAsync_WithLocalizations_WritesTheDictionariesAndNoLocalizedField(string query)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        using var json = await ListGlobalAsync(rest, discord, query, locale: "zh-CN");

        var command = json.RootElement[0];
        Assert.Equal("生日", command.GetProperty("name_localizations").GetProperty("zh-CN").GetString());
        Assert.Equal("anniversaire", command.GetProperty("name_localizations").GetProperty("fr").GetString());
        Assert.Equal("祝你朋友生日快乐", command.GetProperty("description_localizations").GetProperty("zh-CN").GetString());
        Assert.False(Has(command, "name_localized"));
        Assert.False(Has(command, "description_localized"));
        var age = command.GetProperty("options")[0];
        Assert.Equal("岁数", age.GetProperty("name_localizations").GetProperty("zh-CN").GetString());
        Assert.False(Has(age, "name_localized"));
        Assert.Equal(
            "蛋糕",
            command.GetProperty("options")[1].GetProperty("choices")[0].GetProperty("name_localizations").GetProperty("zh-CN").GetString()
        );
    }

    [Fact]
    [Parity(GlobalList)]
    public async Task GetGlobalApplicationCommandsAsync_WithLocalizationsFalseAndALocale_BehavesAsWithoutTheQuery()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        using var json = await ListGlobalAsync(rest, discord, "?with_localizations=false", "fr");

        var command = json.RootElement[0];
        Assert.Equal("anniversaire", command.GetProperty("name_localized").GetString());
        Assert.False(Has(command, "name_localizations"));
    }

    [Fact]
    [Parity(GlobalList)]
    [Parity("50035")]
    public async Task GetGlobalApplicationCommandsAsync_WithLocalizationsThatIsNotABoolean_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => ListGlobalAsync(rest, discord, "?with_localizations=maybe"));

        // Extrapolated from GET /guilds/{id}?with_counts=maybe, observed on Discord on 2026-12-03 (UR-004, second run).
        Assert.Equal("BOOLEAN_TYPE_CONVERT", Assert.Single(FieldErrors(exception, "with_localizations")).Code);
    }

    [Fact]
    [Parity(GlobalList)]
    public async Task GetGlobalApplicationCommandAsync_LocaleSent_StillWritesTheDictionariesAndNoLocalizedField()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Birthday(), cancellationToken: Ct);

        var read = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, In("zh-CN"), Ct);

        Assert.Equal("生日", read.NameLocalizations!["zh-CN"]);
        var body = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.False(Has(body, "name_localized"));
        Assert.True(Has(body, "name_localizations"));
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_LocaleSent_StillWritesTheDictionaries()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGlobalApplicationCommandsAsync(discord.ApplicationId, [Birthday()], In("zh-CN"), Ct);

        Assert.Equal("anniversaire", Assert.Single(commands).NameLocalizations!["fr"]);
        Assert.False(Has(discord.Recorded.Requests[^1].ResponseBody!.Value[0], "name_localized"));
    }

    [Fact]
    [Parity(GuildList)]
    public async Task GetGuildApplicationCommandsAsync_LocaleSent_WritesTheLocalizedFieldsAndNoDictionaries()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, Birthday(), cancellationToken: Ct);

        var commands = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, In("fr"), Ct);

        Assert.Single(commands);
        var command = discord.Recorded.Requests[^1].ResponseBody!.Value[0];
        Assert.Equal("anniversaire", command.GetProperty("name_localized").GetString());
        Assert.Equal("Souhaitez un bon anniversaire", command.GetProperty("description_localized").GetString());
        Assert.False(Has(command, "name_localizations"));
        Assert.Equal(guild.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), command.GetProperty("guild_id").GetString());
    }

    [Fact]
    [Parity(GuildList)]
    public async Task GetGuildApplicationCommandsAsync_WithLocalizations_WritesTheDictionaries()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, Birthday(), cancellationToken: Ct);

        using var json = await ReadJsonAsync(
            rest.SendRequestAsync(
                HttpMethod.Get,
                $"/applications/{discord.ApplicationId}/guilds/{guild.Id}/commands",
                "?with_localizations=true",
                properties: In("fr"),
                cancellationToken: Ct
            ),
            Ct
        );

        Assert.Equal("anniversaire", json.RootElement[0].GetProperty("name_localizations").GetProperty("fr").GetString());
        Assert.False(Has(json.RootElement[0], "name_localized"));
    }

    // The header precedence and the quality values are not reachable through NetCord (its `Localization` writes one `Accept-Language` value and no
    // `X-Discord-Locale`), so these two send the request to the fake's handler themselves.
    [Theory]
    [Parity(GlobalList)]
    [InlineData("X-Discord-Locale", "zh-CN", "Accept-Language", "fr", "生日")]
    [InlineData("Accept-Language", "fr-FR;q=0.4, zh-CN;q=0.9, fr;q=0.2", null, null, "生日")]
    [InlineData("Accept-Language", "zh-TW, fr;q=0.9", null, null, null)]
    [InlineData("Accept-Language", "*", null, null, null)]
    [InlineData("Accept-Language", "fr,zh-CN", null, null, "anniversaire")]
    [InlineData("Accept-Language", "zh-CN;q=0, fr;q=0.5", null, null, "anniversaire")]
    [InlineData("Accept-Language", "zh-CN;q=2, fr;q=0.5", null, null, "anniversaire")]
    [InlineData("Accept-Language", "zh-CN;q=abc, fr;q=0.5", null, null, "anniversaire")]
    public async Task GetGlobalApplicationCommandsAsync_RawLocaleHeaders_ChooseTheLocaleDiscordDescribes(
        string header,
        string value,
        string? otherHeader,
        string? otherValue,
        string? expected
    )
    {
        using var harness = CreateRealRoutesHarness();
        using var rest = harness.CreateClient();
        await rest.CreateGlobalApplicationCommandAsync(RestTestHarness.BotId, Birthday(), cancellationToken: Ct);
        using var handler = new FakeRestRequestHandler(harness.Context);
        handler.AddDefaultHeader("Authorization", ["Bot " + RestTestHarness.BotRawToken]);
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://{RestPipelineContext.DefaultHostname}/api/v10/applications/{RestTestHarness.BotId}/commands"
        );
        request.Headers.TryAddWithoutValidation(header, value);
        if (otherHeader is not null)
        {
            request.Headers.TryAddWithoutValidation(otherHeader, otherValue);
        }

        using var response = await handler.SendAsync(request, Ct);

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(Ct), cancellationToken: Ct);
        var command = json.RootElement[0];
        Assert.Equal(expected, command.TryGetProperty("name_localized", out var localized) ? localized.GetString() : null);
    }
}
