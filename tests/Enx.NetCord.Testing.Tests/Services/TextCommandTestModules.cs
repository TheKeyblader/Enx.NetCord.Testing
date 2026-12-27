using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using NetCord.Services.ComponentInteractions;

namespace Enx.NetCord.Testing.Tests.Services;

// The bot code the text command and connected harness tests run (M3-09): public modules, as NetCord's AddModule<T> requires.

/// <summary>Text commands of a bot, one per behaviour the harness must report.</summary>
public sealed class TextModule : CommandModule<CommandContext>
{
    public const string ModuleFailure = "boom from the text module";

    [Command("ping")]
    public string Ping() => "Pong!";

    // What only a connected client gives: the guild and the channel are the instances of its cache.
    [Command("where")]
    public string Where()
    {
        var cache = Context.Client.Cache;
        return Context.Guild is { } guild
            ? $"{guild.Name}, #{((TextGuildChannel)Context.Channel!).Name}, cached: {ReferenceEquals(cache.Guilds[guild.Id], guild)}, by {Context.User.Username}"
            : $"{GuildDescription.None}, {cache.Guilds.Count} cached, by {Context.User.Username}";
    }

    [Command("add")]
    public string Add(int left, int right) => $"{left + right}";

    [Command("silent")]
    public Task Silent() => Task.CompletedTask;

    // Its answer starts with the prefix of the tests: the harness must not run it.
    [Command("loop")]
    public string Loop() => "!loop";

    [Command("boom")]
    public string Boom() => throw new InvalidOperationException(ModuleFailure);

    [RefusingTextPrecondition(RefusingTextPreconditionAttribute.Reason)]
    [Command("guarded")]
    public string Guarded() => "never";

    [RefusingTextPrecondition(AssertionModule.LongReason)]
    [Command("verbose")]
    public string Verbose() => "never";

    [RefusingTextPrecondition("")]
    [Command("mute")]
    public string Mute() => "never";

    [Command("parse")]
    public string Parse([CommandParameter(TypeReaderType = typeof(ThrowingCommandTypeReader))] string value) => value;
}

/// <summary>A precondition that refuses every text command with the given reason.</summary>
public sealed class RefusingTextPreconditionAttribute(string reason) : PreconditionAttribute<CommandContext>
{
    public const string Reason = "refused by the text precondition";

    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(CommandContext context, IServiceProvider? serviceProvider) =>
        new(PreconditionResult.Fail(reason));
}

/// <summary>A type reader that throws (NetCord keeps it in a fail result that is not an exception result).</summary>
public sealed class ThrowingCommandTypeReader : CommandTypeReader<CommandContext>
{
    public const string Failure = "boom from the text type reader";

    public override ValueTask<CommandTypeReaderResult> ReadAsync(
        ReadOnlyMemory<char> input,
        CommandContext context,
        CommandParameter<CommandContext> parameter,
        CommandServiceConfiguration<CommandContext> configuration,
        IServiceProvider? serviceProvider
    ) => throw new FormatException(Failure);
}

/// <summary>Holds a module suspended until the test releases it: real suspension, without any delay.</summary>
public sealed class TestGate
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Entered => _entered.Task;

    public void Release() => _released.SetResult();

    public Task PassAsync()
    {
        _entered.TrySetResult();
        return _released.Task;
    }
}

/// <summary>A provider without scope factory that hands out one gate.</summary>
public sealed class GateServiceProvider(TestGate gate) : IServiceProvider
{
    public object? GetService(Type serviceType) => serviceType == typeof(TestGate) ? gate : null;
}

/// <summary>A provider whose scope cannot be created.</summary>
public sealed class ThrowingScopeProvider(string failure) : IServiceProvider, IServiceScopeFactory
{
    public object? GetService(Type serviceType) => serviceType == typeof(IServiceScopeFactory) ? this : null;

    public IServiceScope CreateScope() => throw new InvalidOperationException(failure);
}

/// <summary>A text command that suspends on something else than the fake, then answers.</summary>
public sealed class GatedTextModule(TestGate gate) : CommandModule<CommandContext>
{
    [Command("wait")]
    public async Task<string> Wait()
    {
        await gate.PassAsync();
        return "waited";
    }

    [Command("waitboom")]
    public async Task WaitThenThrow()
    {
        await gate.PassAsync();
        throw new InvalidOperationException(TextModule.ModuleFailure);
    }
}

/// <summary>Slash commands that suspend on something else than the fake, then answer or throw.</summary>
public sealed class GatedSlashModule(TestGate gate) : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("wait", "Suspends, then answers")]
    public async Task<string> Wait()
    {
        await gate.PassAsync();
        return "waited";
    }

    [SlashCommand("waitboom", "Suspends, then throws")]
    public async Task WaitThenThrow()
    {
        await gate.PassAsync();
        throw new InvalidOperationException(SlashModule.ModuleFailure);
    }
}

/// <summary>A text command whose module takes a service of the provider.</summary>
public sealed class ProbeTextModule(ScopedProbe probe) : CommandModule<CommandContext>
{
    [Command("probe")]
    public string Probe() => $"probe {probe.Id}";
}

/// <summary>A custom text command context, built by a factory with the scope's provider.</summary>
public sealed class TextBotContext(Message message, GatewayClient client, IServiceProvider? services) : CommandContext(message, client)
{
    public IServiceProvider? Services => services;
}

/// <summary>A module of the custom text command context.</summary>
public sealed class TextBotContextModule : CommandModule<TextBotContext>
{
    [Command("probe")]
    public string Probe() => $"probe {((ScopedProbe)Context.Services!.GetService(typeof(ScopedProbe))!).Id}";
}

/// <summary>A button that names the cached guild of the client that received it.</summary>
public sealed class CachedGuildButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    [ComponentInteraction("cached")]
    public string Cached() => $"cached: {ReferenceEquals(Context.Client.Cache.Guilds[Context.Guild!.Id], Context.Guild)}";
}
