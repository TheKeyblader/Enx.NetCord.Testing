using System.Net;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The 8000 characters a command may count in all (M2-07B, <c>application-commands.mdx</c>, "Slash Commands"): name, description, options, choices
/// and their values, with only the longest localization of each field counted. The refusal is a <c>50035</c> on the command itself.
/// </summary>
public sealed class CommandSizeLimitTests
{
    private const string CreateRoute = "POST /applications/{application_id}/commands";
    private const string OverwriteRoute = "PUT /applications/{application_id}/commands";
    private const string PatchRoute = "PATCH /applications/{application_id}/commands/{command_id}";

    private static readonly string[] Locales =
    [
        "id",
        "da",
        "de",
        "en-GB",
        "en-US",
        "es-ES",
        "es-419",
        "fr",
        "hr",
        "it",
        "lt",
        "hu",
        "nl",
        "no",
        "pl",
        "pt-BR",
        "ro",
        "fi",
        "sv-SE",
        "vi",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 6 characters of names and descriptions, 25 choices of 100 + 100 in the first option, 14 of the same in the second and a last one of
    // `lastChoiceNameLength` + 97 characters: 8000 with a name of 97, one more per character added.
    private static SlashCommandProperties SizedCommand(
        int lastChoiceNameLength = 97,
        IReadOnlyDictionary<string, string>? nameLocalizations = null
    )
    {
        var first = Enumerable.Range(0, 25).Select(i => Choice($"{i:D3}".PadRight(100, 'x'), new string('v', 100)));
        var second = Enumerable
            .Range(0, 14)
            .Select(i => Choice($"s{i:D2}".PadRight(100, 'y'), new string('w', 100)))
            .Append(Choice("last".PadRight(lastChoiceNameLength, 'z'), new string('u', 97)));
        return new SlashCommandProperties("a", "d")
        {
            NameLocalizations = nameLocalizations,
            Options =
            [
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "o", "d") { Choices = first.ToArray() },
                new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "p", "d") { Choices = second.ToArray() },
            ],
        };
    }

    private static ApplicationCommandOptionChoiceProperties Choice(string name, string value) => new(name, value);

    // The error at the root of the body (`errors._errors`), which NetCord's typed tree does not give.
    private static JsonElement RootError(FakeDiscord discord) =>
        discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("errors").GetProperty("_errors")[0];

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_CommandOfExactlyEightThousandCharacters_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, SizedCommand(), cancellationToken: Ct);

        Assert.Equal(HttpStatusCode.Created, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal(2, created.Options.Count);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_CommandOfEightThousandAndOneCharacters_Returns50035AndCreatesNothing()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, SizedCommand(98), cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        var error = RootError(discord);
        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", error.GetProperty("code").GetString());
        Assert.Equal("Command exceeds maximum size (8000)", error.GetProperty("message").GetString());
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateGlobalApplicationCommandAsync_ManyLongLocalizationsOfTheSameLength_CountOncePerField()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var choices = Enumerable
            .Range(0, 25)
            .Select(i => new ApplicationCommandOptionChoiceProperties($"{i:D3}".PadRight(100, 'x'), new string('v', 100))
            {
                NameLocalizations = Locales.ToDictionary(locale => locale, _ => $"{i:D3}".PadRight(100, 'l')),
            })
            .ToArray();
        var command = new SlashCommandProperties("a", "d")
        {
            Options = [new ApplicationCommandOptionProperties(ApplicationCommandOptionType.String, "o", "d") { Choices = choices }],
        };

        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, command, cancellationToken: Ct);

        // Summed, the 20 localizations of 25 choices would be 50000 characters; counted by the longest, the command is 5004.
        Assert.Equal(25, created.Options[0].Choices!.Count);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_LocalizationLongerThanTheDefault_CountsInsteadOfTheDefault()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var equal = SizedCommand(nameLocalizations: new Dictionary<string, string> { ["fr"] = "b" });
        var longer = SizedCommand(nameLocalizations: new Dictionary<string, string> { ["fr"] = "bb" });

        await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, equal, cancellationToken: Ct);
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, longer, cancellationToken: Ct)
        );

        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", RootError(discord).GetProperty("code").GetString());
    }

    [Fact]
    [Parity("POST /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50035")]
    public async Task CreateGuildApplicationCommandAsync_CommandOfEightThousandAndOneCharacters_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, SizedCommand(98), cancellationToken: Ct)
        );

        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", RootError(discord).GetProperty("code").GetString());
        Assert.Empty(await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(OverwriteRoute)]
    [Parity("50035")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_OneEntryTooLarge_Returns50035OnThatEntryAndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("keep", "k"),
            cancellationToken: Ct
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(
                discord.ApplicationId,
                [new SlashCommandProperties("fine", "f"), SizedCommand(98)],
                cancellationToken: Ct
            )
        );

        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", Assert.Single(FieldErrors(exception, "1")).Code);
        Assert.Equal(
            ["keep"],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Name)
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_OneEntryTooLarge_Returns50035OnThatEntry()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, [SizedCommand(98)], cancellationToken: Ct)
        );

        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", Assert.Single(FieldErrors(exception, "0")).Code);
    }

    [Fact]
    [Parity(PatchRoute)]
    [Parity("50035")]
    public async Task ModifyGlobalApplicationCommandAsync_RenameThatMakesTheCommandTooLarge_Returns50035AndKeepsTheCommand()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, SizedCommand(), cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGlobalApplicationCommandAsync(
                discord.ApplicationId,
                created.Id,
                options => options.Name = "bb",
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal("APPLICATION_COMMAND_TOO_LARGE", RootError(discord).GetProperty("code").GetString());
        var read = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);
        Assert.Equal(("a", created.Version), (read.Name, read.Version));
    }

    [Fact]
    [Parity(PatchRoute)]
    public async Task ModifyGlobalApplicationCommandAsync_ChangeThatKeepsTheCommandWithinEightThousand_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, SizedCommand(96), cancellationToken: Ct);

        var modified = await rest.ModifyGlobalApplicationCommandAsync(
            discord.ApplicationId,
            created.Id,
            options => options.Name = "b",
            cancellationToken: Ct
        );

        Assert.Equal("b", modified.Name);
    }

    [Fact]
    [Parity("PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}")]
    [Parity("50035")]
    public async Task ModifyGuildApplicationCommandAsync_DescriptionThatMakesTheCommandTooLarge_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, SizedCommand(), cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyGuildApplicationCommandAsync(
                discord.ApplicationId,
                guild.Id,
                created.Id,
                options => options.Description = "dd",
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        Assert.Equal(
            "d",
            (await rest.GetGuildApplicationCommandAsync(discord.ApplicationId, guild.Id, created.Id, cancellationToken: Ct)).Description
        );
    }
}
