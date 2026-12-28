using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Tests.Interactions;
using NetCord;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Services;

/// <summary>
/// <c>Context.Guild</c> in the NetCord.Services harness (M2-10): a Gateway context reads <c>Interaction.Guild</c>, the guild a Gateway client's
/// cache holds after its <c>GUILD_CREATE</c>, even though the harness's client is never started; an HTTP bot has no cached guild.
/// </summary>
public sealed class HarnessGuildTests
{
    // The seeded guild: one channel, @everyone (botPermissions: 0 creates no managed role for the bot), and only the bot in the members of
    // GUILD_CREATE (NetCord's default intents).
    private const string TestGuild = "Test: 1 channels, 1 roles, 1 cached users";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ApplicationCommandService<TContext> Commands<TContext, TModule>()
        where TContext : IApplicationCommandContext
        where TModule : ApplicationCommandModule<TContext>
    {
        var service = new ApplicationCommandService<TContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static ComponentInteractionService<TContext> Components<TContext, TModule>()
        where TContext : IComponentInteractionContext
        where TModule : ComponentInteractionModule<TContext>
    {
        var service = new ComponentInteractionService<TContext>();
        service.AddModule<TModule>();
        return service;
    }

    private static void Succeeded(ServiceExecutionResult result, string content)
    {
        Assert.IsNotAssignableFrom<IFailResult>(result.Execution);
        Assert.Equal(content, result.Interaction.Response!.Content);
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("field:guild-context")]
    public async Task ExecuteAsync_GatewayApplicationCommands_ContextGuildIsTheCachedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var message = general.Message("hello", alice);
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(Commands<SlashCommandContext, GuildSlashModule>())
            .AddApplicationCommands(Commands<UserCommandContext, GuildUserModule>())
            .AddApplicationCommands(Commands<MessageCommandContext, GuildMessageModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.SlashCommand("where", alice, general.Id), Ct), TestGuild);
        Succeeded(await bot.ExecuteAsync(discord.Interactions.UserCommand("Where", alice, general.Id, alice), Ct), TestGuild);
        Succeeded(await bot.ExecuteAsync(discord.Interactions.MessageCommand("Where", alice, message), Ct), TestGuild);
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_GatewaySlashCommandInADM_ContextGuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannel(alice);
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(Commands<SlashCommandContext, GuildSlashModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.SlashCommand("where", alice, dm.Id), Ct), GuildDescription.None);
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ExecuteAsync_UserInstallableCommandInAGuildWithoutTheBot_ContextGuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Elsewhere", withBot: false);
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(Commands<SlashCommandContext, UserInstallSlashModule>())
            .BuildAsync(Ct);

        Succeeded(
            await bot.ExecuteAsync(discord.Interactions.SlashCommand("whereami", alice, lobby.Id).WithUserInstall(), Ct),
            GuildDescription.None
        );

        // The module's IntegrationTypes reach the registry: without a user installation the command does not exist for alice.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("whereami", alice, lobby.Id), Ct)
        );
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("field:dm-context")]
    public async Task ExecuteAsync_UserInstallableCommandInADMBetweenTwoUsers_ContextGuildIsNull()
    {
        // M2-13G (ADR 0014, amendment 14B): a command open to the context 2 only, in a DM the bot is not part of.
        await using var discord = FakeDiscord.Create();
        var alice = discord.Seed.User("alice");
        var dm = discord.Seed.DMChannelBetween(alice, discord.Seed.User("bob"));
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(Commands<SlashCommandContext, PrivateChannelSlashModule>())
            .BuildAsync(Ct);

        Succeeded(
            await bot.ExecuteAsync(discord.Interactions.SlashCommand("whisper", alice, dm.Id).WithUserInstall(), Ct),
            $"{alice} in {dm.Id}: {GuildDescription.None}"
        );
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("whisper", alice, dm.Id), Ct)
        );

        // The DM with the bot is another context.
        var botDm = discord.Seed.DMChannel(alice);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            bot.ExecuteAsync(discord.Interactions.SlashCommand("whisper", alice, botDm.Id).WithUserInstall(), Ct)
        );
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("services:register-commands")]
    [Parity("field:authorizing_integration_owners")]
    public async Task ExecuteAsync_GuildCommandWhereTheApplicationIsInstalledWithoutTheBot_ContextGuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Installed", withBot: false);
        guild.InstallApplication();
        var lobby = guild.TextChannel("lobby");
        var alice = guild.Member("alice");
        await using var bot = await discord
            .Services()
            .RegisterCommandsInGuild(guild.Id)
            .AddApplicationCommands(Commands<SlashCommandContext, GuildSlashModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.SlashCommand("where", alice, lobby.Id), Ct), GuildDescription.None);
    }

    [Fact]
    [Parity("services:application-commands")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpSlashCommand_InteractionGuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        await using var bot = await discord
            .Services()
            .AddApplicationCommands(Commands<HttpSlashCommandContext, HttpGuildSlashModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.SlashCommand("where", alice, general.Id), Ct), GuildDescription.None);
    }

    [Fact]
    [Parity("services:component-interactions")]
    [Parity("services:modals")]
    [Parity("field:guild-context")]
    public async Task ExecuteAsync_GatewayButtonAndModal_ContextGuildIsTheCachedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            alice,
            general.Id,
            new ActionRowProperties([
                new ButtonProperties("where", "Where", ButtonStyle.Primary),
                new ButtonProperties("form", "Form", ButtonStyle.Primary),
            ])
        );
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Components<ButtonInteractionContext, GuildButtonModule>())
            .AddComponentInteractions(Components<ModalInteractionContext, GuildModalModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.Button("where", alice, panel), Ct), TestGuild);
        var opened = await bot.ExecuteAsync(discord.Interactions.Button("form", alice, panel), Ct);
        Succeeded(await bot.ExecuteAsync(discord.Interactions.ModalSubmit(opened.Interaction).WithText("comment", "ok"), Ct), TestGuild);
    }

    [Fact]
    [Parity("services:component-interactions")]
    [Parity("harness:direct-http-transport")]
    public async Task ExecuteAsync_HttpButton_InteractionGuildIsNull()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var panel = await ComponentInteractionTests.PanelAsync(
            discord,
            alice,
            general.Id,
            new ActionRowProperties([new ButtonProperties("where", "Where", ButtonStyle.Primary)])
        );
        await using var bot = await discord
            .Services()
            .AddComponentInteractions(Components<HttpButtonInteractionContext, HttpGuildButtonModule>())
            .BuildAsync(Ct);

        Succeeded(await bot.ExecuteAsync(discord.Interactions.Button("where", alice, panel), Ct), GuildDescription.None);
    }
}
