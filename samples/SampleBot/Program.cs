using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetCord;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Services;
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Hosting.Services.Commands;
using NetCord.Hosting.Services.ComponentInteractions;
using NetCord.Services.ComponentInteractions;
using SampleBot;

// The real bot: it connects to Discord with the token of the "Discord:Token" configuration key.
// The tests of SampleBot.Tests never run this file: they register the same modules against a fake Discord.
var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddSingleton<IDice, RandomDice>()
    .AddDiscordGateway(options => options.Intents = BotSettings.Intents)
    .AddApplicationCommands()
    .AddCommands(options => options.Prefix = BotSettings.Prefix)
    .AddComponentInteractions<ButtonInteraction, ButtonInteractionContext>()
    .AddComponentInteractions<ModalInteraction, ModalInteractionContext>();

var host = builder.Build();

host.AddApplicationCommandModule<CommandModule>();
host.AddCommandModule<TextCommandModule>();
host.AddComponentInteractionModule<ButtonModule>();
host.AddComponentInteractionModule<ModalModule>();

await host.RunAsync();
