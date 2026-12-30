using System.Net;
using Enx.NetCord.Testing;
using Enx.NetCord.Testing.Services;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using SampleBot; // CommandModule of the sample bot
using Xunit;

// Exactly the usings the guide gives, in a namespace that imports nothing else of the repository.
namespace DocGuides;

public sealed class TextModule : CommandModule<CommandContext>
{
    [Command("add")]
    public string Add(int left, int right) => $"{left + right}";
}

/// <summary>Reports what the context of a slash command holds, for the claims of the guide about the two ways of running it.</summary>
public sealed class ContextProbeModule : ApplicationCommandModule<ApplicationCommandContext>
{
    [SlashCommand("context", "Reports the cached guilds and the guild of the context")]
    public string Report() => $"{Context.Client.Cache.Guilds.Count} cached, guild {Context.Guild?.Name}";
}

/// <summary>
/// The C# snippets of <c>docs/guides/05-services.md</c>, and the claims around them that no test of the library settles. This
/// project has no access to the internals of the libraries: what compiles here compiles for a reader.
/// </summary>
public sealed class ServicesGuideTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // "Exécution directe (par défaut)".
    [Fact]
    public async Task ExecuteAsync_DirectPath_RepliesPong()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general").Id;

        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<CommandModule>(); // the sample bot's module
        await using var bot = await discord.Services().AddApplicationCommands(commands).BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    // "Client connecté et interactions par dispatch", on the same setup.
    [Fact]
    public async Task ExecuteAsync_ConnectedClient_RepliesPong()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general").Id;
        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<CommandModule>();

        await using var bot = await discord.Services().AddApplicationCommands(commands).ConnectGateway().BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("ping", alice, general), Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    // "No gateway connection: the cache of the client is empty. Context.Guild is set all the same" / "comes from the cache of the client".
    [Theory]
    [InlineData(false, "0 cached, guild Test")]
    [InlineData(true, "1 cached, guild Test")]
    public async Task ExecuteAsync_DirectOrConnected_ContextGuildIsSet(bool connected, string expected)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general").Id;
        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<ContextProbeModule>();
        var builder = discord.Services().AddApplicationCommands(commands);
        if (connected)
        {
            builder.ConnectGateway();
        }

        await using var bot = await builder.BuildAsync(Ct);

        var result = await bot.ExecuteAsync(discord.Interactions.SlashCommand("context", alice, general), Ct);

        result.ShouldHaveSucceeded().ShouldHaveRespondedWithMessage(m => m.Content == expected);
    }

    // "Commandes texte", then the snippet of "Assertions sur les résultats".
    [Fact]
    public async Task WaitForCommandAsync_AddThenUnknownCommand_AnswersThenReportsNotFound()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");

        var commands = new CommandService<CommandContext>();
        commands.AddModule<TextModule>();
        await using var bot = await discord.Services().AddCommands(commands, "!").BuildAsync(Ct);

        var message = general.Message("!add 40 2", alice);
        var result = await bot.WaitForCommandAsync(message, Ct);

        result.ShouldHaveSucceeded();
        discord.Messages.In(general.Id).ShouldHaveSentOnce(m => m.Content == "42");

        var unknown = general.Message("!nothing", alice);
        (await bot.WaitForCommandAsync(unknown, Ct)).ShouldHaveFailed<NotFoundResult>();
    }

    // "Intents", a user who refuses the direct messages of the bot: the guide gives a call and a claim, not a snippet.
    [Fact]
    public async Task SendMessageAsync_UserRefusingDirectMessages_OpensTheChannelAndRefusesTheMessage()
    {
        await using var discord = FakeDiscord.Create();
        var userId = discord.Seed.Guild("Test").Member("alice");
        using var rest = discord.CreateRestClient();

        discord.Seed.SetAcceptsDirectMessages(userId, false);

        var channel = await rest.GetDMChannelAsync(userId, cancellationToken: Ct);
        var error = await Assert.ThrowsAsync<RestException>(() => rest.SendMessageAsync(channel.Id, "hello", cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal(50007, error.Error!.Code);
    }

    // "Intents": a configuration given to ConnectGateway is taken as it is.
    [Fact]
    public async Task WaitForCommandAsync_WithoutMessageContent_ThrowsNamingTheIntent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var general = guild.TextChannel("general");
        var commands = new CommandService<CommandContext>();
        commands.AddModule<TextModule>();

        await using var bot = await discord
            .Services()
            .ConnectGateway(new() { Intents = GatewayIntents.AllNonPrivileged })
            .AddCommands(commands, "!")
            .BuildAsync(Ct);
        var message = general.Message("!add 40 2", alice);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => bot.WaitForCommandAsync(message, Ct));

        Assert.Contains("MessageContent", error.Message, StringComparison.Ordinal);
    }
}
