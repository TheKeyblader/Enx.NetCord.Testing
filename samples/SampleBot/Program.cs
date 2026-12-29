using Microsoft.Extensions.Hosting;
using SampleBot;

// The real bot: it connects to Discord with the token of the "Discord:Token" configuration key.
// The tests of SampleBot.Tests start the same host, built by SampleBotHost, against a fake Discord.
var builder = SampleBotHost.CreateBuilder(args);
var host = SampleBotHost.Build(builder);

await host.RunAsync();
