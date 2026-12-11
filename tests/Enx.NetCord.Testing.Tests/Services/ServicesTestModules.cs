using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;

namespace Enx.NetCord.Testing.Tests.Services;

// The bot code the harness tests run: public modules, as NetCord's AddModule<T> requires.

/// <summary>A minimal bot: <c>/ping</c> answers <c>Pong!</c> (the example of ADR 0008).</summary>
public sealed class PingModule : ApplicationCommandModule<ApplicationCommandContext>
{
    [SlashCommand("ping", "Replies pong")]
    public string Ping() => "Pong!";

    [UserCommand("Inspect")]
    public string Inspect() => "inspected";
}

/// <summary>Slash commands of a Gateway bot, one per behaviour the harness must report.</summary>
public sealed class SlashModule : ApplicationCommandModule<SlashCommandContext>
{
    public const string ModuleFailure = "boom from the module";

    [SlashCommand("ping", "Replies pong")]
    public string Ping() => "Pong!";

    [SlashCommand("whoami", "Describes the invocation")]
    public string WhoAmI() => $"{Context.User.Username} in {Context.Channel.Id}, command {Context.Interaction.Data.Id}";

    [SlashCommand("echo", "Repeats the text")]
    public string Echo(string text) => text;

    // Context.Client is the harness's gateway client, never started: its REST client must target the fake.
    [SlashCommand("channel", "Reads the channel through the client")]
    public async Task<string> Channel()
    {
        var channel = await Context.Client.Rest.GetChannelAsync(Context.Channel.Id);
        return $"#{((TextGuildChannel)channel).Name}";
    }

    [SlashCommand("silent", "Does not answer")]
    public Task Silent() => Task.CompletedTask;

    [SlashCommand("boom", "Throws")]
    public string Boom() => throw new InvalidOperationException(ModuleFailure);

    [SlashCommand("twice", "Answers twice")]
    public async Task Twice()
    {
        await Context.Interaction.SendResponseAsync(InteractionCallback.Message("first"));
        await Context.Interaction.SendResponseAsync(InteractionCallback.Message("second"));
    }

    [RefusingPrecondition]
    [SlashCommand("guarded", "Refused by a precondition")]
    public string Guarded() => "never";

    [ThrowingPrecondition]
    [SlashCommand("exploding", "A precondition throws")]
    public string Exploding() => "never";

    [SlashCommand("parse", "A type reader throws")]
    public string Parse([SlashCommandParameter(TypeReaderType = typeof(ThrowingTypeReader))] string value) => value;
}

/// <summary>A precondition that refuses every invocation.</summary>
public sealed class RefusingPreconditionAttribute : PreconditionAttribute<SlashCommandContext>
{
    public const string Reason = "refused by the precondition";

    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(SlashCommandContext context, IServiceProvider? serviceProvider)
        => new(PreconditionResult.Fail(Reason));
}

/// <summary>A precondition that throws.</summary>
public sealed class ThrowingPreconditionAttribute : PreconditionAttribute<SlashCommandContext>
{
    public const string Failure = "boom from the precondition";

    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(SlashCommandContext context, IServiceProvider? serviceProvider)
        => throw new ArgumentException(Failure);
}

/// <summary>A type reader that throws (NetCord keeps it in a fail result that is not an exception result).</summary>
public sealed class ThrowingTypeReader : SlashCommandTypeReader<SlashCommandContext>
{
    public const string Failure = "boom from the type reader";

    public override ApplicationCommandOptionType Type => ApplicationCommandOptionType.String;

    public override ValueTask<SlashCommandTypeReaderResult> ReadAsync(
        string value, SlashCommandContext context, SlashCommandParameter<SlashCommandContext> parameter,
        ApplicationCommandServiceConfiguration<SlashCommandContext> configuration, IServiceProvider? serviceProvider)
        => throw new FormatException(Failure);
}

/// <summary>A user command of a Gateway bot.</summary>
public sealed class UserModule : ApplicationCommandModule<UserCommandContext>
{
    [UserCommand("Inspect")]
    public string Inspect() => $"target {Context.Target.Username}";
}

/// <summary>A message command of a Gateway bot.</summary>
public sealed class MessageModule : ApplicationCommandModule<MessageCommandContext>
{
    [MessageCommand("Quote")]
    public string Quote() => $"> {Context.Target.Content}";
}

/// <summary>Slash commands of an HTTP bot.</summary>
public sealed class HttpSlashModule : ApplicationCommandModule<HttpSlashCommandContext>
{
    [SlashCommand("ping", "Replies pong")]
    public string Ping() => "Pong!";

    // The HTTP bot's client is the harness's REST client.
    [SlashCommand("channel", "Reads the channel through the client")]
    public async Task<string> Channel()
    {
        var channel = await Context.Client.GetChannelAsync(Context.Channel.Id);
        return $"#{((TextGuildChannel)channel).Name}";
    }
}

