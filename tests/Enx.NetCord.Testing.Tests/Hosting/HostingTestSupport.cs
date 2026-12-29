using Microsoft.Extensions.Hosting;
using NetCord.Services.ApplicationCommands;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Hosting;

/// <summary>What the tests of the Hosting package share.</summary>
internal static class HostingTestSupport
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Creates a real host builder without the defaults of <c>Host.CreateApplicationBuilder</c>: no <c>appsettings.json</c>, whose file watchers
    /// are a limited resource of the machine, no console, no environment.
    /// </summary>
    public static HostApplicationBuilder CreateBuilder() => Host.CreateEmptyApplicationBuilder(settings: null);

    /// <summary>Seeds a guild with a text channel and a member.</summary>
    public static (SeededGuild Guild, SeededTextChannel General, ulong Alice) Seed(FakeDiscord discord)
    {
        var guild = discord.Seed.Guild("Test");
        return (guild, guild.TextChannel("general"), guild.Member("alice"));
    }

    /// <summary>Starts a host that must refuse to, and returns what it threw.</summary>
    public static async Task<InvalidOperationException> AssertRefusesToStartAsync(HostApplicationBuilder builder)
    {
        using var host = builder.Build();
        return await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));
    }
}

/// <summary>Records that the start of the host reached the ordinary hosted services.</summary>
internal sealed class StartProbe : IHostedService
{
    public bool Started { get; private set; }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Started = true;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Raises a signal once every hosted service has started, just before the fake waits for the clients when it is registered first.</summary>
internal sealed class StartedSignal : IHostedLifecycleService
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;

    public Task StartedAsync(CancellationToken cancellationToken)
    {
        _started.TrySetResult();
        return Task.CompletedTask;
    }

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The commands of a bot, resolved by its host.</summary>
public sealed class HostedCommandModule(HostedGreeter greeter) : ApplicationCommandModule<ApplicationCommandContext>
{
    public const string Failure = "boom from the hosted module";

    [SlashCommand("greet", "Greets.")]
    public string Greet(string name) => greeter.Greet(name);

    [SlashCommand("where", "Tells the guild.")]
    public string Where() => $"{Context.Guild!.Name}, shard {Context.Client.Shard?.Id}";

    [SlashCommand("boom", "Throws.")]
    public string Boom() => throw new InvalidOperationException(Failure);
}

/// <summary>The command of an HTTP bot.</summary>
public sealed class HostedHttpCommandModule : ApplicationCommandModule<HttpApplicationCommandContext>
{
    [SlashCommand("ping", "Replies.")]
    public string Ping() => "Pong!";
}

/// <summary>A service of the bot, injected in its module.</summary>
public sealed class HostedGreeter
{
    public string Greet(string name) => $"Hello {name}!";
}
