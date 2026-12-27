using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Commands;

/// <summary>
/// <c>PUT …/commands</c> (M2-07), the call <c>ApplicationCommandServiceManager.RegisterCommandsAsync</c> makes: the registry of a scope is replaced,
/// the answer follows the order received, a command that is named again keeps its ID, and the whole list is checked before anything is written.
/// </summary>
public sealed class BulkOverwriteCommandsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_FreshApplication_ReturnsTheCommandsInTheOrderReceived()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("zeta", "z"), new UserCommandProperties("Alpha"), new SlashCommandProperties("beta", "b")],
            cancellationToken: Ct
        );

        var request = discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
        Assert.Equal(HttpStatusCode.OK, request.StatusCode);
        Assert.Equal(["zeta", "Alpha", "beta"], commands.Select(c => c.Name));
        Assert.Equal(3, commands.Select(c => c.Id).Distinct().Count());
        var listed = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(["zeta", "Alpha", "beta"], listed.Select(c => c.Name));
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_SecondOverwrite_KeepsIdsOfSameNameAndTypeAndDropsTheOthers()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var first = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [
                new SlashCommandProperties("keep", "kept"),
                new SlashCommandProperties("drop", "dropped"),
                new SlashCommandProperties("change", "before"),
            ],
            cancellationToken: Ct
        );

        var second = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [
                new SlashCommandProperties("change", "after"),
                new SlashCommandProperties("fresh", "new"),
                new SlashCommandProperties("keep", "kept"),
            ],
            cancellationToken: Ct
        );

        Assert.Equal(["change", "fresh", "keep"], second.Select(c => c.Name));
        Assert.Equal(first[2].Id, second[0].Id);
        Assert.Equal(first[0].Id, second[2].Id);
        Assert.DoesNotContain(second, c => c.Id == first[1].Id);
        Assert.NotEqual(first[2].Version, second[0].Version);
        Assert.Equal(first[0].Version, second[2].Version);
        Assert.Equal(
            ["change", "fresh", "keep"],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Name)
        );
        var dropped = await Assert.ThrowsAsync<RestException>(() =>
            rest.GetGlobalApplicationCommandAsync(discord.ApplicationId, first[1].Id, cancellationToken: Ct)
        );
        Assert.Equal(10063, dropped.Error!.Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_EmptyList_ClearsTheScope()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("greet", "Say hello"),
            cancellationToken: Ct
        );

        var commands = await rest.BulkOverwriteGlobalApplicationCommandsAsync(discord.ApplicationId, [], cancellationToken: Ct);

        Assert.Empty(commands);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_GuildCommandsExist_LeavesThemAlone()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        await rest.CreateGuildApplicationCommandAsync(
            discord.ApplicationId,
            guild.Id,
            new SlashCommandProperties("local", "l"),
            cancellationToken: Ct
        );

        await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("global", "g")],
            cancellationToken: Ct
        );

        Assert.Equal(
            ["local"],
            (await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct)).Select(c => c.Name)
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("30032")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_MoreThanTheLimitOfOneType_Returns30032AndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("existing", "e"),
            cancellationToken: Ct
        );

        var tooMany = Enumerable
            .Range(0, 101)
            .Select(i => (ApplicationCommandProperties)new SlashCommandProperties($"cmd{i}", "d"))
            .ToArray();
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(discord.ApplicationId, tooMany, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 30032), (exception.StatusCode, exception.Error!.Code));
        Assert.Equal(
            ["existing"],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Name)
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_OneHundredSlashCommands_IsAccepted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var commands = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            Enumerable.Range(0, 100).Select(i => (ApplicationCommandProperties)new SlashCommandProperties($"cmd{i}", "d")),
            cancellationToken: Ct
        );

        Assert.Equal(100, commands.Count);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_TwoEntriesWithTheSameTypeAndName_Returns50035OnTheSecond()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(
                discord.ApplicationId,
                [
                    new SlashCommandProperties("greet", "one"),
                    new SlashCommandProperties("other", "o"),
                    new SlashCommandProperties("greet", "two"),
                ],
                cancellationToken: Ct
            )
        );

        Assert.Equal("APPLICATION_COMMAND_NAME_ALREADY_EXISTS", Assert.Single(FieldErrors(exception, "2", "name")).Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_SeveralInvalidEntries_ReportsEachByIndex()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGlobalApplicationCommandsAsync(
                discord.ApplicationId,
                [
                    new SlashCommandProperties("fine", "ok"),
                    new SlashCommandProperties("Bad Name", "x"),
                    new SlashCommandProperties("empty", string.Empty),
                ],
                cancellationToken: Ct
            )
        );

        Assert.Equal("STRING_TYPE_REGEX", Assert.Single(FieldErrors(exception, "1", "name")).Code);
        Assert.Equal("BASE_TYPE_BAD_LENGTH", Assert.Single(FieldErrors(exception, "2", "description")).Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("50035")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_ABodyThatIsNotAnArray_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await rest.SendRequestAsync(
                HttpMethod.Put,
                new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
                $"/applications/{discord.ApplicationId}/commands",
                cancellationToken: Ct
            )
        );

        Assert.Equal("BASE_TYPE_BAD_TYPE", Assert.Single(FieldErrors(exception)).Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_EntryWithTheIdOfAnExistingCommand_RenamesThatCommand()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var created = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("old-name", "d"),
            cancellationToken: Ct
        );

        var body = $$"""[{"id":"{{created.Id}}","name":"new-name","description":"d"}]""";
        await rest.SendRequestAsync(
            HttpMethod.Put,
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            $"/applications/{discord.ApplicationId}/commands",
            cancellationToken: Ct
        );

        var listed = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        var only = Assert.Single(listed);
        Assert.Equal((created.Id, "new-name"), (only.Id, only.Name));
    }

    private static Task PutJsonAsync(RestClient rest, FakeDiscord discord, string json) =>
        rest.SendRequestAsync(
            HttpMethod.Put,
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            $"/applications/{discord.ApplicationId}/commands",
            cancellationToken: Ct
        );

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_IdOfACommandNamedLikeALaterEntry_MatchesByIdFirst()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var a = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("a", "d"),
            cancellationToken: Ct
        );

        // The first entry is named "a" like X, the second names X by id and renames it: matching does not depend on the order of the entries.
        await PutJsonAsync(rest, discord, $$"""[{"name":"a","description":"d"},{"id":"{{a.Id}}","name":"c","description":"d"}]""");

        var listed = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(["a", "c"], listed.Select(c => c.Name));
        Assert.NotEqual(a.Id, listed[0].Id);
        Assert.Equal(a.Id, listed[1].Id);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_IdOfACommandOfAnotherType_IsNotMatched()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var user = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new UserCommandProperties("Inspect"),
            cancellationToken: Ct
        );

        await PutJsonAsync(rest, discord, $$"""[{"id":"{{user.Id}}","name":"renamed","description":"d"}]""");

        var only = Assert.Single(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
        Assert.Equal((ApplicationCommandType.ChatInput, "renamed"), (only.Type, only.Name));
        Assert.NotEqual(user.Id, only.Id);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_OnlyReordered_ReordersKeepsVersionsAndPublishesAFactPerMovedCommand()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var first = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("a", "d"), new SlashCommandProperties("b", "d"), new SlashCommandProperties("c", "d")],
            cancellationToken: Ct
        );
        using var subscription = discord.State.SubscribeGateway();

        var same = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("a", "d"), new SlashCommandProperties("b", "d"), new SlashCommandProperties("c", "d")],
            cancellationToken: Ct
        );
        Assert.Empty(Drain(subscription));

        var reordered = await rest.BulkOverwriteGlobalApplicationCommandsAsync(
            discord.ApplicationId,
            [new SlashCommandProperties("a", "d"), new SlashCommandProperties("c", "d"), new SlashCommandProperties("b", "d")],
            cancellationToken: Ct
        );

        Assert.Equal(first.Select(c => c.Version), same.Select(c => c.Version));
        Assert.Equal(["a", "c", "b"], reordered.Select(c => c.Name));
        Assert.Equal(first.Select(c => c.Version).Order(), reordered.Select(c => c.Version).Order());
        Assert.Equal(
            ["a", "c", "b"],
            (await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Select(c => c.Name)
        );
        var facts = Drain(subscription).OfType<ApplicationCommandUpdated>().ToList();
        Assert.Equal(["b", "c"], facts.Select(f => f.Command.Definition.Name).Order());
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    public async Task BulkOverwriteGlobalApplicationCommandsAsync_LocalizationsInAnotherKeyOrder_AreTheSameDefinition()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var first = await rest.CreateGlobalApplicationCommandAsync(
            discord.ApplicationId,
            new SlashCommandProperties("a", "d")
            {
                NameLocalizations = new Dictionary<string, string> { ["fr"] = "un", ["de"] = "eins" },
            },
            cancellationToken: Ct
        );

        await PutJsonAsync(rest, discord, """[{"name":"a","description":"d","name_localizations":{"de":"eins","fr":"un"}}]""");

        Assert.Equal(
            first.Version,
            Assert.Single(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct)).Version
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_TwoOverwrites_ReturnsTheListInOrderAndKeepsIds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var first = await rest.BulkOverwriteGuildApplicationCommandsAsync(
            discord.ApplicationId,
            guild.Id,
            [new SlashCommandProperties("b", "b"), new SlashCommandProperties("a", "a")],
            cancellationToken: Ct
        );
        var second = await rest.BulkOverwriteGuildApplicationCommandsAsync(
            discord.ApplicationId,
            guild.Id,
            [new SlashCommandProperties("a", "a2"), new SlashCommandProperties("b", "b")],
            cancellationToken: Ct
        );

        Assert.Equal(["b", "a"], first.Select(c => c.Name));
        Assert.Equal(["a", "b"], second.Select(c => c.Name));
        Assert.Equal((first[1].Id, first[0].Id), (second[0].Id, second[1].Id));
        Assert.All(second, c => Assert.Equal(guild.Id, c.GuildId));
        Assert.Equal(
            ["a", "b"],
            (await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct)).Select(c => c.Name)
        );
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("10004")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_UnknownGuild_Returns10004()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(
                discord.ApplicationId,
                424242,
                [new SlashCommandProperties("a", "a")],
                cancellationToken: Ct
            )
        );

        Assert.Equal(10004, exception.Error!.Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("50001")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_GuildTheBotIsNotIn_Returns50001AndWritesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(
                discord.ApplicationId,
                elsewhere.Id,
                [new SlashCommandProperties("a", "a")],
                cancellationToken: Ct
            )
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
        Assert.Empty(discord.State.ListApplicationCommands(StateCaller.Fixture, discord.ApplicationId, elsewhere.Id).Value);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("30032")]
    public async Task BulkOverwriteGuildApplicationCommandsAsync_SixteenUserCommands_Returns30032()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.BulkOverwriteGuildApplicationCommandsAsync(
                discord.ApplicationId,
                guild.Id,
                Enumerable.Range(0, 16).Select(i => (ApplicationCommandProperties)new UserCommandProperties($"user {i}")),
                cancellationToken: Ct
            )
        );

        Assert.Equal(30032, exception.Error!.Code);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/commands")]
    [Parity("harness:application-commands-registration")]
    public async Task RegisterCommandsAsync_ApplicationCommandServiceManager_RegistersEveryModuleCommandWithOnePut()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var service = new ApplicationCommandService<ApplicationCommandContext>();
        service.AddModule<RegistrationModule>();
        var manager = new ApplicationCommandServiceManager();
        manager.AddService(service);

        var registered = await manager.RegisterCommandsAsync(rest, discord.ApplicationId, cancellationToken: Ct);

        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/commands");
        Assert.Equal(["echo", "inspect", "report"], registered.Select(c => c.Name).Order());
        var stored = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Equal(registered.OrderBy(c => c.Name).Select(c => c.Id), stored.OrderBy(c => c.Name).Select(c => c.Id));
        var echo = Assert.Single(stored, c => c.Name == "echo");
        Assert.Equal(["text"], echo.Options.Select(o => o.Name));
        Assert.True(echo.Options[0].Required);
    }

    [Fact]
    [Parity("PUT /applications/{application_id}/guilds/{guild_id}/commands")]
    [Parity("harness:application-commands-registration")]
    public async Task RegisterCommandsAsync_ForAGuild_RegistersInThatGuildOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();
        var service = new ApplicationCommandService<ApplicationCommandContext>();
        service.AddModule<RegistrationModule>();
        var manager = new ApplicationCommandServiceManager();
        manager.AddService(service);

        await manager.RegisterCommandsAsync(rest, discord.ApplicationId, guild.Id, cancellationToken: Ct);

        discord.Recorded.ShouldHaveRequestedOnce("PUT /applications/{application_id}/guilds/{guild_id}/commands");
        Assert.Equal(3, (await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct)).Count);
        Assert.Empty(await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct));
    }

    public sealed class RegistrationModule : ApplicationCommandModule<ApplicationCommandContext>
    {
        [SlashCommand("echo", "Repeat a text")]
        public Task EchoAsync([SlashCommandParameter(Description = "What to repeat")] string text) => Task.CompletedTask;

        [UserCommand("inspect")]
        public Task InspectAsync(User user) => Task.CompletedTask;

        [MessageCommand("report")]
        public Task ReportAsync(RestMessage message) => Task.CompletedTask;
    }
}
