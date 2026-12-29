using Enx.NetCord.Testing;
using Enx.NetCord.Testing.Services;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace SampleBot.Tests;

/// <summary>
/// A fake Discord with one guild, its owner, two members, a moderator, a channel, and the sample bot registered against it:
/// the setup every module test of this project shares, written once so each test reads as a single scenario.
/// </summary>
/// <remarks>
/// This is the way to test modules alone: no host, and the exceptions of a module reach the test. To test the bot as
/// <c>Program.cs</c> runs it, see <see cref="HostTests"/>.
/// </remarks>
public sealed class SampleBotHarness : IAsyncDisposable
{
    private readonly SeededTextChannel _general;
    private readonly ServiceProvider? _services;

    private SampleBotHarness(
        FakeDiscord discord,
        FakeDiscordServices bot,
        ServiceProvider? services,
        SeededGuild guild,
        ulong alice,
        ulong bob,
        ulong moderator,
        ulong moderatorRole,
        SeededTextChannel general
    )
    {
        Discord = discord;
        Bot = bot;
        _services = services;
        Guild = guild;
        Alice = alice;
        Bob = bob;
        Moderator = moderator;
        ModeratorRole = moderatorRole;
        _general = general;
    }

    /// <summary>The fake Discord the bot runs against.</summary>
    public FakeDiscord Discord { get; }

    /// <summary>The sample bot's NetCord services, driven by the harness.</summary>
    public FakeDiscordServices Bot { get; }

    /// <summary>The guild, to change it during a test as its administrators would.</summary>
    public SeededGuild Guild { get; }

    /// <summary>The owner of the guild, who has every permission.</summary>
    public ulong Owner => Guild.OwnerId;

    /// <summary>A member of the guild, with no particular permission.</summary>
    public ulong Alice { get; }

    /// <summary>Another member of the guild.</summary>
    public ulong Bob { get; }

    /// <summary>A member who is not the owner, and can manage messages because of <see cref="ModeratorRole"/>.</summary>
    public ulong Moderator { get; }

    /// <summary>The role of <see cref="Moderator"/>.</summary>
    public ulong ModeratorRole { get; }

    /// <summary>The text channel the members talk in.</summary>
    public ulong General => _general.Id;

    /// <summary>
    /// The bot for tests of interactions (slash commands, buttons, modals). The commands are registered through the REST API
    /// of the fake, like a real bot does at startup. No gateway connection is needed.
    /// </summary>
    public static Task<SampleBotHarness> CreateAsync() => BuildAsync(dice: null);

    /// <summary>
    /// The same bot, also running its text commands. Those are read from messages, so the bot connects to the gateway of the fake.
    /// </summary>
    /// <param name="dice">The die <c>!roll</c> throws, instead of the random one of the real bot.</param>
    public static Task<SampleBotHarness> CreateWithTextCommandsAsync(IDice dice) => BuildAsync(dice);

    /// <summary>Sends a message in <see cref="General"/> as a user of the guild, and returns the ID of the message.</summary>
    public ulong SendMessage(ulong author, string content) => _general.Message(content, author);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Bot.DisposeAsync();
        await Discord.DisposeAsync();
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }
    }

    private static async Task<SampleBotHarness> BuildAsync(IDice? dice)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, bob, general) = (guild.Member("alice"), guild.Member("bob"), guild.TextChannel("general"));
        var moderatorRole = guild.Role("moderators", options: new() { Permissions = Permissions.ManageMessages });
        var moderator = guild.Member("carol", options: new() { RoleIds = [moderatorRole] });

        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<CommandModule>();
        var buttons = new ComponentInteractionService<ButtonInteractionContext>();
        buttons.AddModule<ButtonModule>();
        var modals = new ComponentInteractionService<ModalInteractionContext>();
        modals.AddModule<ModalModule>();

        var builder = discord
            .Services()
            .AddApplicationCommands(commands)
            .AddComponentInteractions(buttons)
            .AddComponentInteractions(modals);

        ServiceProvider? services = null;
        if (dice is not null)
        {
            var textCommands = new CommandService<CommandContext>();
            textCommands.AddModule<TextCommandModule>();

            // What SampleBotHost registers for the modules, with the test's die.
            services = new ServiceCollection().AddSingleton(dice).BuildServiceProvider();
            builder
                .UseServices(services)
                .ConnectGateway(new() { Intents = BotSettings.Intents })
                .AddCommands(textCommands, BotSettings.Prefix);
        }

        try
        {
            var bot = await builder.BuildAsync(TestContext.Current.CancellationToken);
            return new SampleBotHarness(discord, bot, services, guild, alice, bob, moderator, moderatorRole, general);
        }
        catch
        {
            // No harness to dispose: release here what it would have owned.
            await discord.DisposeAsync();
            if (services is not null)
            {
                await services.DisposeAsync();
            }

            throw;
        }
    }
}
