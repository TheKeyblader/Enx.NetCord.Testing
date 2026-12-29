using Enx.NetCord.Testing;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using SampleBot;
using Xunit;

// Exactly the usings the guide gives, in a namespace that imports nothing else of the repository.
namespace DocGuides;

/// <summary>
/// The C# snippets of <c>docs/guides/06-hosting.md</c> that no other test of this project already runs as written
/// (<c>HostTests</c>, <c>SampleBotHost</c>, <c>Program.cs</c> and the tests of the HTTP sample hold the others).
/// This project has no access to the internals of the libraries: what compiles here compiles for a reader.
/// </summary>
/// <remarks>
/// One test sets an environment variable of the process, which every host reads: the class runs alone, after the others.
/// </remarks>
[Collection(ProcessEnvironmentCollection.Name)]
public sealed class HostingGuideTests
{
    // "Le premier test": HostTests runs it too, but in a namespace that imports the bot's without a using.
    [Fact(Timeout = 30_000)]
    public async Task Ping_ThroughTheRealHost_RepliesPong()
    {
        // Canceled by the delay above: what ends a wait for a bot that never answers.
        var ct = TestContext.Current.CancellationToken;

        // A fake Discord with what the scenario needs.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

        // The bot of Program.cs, with one more line to wire it to the fake. Call AddFakeDiscord last.
        var builder = SampleBotHost.CreateBuilder(args: []);
        builder.Services.AddFakeDiscord(discord);
        using var host = SampleBotHost.Build(builder);

        // Returns once the bot is connected and its commands are registered on the fake.
        await host.StartAsync(ct);

        // Alice types /ping in #general: the bot receives the interaction over the gateway.
        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    // "Exécuter et attendre", on the setup of the first test.
    [Fact(Timeout = 30_000)]
    public async Task WaitForAsync_AfterDispatchAsync_ReturnsTheAwaitedResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));
        var builder = SampleBotHost.CreateBuilder(args: []);
        builder.Services.AddFakeDiscord(discord);
        using var host = SampleBotHost.Build(builder);
        await host.StartAsync(ct);

        var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);

        result = await discord.Interactions.WaitForAsync(result.InteractionId, r => r.Response?.Content == "Pong!", ct);

        result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
    }

    // "Les variables d'environnement Discord__* de la machine".
    [Fact(Timeout = 30_000)]
    public async Task CreateBuilder_AutoStartStopArgument_OverridesTheEnvironmentVariable()
    {
        var ct = TestContext.Current.CancellationToken;
        const string Variable = "Discord__AutoStartStop";
        var previous = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, "false");
        try
        {
            // The variable alone: StartAsync waits for nothing, and the bot does not connect.
            await using (var silent = FakeDiscord.Create())
            {
                var withoutArgument = SampleBotHost.CreateBuilder(args: []);
                withoutArgument.Services.AddFakeDiscord(silent);
                using var stopped = SampleBotHost.Build(withoutArgument);
                await stopped.StartAsync(ct);

                Assert.Empty(silent.Recorded.GatewayFrames);
            }

            await using var discord = FakeDiscord.Create();
            var guild = discord.Seed.Guild("Test");
            var (alice, general) = (guild.Member("alice"), guild.TextChannel("general"));

            var builder = SampleBotHost.CreateBuilder(args: ["--Discord:AutoStartStop=true"]);

            builder.Services.AddFakeDiscord(discord);
            using var host = SampleBotHost.Build(builder);
            await host.StartAsync(ct);
            var result = await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(ct);

            result.ShouldHaveRespondedWithMessage(m => m.Content == "Pong!");
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, previous);
        }
    }
}

/// <summary>The tests that change the environment of the process: xUnit runs them when no other test is running.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection
{
    public const string Name = "Process environment";
}
