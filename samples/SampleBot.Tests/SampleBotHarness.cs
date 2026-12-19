using Enx.NetCord.Testing;
using Enx.NetCord.Testing.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;
using Xunit;

namespace SampleBot.Tests;

/// <summary>
/// A fake Discord with one guild, two members, a channel, and the sample bot registered against it:
/// the setup every test of this project shares, written once so each test reads as a single scenario.
/// </summary>
public sealed class SampleBotHarness : IAsyncDisposable
{
    private SampleBotHarness(FakeDiscord discord, FakeDiscordServices bot, ulong alice, ulong bob, ulong general)
    {
        Discord = discord;
        Bot = bot;
        Alice = alice;
        Bob = bob;
        General = general;
    }

    /// <summary>The fake Discord the bot runs against.</summary>
    public FakeDiscord Discord { get; }

    /// <summary>The sample bot's NetCord services, driven by the harness.</summary>
    public FakeDiscordServices Bot { get; }

    /// <summary>A member of the guild.</summary>
    public ulong Alice { get; }

    /// <summary>Another member of the guild.</summary>
    public ulong Bob { get; }

    /// <summary>The text channel the members talk in.</summary>
    public ulong General { get; }

    /// <summary>Seeds the guild and builds the harness: the commands are registered through the REST API of the fake, like a real bot does at startup.</summary>
    public static async Task<SampleBotHarness> CreateAsync()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, bob, general) = (guild.Member("alice"), guild.Member("bob"), guild.TextChannel("general").Id);

        var commands = new ApplicationCommandService<ApplicationCommandContext>();
        commands.AddModule<CommandModule>();
        var buttons = new ComponentInteractionService<ButtonInteractionContext>();
        buttons.AddModule<ButtonModule>();
        var modals = new ComponentInteractionService<ModalInteractionContext>();
        modals.AddModule<ModalModule>();

        var bot = await discord.Services()
            .AddApplicationCommands(commands)
            .AddComponentInteractions(buttons)
            .AddComponentInteractions(modals)
            .BuildAsync(TestContext.Current.CancellationToken);
        return new SampleBotHarness(discord, bot, alice, bob, general);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Bot.DisposeAsync();
        await Discord.DisposeAsync();
    }
}
