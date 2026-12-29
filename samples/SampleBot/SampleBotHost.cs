using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCord;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Services;
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Hosting.Services.Commands;
using NetCord.Hosting.Services.ComponentInteractions;
using NetCord.Services.ComponentInteractions;

namespace SampleBot;

/// <summary>
/// How the sample bot is put together. <c>Program.cs</c> and the tests both go through it, so the tests run the bot that runs in
/// production. It is split in two steps so that a test can add its own registrations between them.
/// </summary>
public static class SampleBotHost
{
    /// <summary>First step: the services of the bot.</summary>
    /// <param name="args">The command line, read as configuration.</param>
    public static HostApplicationBuilder CreateBuilder(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder
            .Services.AddSingleton<IDice, RandomDice>()
            .AddDiscordGateway(options => options.Intents = BotSettings.Intents)
            .AddApplicationCommands()
            .AddCommands(options => options.Prefix = BotSettings.Prefix)
            .AddComponentInteractions<ButtonInteraction, ButtonInteractionContext>()
            .AddComponentInteractions<ModalInteraction, ModalInteractionContext>();

        return builder;
    }

    /// <summary>Second step: the host and its modules, ready to be started.</summary>
    /// <param name="builder">The builder <see cref="CreateBuilder"/> returned.</param>
    public static IHost Build(HostApplicationBuilder builder)
    {
        var host = builder.Build();

        host.AddApplicationCommandModule<CommandModule>();
        host.AddCommandModule<TextCommandModule>();
        // With one component service for buttons and one for modals, NetCord needs to be told which one gets a module.
        host.AddComponentInteractionModule<ButtonInteractionContext, ButtonModule>();
        host.AddComponentInteractionModule<ModalInteractionContext, ModalModule>();

        return host;
    }
}
