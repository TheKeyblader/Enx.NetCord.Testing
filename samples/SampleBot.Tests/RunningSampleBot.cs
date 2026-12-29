using Enx.NetCord.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace SampleBot.Tests;

/// <summary>
/// The sample bot as <c>Program.cs</c> runs it, started against a fake Discord that has one guild, one member and one channel.
/// Nothing of the bot is registered again here: its modules, services and settings are those of <see cref="SampleBotHost"/>.
/// </summary>
internal sealed class RunningSampleBot : IAsyncDisposable
{
    private RunningSampleBot(FakeDiscord discord, IHost host, ulong alice, SeededTextChannel general)
    {
        Discord = discord;
        Host = host;
        Alice = alice;
        General = general;
    }

    /// <summary>The fake Discord the bot is connected to.</summary>
    public FakeDiscord Discord { get; }

    /// <summary>The host of the bot, to reach its services.</summary>
    public IHost Host { get; }

    /// <summary>A member of the guild, with no particular permission.</summary>
    public ulong Alice { get; }

    /// <summary>The text channel the members talk in.</summary>
    public SeededTextChannel General { get; }

    /// <summary>Starts the bot, and returns once it is connected and its commands are registered.</summary>
    /// <param name="dice">The die <c>!roll</c> throws, instead of the random one of the real bot.</param>
    /// <param name="cancellationToken">The token of the test.</param>
    public static async Task<RunningSampleBot> StartAsync(IDice? dice = null, CancellationToken cancellationToken = default)
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

        var builder = SampleBotHost.CreateBuilder(args: []);
        if (dice is not null)
        {
            // The last registration wins: replace whatever the bot gets from outside before building the host.
            builder.Services.AddSingleton(dice);
        }

        builder.Services.AddFakeDiscord(discord); // last
        var host = SampleBotHost.Build(builder);
        var bot = new RunningSampleBot(discord, host, alice, general);
        try
        {
            await host.StartAsync(cancellationToken);
            return bot;
        }
        catch
        {
            await bot.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Host.Dispose(); // the host before the fake
        await Discord.DisposeAsync();
    }
}
