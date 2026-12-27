using System.Net;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// <c>BuildAsync</c> of the harness (M2-08, ADR 0008, § 1 and 3): one NetCord <see cref="ApplicationCommandServiceManager"/> registers every application
/// command service in one request, globally or in one guild; the builder is used once; the harness owns and disposes its client.
/// </summary>
public sealed class ServicesRegistrationTests
{
    private const string GlobalCommands = "PUT /applications/{application_id}/commands";
    private const string GuildCommands = "PUT /applications/{application_id}/guilds/{guild_id}/commands";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandService<SlashCommandContext> Slash()
    {
        var service = new ApplicationCommandService<SlashCommandContext>();
        service.AddModule<SlashModule>();
        return service;
    }

    private static ApplicationCommandService<UserCommandContext> Users()
    {
        var service = new ApplicationCommandService<UserCommandContext>();
        service.AddModule<UserModule>();
        return service;
    }

    [Fact]
    [Parity("services:register-commands")]
    [Parity("harness:application-commands-registration")]
    public async Task BuildAsync_TwoServices_RegistersEveryCommandGloballyInOneRequest()
    {
        await using var discord = FakeDiscord.Create();

        await using var bot = await discord.Services().AddApplicationCommands(Slash()).AddApplicationCommands(Users()).BuildAsync(Ct);

        discord.Recorded.ShouldHaveRequestedOnce(GlobalCommands);
        using var rest = discord.CreateRestClient();
        var registered = await rest.GetGlobalApplicationCommandsAsync(discord.ApplicationId, cancellationToken: Ct);
        Assert.Contains(registered, c => c.Name == "ping" && c.Type == ApplicationCommandType.ChatInput);
        Assert.Contains(registered, c => c.Name == "Inspect" && c.Type == ApplicationCommandType.User);
        Assert.Equal(Slash().GetCommands().Count + 1, registered.Count);
    }

    [Fact]
    [Parity("services:register-commands")]
    public async Task BuildAsync_RegisterCommandsInGuild_RegistersInThatGuildOnly()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");

        await using var bot = await discord.Services().RegisterCommandsInGuild(guild.Id).AddApplicationCommands(Slash()).BuildAsync(Ct);

        discord.Recorded.ShouldHaveRequestedOnce(GuildCommands, r =>
            r.Path == $"/applications/{discord.ApplicationId}/guilds/{guild.Id}/commands"
        );
        discord.Recorded.ShouldNotHaveRequested(GlobalCommands);
        using var rest = discord.CreateRestClient();
        var registered = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        var whoami = registered.Single(c => c.Name == "whoami");

        // The interaction carries the ID of the guild command (data.id), which NetCord's ID storage would need.
        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whoami", alice, general), Ct);
        Assert.EndsWith($"command {whoami.Id}", result.Interaction.Response!.Content, StringComparison.Ordinal);
    }

    [Fact]
    [Parity("services:register-commands")]
    [Parity("50001")]
    public async Task BuildAsync_GuildTheBotIsNotIn_PropagatesThe50001RestException()
    {
        await using var discord = FakeDiscord.Create();
        var elsewhere = discord.Seed.Guild("Elsewhere", withBot: false);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            discord.Services().RegisterCommandsInGuild(elsewhere.Id).AddApplicationCommands(Slash()).BuildAsync(Ct)
        );

        Assert.Equal((HttpStatusCode.Forbidden, 50001), (exception.StatusCode, exception.Error!.Code));
    }

    [Fact]
    [Parity("services:register-commands")]
    public async Task BuildAsync_GuildWhereTheApplicationIsInstalledWithoutTheBot_RegistersAndRunsTheGuildCommand()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Installed", withBot: false);
        guild.InstallApplication();
        var lobby = guild.TextChannel("lobby").Id;
        var alice = guild.Member("alice");

        await using var bot = await discord.Services().RegisterCommandsInGuild(guild.Id).AddApplicationCommands(Slash()).BuildAsync(Ct);

        discord.Recorded.ShouldHaveRequestedOnce(GuildCommands, r =>
            r.Path == $"/applications/{discord.ApplicationId}/guilds/{guild.Id}/commands"
        );
        using var rest = discord.CreateRestClient();
        var registered = await rest.GetGuildApplicationCommandsAsync(discord.ApplicationId, guild.Id, cancellationToken: Ct);
        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("whoami", alice, lobby), Ct);
        Assert.EndsWith(
            $"command {registered.Single(c => c.Name == "whoami").Id}",
            result.Interaction.Response!.Content,
            StringComparison.Ordinal
        );
    }

    [Fact]
    [Parity("services:register-commands")]
    public async Task BuildAsync_RecordsTheRegistrationBeforeTheTestRequests()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        Assert.Equal(
            [GlobalCommands, "POST /interactions/{interaction_id}/{interaction_token}/callback"],
            discord.Recorded.Requests.Select(r => $"{r.Method} {r.RouteTemplate}")
        );
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task BuildAsync_NoService_ThrowsInvalidOperationExceptionAndSendsNothing()
    {
        await using var discord = FakeDiscord.Create();

        await Assert.ThrowsAsync<InvalidOperationException>(() => discord.Services().BuildAsync(Ct));

        Assert.Empty(discord.Recorded.Requests);
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task BuildAsync_BuilderUsedTwice_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var builder = discord.Services().AddApplicationCommands(Slash());
        await using var bot = await builder.BuildAsync(Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => builder.BuildAsync(Ct));
        Assert.Throws<InvalidOperationException>(() => builder.AddApplicationCommands(Users()));
        Assert.Throws<InvalidOperationException>(() => builder.RegisterCommandsInGuild(1));
        Assert.Throws<InvalidOperationException>(() => builder.UseServices(new FlatServiceProvider()));
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task BuildAsync_DisposedFake_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        var builder = discord.Services().AddApplicationCommands(Slash());
        await discord.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => builder.BuildAsync(Ct));
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task Services_EachCall_ReturnsANewBuilder()
    {
        await using var discord = FakeDiscord.Create();

        Assert.NotSame(discord.Services(), discord.Services());
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task DisposeAsync_Twice_IsIdempotentAndLaterExecutionsThrowObjectDisposedException()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general").Id;
        var alice = guild.Member("alice");
        var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        await bot.DisposeAsync();
        await bot.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct)
        );

        // The fake stays usable: the harness disposed its own client only.
        await using var other = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);
        var result = await other.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);
        Assert.Equal("Pong!", result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:lifecycle")]
    public async Task ExecuteAsync_NullRequest_ThrowsArgumentNullException()
    {
        await using var discord = FakeDiscord.Create();
        await using var bot = await discord.Services().AddApplicationCommands(Slash()).BuildAsync(Ct);

        await Assert.ThrowsAsync<ArgumentNullException>(() => bot.ExecuteAsync(null!, Ct));
    }
}
