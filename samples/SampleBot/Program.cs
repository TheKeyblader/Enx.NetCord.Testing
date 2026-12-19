using Microsoft.Extensions.Hosting;
using NetCord;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Services;
using NetCord.Hosting.Services.ApplicationCommands;
using NetCord.Hosting.Services.ComponentInteractions;
using NetCord.Services.ComponentInteractions;
using SampleBot;

// The real bot: it connects to Discord with the token of the "Discord:Token" configuration key.
// The tests of SampleBot.Tests never run this file: they register the same modules against a fake Discord.
var builder = Host.CreateApplicationBuilder(args);

builder.Services
    .AddDiscordGateway()
    .AddApplicationCommands()
    .AddComponentInteractions<ButtonInteraction, ButtonInteractionContext>()
    .AddComponentInteractions<ModalInteraction, ModalInteractionContext>();

var host = builder.Build();

host.AddApplicationCommandModule<CommandModule>();
host.AddComponentInteractionModule<ButtonModule>();
host.AddComponentInteractionModule<ModalModule>();

await host.RunAsync();
