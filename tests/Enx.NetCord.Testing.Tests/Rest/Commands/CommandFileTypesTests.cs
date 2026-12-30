using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// The <c>file_types</c> of an <c>ATTACHMENT</c> command option, judged by every route that writes a command with the rule of a file upload of a
/// modal (<c>reference.mdx</c>, "File Type Filtering"). The codes and the case of the group names are hypotheses (UR-234).
/// </summary>
public sealed class CommandFileTypesTests
{
    private const string Create = "POST /applications/{application_id}/commands";
    private const string Overwrite = "PUT /applications/{application_id}/commands";
    private const string Patch = "PATCH /applications/{application_id}/commands/{command_id}";
    private const string GuildCreate = "POST /applications/{application_id}/guilds/{guild_id}/commands";
    private const string GuildOverwrite = "PUT /applications/{application_id}/guilds/{guild_id}/commands";
    private const string GuildPatch = "PATCH /applications/{application_id}/guilds/{guild_id}/commands/{command_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandOptionProperties Attachment(params string[] fileTypes) =>
        new(ApplicationCommandOptionType.Attachment, "file", "A file") { FileTypes = fileTypes };

    private static SlashCommandProperties Upload(params ApplicationCommandOptionProperties[] options) =>
        new("upload", "Uploads") { Options = options };

    // Writes a command with these options through one of the six routes; a PATCH changes a command created without any.
    private static async Task<Func<Task>> WriteAsync(
        FakeDiscord discord,
        RestClient rest,
        string route,
        ulong guild,
        ApplicationCommandOptionProperties[] options
    )
    {
        var application = discord.ApplicationId;
        switch (route)
        {
            case Create:
                return () => rest.CreateGlobalApplicationCommandAsync(application, Upload(options), cancellationToken: Ct);
            case Overwrite:
                return () => rest.BulkOverwriteGlobalApplicationCommandsAsync(application, [Upload(options)], cancellationToken: Ct);
            case Patch:
                var global = await rest.CreateGlobalApplicationCommandAsync(application, Upload(), cancellationToken: Ct);
                return () =>
                    rest.ModifyGlobalApplicationCommandAsync(application, global.Id, c => c.Options = options, cancellationToken: Ct);
            case GuildCreate:
                return () => rest.CreateGuildApplicationCommandAsync(application, guild, Upload(options), cancellationToken: Ct);
            case GuildOverwrite:
                return () => rest.BulkOverwriteGuildApplicationCommandsAsync(application, guild, [Upload(options)], cancellationToken: Ct);
            default:
                var local = await rest.CreateGuildApplicationCommandAsync(application, guild, Upload(), cancellationToken: Ct);
                return () =>
                    rest.ModifyGuildApplicationCommandAsync(application, guild, local.Id, c => c.Options = options, cancellationToken: Ct);
        }
    }

    [Theory]
    [Parity(Create)]
    [Parity(Overwrite)]
    [Parity(Patch)]
    [Parity(GuildCreate)]
    [Parity(GuildOverwrite)]
    [Parity(GuildPatch)]
    [Parity("50035")]
    [InlineData(Create)]
    [InlineData(Overwrite)]
    [InlineData(Patch)]
    [InlineData(GuildCreate)]
    [InlineData(GuildOverwrite)]
    [InlineData(GuildPatch)]
    public async Task RegisterCommand_FileTypeThatIsNeitherAGroupNorAnExtension_Returns50035AtTheValue(string route)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test").Id;
        var write = await WriteAsync(discord, rest, route, guild, [Attachment(".png", "pdf")]);