/// <summary>A user command of an HTTP bot.</summary>
public sealed class HttpUserModule : ApplicationCommandModule<HttpUserCommandContext>
{
    [UserCommand("Inspect")]
    public string Inspect() => $"target {Context.Target.Username}";
}

/// <summary>A slash command with an autocompleted option, for a Gateway bot.</summary>
public sealed class FruitModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("pick", "Picks a fruit")]
    public string Pick([SlashCommandParameter(AutocompleteProviderType = typeof(FruitAutocomplete))] string fruit) => fruit;
}

/// <summary>Offers the fruits that start with what the user typed.</summary>
public sealed class FruitAutocomplete : IAutocompleteProvider<AutocompleteInteractionContext>
{
    private static readonly string[] Fruits = ["apple", "apricot", "banana"];

    public ValueTask<IEnumerable<ApplicationCommandOptionChoiceProperties>?> GetChoicesAsync(
        ApplicationCommandInteractionDataOption option, AutocompleteInteractionContext context)
        => new(Fruits.Where(f => f.StartsWith(option.Value!, StringComparison.Ordinal)).Select(f => new ApplicationCommandOptionChoiceProperties(f, f)));
}

/// <summary>A slash command with an autocompleted option, for an HTTP bot.</summary>
public sealed class HttpFruitModule : ApplicationCommandModule<HttpSlashCommandContext>
{
    [SlashCommand("pick", "Picks a fruit")]
    public string Pick([SlashCommandParameter(AutocompleteProviderType = typeof(HttpFruitAutocomplete))] string fruit) => fruit;
}

/// <summary>Offers every fruit, for an HTTP bot.</summary>
public sealed class HttpFruitAutocomplete : IAutocompleteProvider<HttpAutocompleteInteractionContext>
{
    public ValueTask<IEnumerable<ApplicationCommandOptionChoiceProperties>?> GetChoicesAsync(
        ApplicationCommandInteractionDataOption option, HttpAutocompleteInteractionContext context)
        => new([new ApplicationCommandOptionChoiceProperties("cherry", "cherry")]);
}

/// <summary>A service the tests resolve per execution.</summary>
public sealed class ScopedProbe : IDisposable
{
    private static int s_next;

    public int Id { get; } = Interlocked.Increment(ref s_next);

    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}

/// <summary>A module whose constructor takes a service of the provider.</summary>
public sealed class ProbeModule(ScopedProbe probe) : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("probe", "Names the probe it received")]
    public string Probe() => $"probe {probe.Id}";
}

/// <summary>A custom context of a Gateway bot, built by a factory with the scope's provider.</summary>
public sealed class BotContext(SlashCommandInteraction interaction, GatewayClient client, IServiceProvider? services)
    : SlashCommandContext(interaction, client)
{
    public IServiceProvider? Services => services;
}

/// <summary>A module of the custom context.</summary>
public sealed class BotContextModule : ApplicationCommandModule<BotContext>
{
    [SlashCommand("probe", "Names the probe of the context's provider")]
    public string Probe() => $"probe {((ScopedProbe)Context.Services!.GetService(typeof(ScopedProbe))!).Id}";
}

/// <summary>A custom context of an HTTP bot.</summary>
public sealed class HttpBotContext(SlashCommandInteraction interaction, RestClient client) : HttpSlashCommandContext(interaction, client);

/// <summary>A module of the custom HTTP context.</summary>
public sealed class HttpBotContextModule : ApplicationCommandModule<HttpBotContext>
{
    [SlashCommand("ping", "Replies pong")]
    public string Ping() => "Pong!";
}

/// <summary>
/// A provider written by hand with a scope factory: each scope holds its own <see cref="ScopedProbe"/>, disposed with the scope.
/// </summary>
public sealed class ScopingServiceProvider : IServiceProvider, IServiceScopeFactory
{
    private readonly List<ProbeScope> _scopes = [];

    public IReadOnlyList<ProbeScope> Scopes => _scopes;

    public object? GetService(Type serviceType) => serviceType == typeof(IServiceScopeFactory) ? this : null;

    public IServiceScope CreateScope()
    {
        var scope = new ProbeScope();
        _scopes.Add(scope);
        return scope;
    }
}

/// <summary>A scope of <see cref="ScopingServiceProvider"/>.</summary>
public sealed class ProbeScope : IServiceScope, IServiceProvider, IAsyncDisposable
{
    public ScopedProbe Probe { get; } = new();

    public bool IsDisposed { get; private set; }

    public IServiceProvider ServiceProvider => this;

    public object? GetService(Type serviceType) => serviceType == typeof(ScopedProbe) ? Probe : null;

    public void Dispose()
    {
        Probe.Dispose();
        IsDisposed = true;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A provider without scope factory: it hands out the same probe to every execution.</summary>
public sealed class FlatServiceProvider : IServiceProvider
{
    public ScopedProbe Probe { get; } = new();

    public object? GetService(Type serviceType) => serviceType == typeof(ScopedProbe) ? Probe : null;
}
