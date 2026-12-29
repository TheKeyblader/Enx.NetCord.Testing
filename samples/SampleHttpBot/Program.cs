using NetCord.Hosting.AspNetCore;
using NetCord.Hosting.Rest;
using NetCord.Hosting.Services.ApplicationCommands;
using SampleHttpBot;

// A bot that Discord calls over HTTP instead of the gateway. The real one needs the "Discord:Token" and
// "Discord:PublicKey" configuration keys, and its public URL + "/interactions" set as Interactions Endpoint URL.
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDiscordRest().AddHttpApplicationCommands();

var app = builder.Build();

app.AddApplicationCommandModule<CommandModule>();

// Verifies the signature of each request with the public key, then runs the command.
app.UseHttpInteractions("/interactions");

await app.RunAsync();

// The entry point that WebApplicationFactory<Program> starts in the tests.
public partial class Program;