        var exception = await Assert.ThrowsAsync<RestException>(write);

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        // A bulk overwrite indexes the errors by command.
        string[] path = route is Overwrite or GuildOverwrite
            ? ["0", "options", "0", "file_types", "1"]
            : ["options", "0", "file_types", "1"];
        var error = Assert.Single(FieldErrors(exception, path));
        Assert.Equal("FILE_TYPE_INVALID", error.Code);
        Assert.Equal("Value must be one of ('image', 'video', 'audio') or a dot-prefixed extension.", error.Message);
        // Nothing was written in either scope: no command, or the one the PATCH targeted without its new options.
        var global = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.All(global, command => Assert.Empty(command.Options ?? []));
        Assert.Equal(route == Patch ? 1 : 0, global.Count);
        var local = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild, cancellationToken: Ct);
        Assert.All(local, command => Assert.Empty(command.Options ?? []));
        Assert.Equal(route == GuildPatch ? 1 : 0, local.Count);
    }

    [Theory]
    [Parity(Create)]
    [Parity("50035")]
    [InlineData("Image", "file_types.0", "FILE_TYPE_INVALID")]
    [InlineData("pdf", "file_types.0", "FILE_TYPE_INVALID")]
    [InlineData(".", "file_types.0", "FILE_TYPE_INVALID")]
    [InlineData("", "file_types.0", "BASE_TYPE_BAD_LENGTH")]
    [InlineData(".abcdefghijklmnop", "file_types.0", "BASE_TYPE_BAD_LENGTH")]
    [InlineData(".pdf .PDF", "file_types", "BASE_TYPE_ARRAY_UNIQUE")]
    [InlineData(".a .b .c .d .e .f .g .h .i .j .k", "file_types", "BASE_TYPE_MAX_LENGTH")]
    public async Task CreateGlobalApplicationCommandAsync_InvalidFileTypes_Returns50035(string fileTypes, string field, string code)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Upload(Attachment(fileTypes.Split(' '))), cancellationToken: Ct)
        );

        Assert.Equal(code, Assert.Single(FieldErrors(exception, ["options", "0", .. field.Split('.')])).Code);
    }

    [Fact]
    [Parity(Create)]
    [Parity("50035")]
    public async Task CreateGlobalApplicationCommandAsync_InvalidFileTypesInASubcommandAndAGroup_ReportsEachAtItsPath()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var command = Upload(
            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "one", "One")
            {
                Options = [Attachment("Video")],
            },
            new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommandGroup, "many", "Many")
            {
                Options =
                [
                    new ApplicationCommandOptionProperties(ApplicationCommandOptionType.SubCommand, "two", "Two")
                    {
                        Options = [Attachment("audio", "mp3")],
                    },
                ],
            }
        );

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, command, cancellationToken: Ct)
        );

        var inSubcommand = FieldErrors(exception, "options", "0", "options", "0", "file_types", "0");
        var inGroup = FieldErrors(exception, "options", "1", "options", "0", "options", "0", "file_types", "1");
        Assert.Equal("FILE_TYPE_INVALID", Assert.Single(inSubcommand).Code);
        Assert.Equal("FILE_TYPE_INVALID", Assert.Single(inGroup).Code);
    }

    [Fact]
    [Parity(Create)]
    public async Task CreateGlobalApplicationCommandAsync_GroupsAndExtensions_AreKeptInLowerCase()
    {
        // reference.mdx, "File Type Filtering": "Extensions are case-insensitive and are normalized to lowercase".
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        string[] ten = ["image", "video", "audio", ".PDF", ".Tar.GZ", ".abcdefghijklmno", ".a", ".b", ".c", ".d"];
        string[] kept = ["image", "video", "audio", ".pdf", ".tar.gz", ".abcdefghijklmno", ".a", ".b", ".c", ".d"];

        var created = await rest.CreateGlobalApplicationCommandAsync(discord.ApplicationId, Upload(Attachment(ten)), cancellationToken: Ct);
        var read = await rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, created.Id, cancellationToken: Ct);

        Assert.Equal(kept, Assert.Single(created.Options!).FileTypes);
        Assert.Equal(kept, Assert.Single(read.Options!).FileTypes);
    }

    [Theory]
    [Parity(Create)]
    [Parity(Overwrite)]
    [Parity(Patch)]
    [Parity(GuildCreate)]
    [Parity(GuildOverwrite)]
    [Parity(GuildPatch)]
    [InlineData(Create)]
    [InlineData(Overwrite)]
    [InlineData(Patch)]
    [InlineData(GuildCreate)]
    [InlineData(GuildOverwrite)]
    [InlineData(GuildPatch)]
    public async Task RegisterCommand_UpperCaseExtension_IsReadBackInLowerCase(string route)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test").Id;
        var write = await WriteAsync(discord, rest, route, guild, [Attachment(".PNG")]);

        await write();

        var commands = route is GuildCreate or GuildOverwrite or GuildPatch
            ? await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild, cancellationToken: Ct)
            : (IReadOnlyList<ApplicationCommand>)await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal([".png"], Assert.Single(Assert.Single(commands).Options!).FileTypes);
    }

    [Fact]
    [Parity(Create)]
    [Parity(Overwrite)]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_SameExtensionInAnotherCase_KeepsTheVersion()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            Upload(Attachment(".PNG")),
            cancellationToken: Ct
        );

        var overwritten = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [Upload(Attachment(".png"))],
            cancellationToken: Ct
        );

        var command = Assert.Single(overwritten);
        Assert.Equal((created.Id, created.Version), (command.Id, command.Version));
    }
}
