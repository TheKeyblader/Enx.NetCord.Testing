using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;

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

    [SlashCommand("announce", "Repeats the text aloud, every mention allowed")]
    public Task Announce(string text) =>
        Context.Interaction.SendResponseAsync(
            InteractionCallback.Message(
                new InteractionMessageProperties
                {
                    Content = text,
                    Tts = true,
                    AllowedMentions = AllowedMentionsProperties.All,
                }
            )
        );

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

    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(SlashCommandContext context, IServiceProvider? serviceProvider) =>
        new(PreconditionResult.Fail(Reason));
}

/// <summary>A precondition that throws.</summary>
public sealed class ThrowingPreconditionAttribute : PreconditionAttribute<SlashCommandContext>
{
    public const string Failure = "boom from the precondition";

    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(SlashCommandContext context, IServiceProvider? serviceProvider) =>
        throw new ArgumentException(Failure);
}

/// <summary>A type reader that throws (NetCord keeps it in a fail result that is not an exception result).</summary>
public sealed class ThrowingTypeReader : SlashCommandTypeReader<SlashCommandContext>
{
    public const string Failure = "boom from the type reader";

    public override ApplicationCommandOptionType Type => ApplicationCommandOptionType.String;

    public override ValueTask<SlashCommandTypeReaderResult> ReadAsync(
        string value,
        SlashCommandContext context,
        SlashCommandParameter<SlashCommandContext> parameter,
        ApplicationCommandServiceConfiguration<SlashCommandContext> configuration,
        IServiceProvider? serviceProvider
    ) => throw new FormatException(Failure);
}

/// <summary>A precondition that refuses every invocation with the given reason.</summary>
public sealed class ReasonPreconditionAttribute(string reason) : PreconditionAttribute<SlashCommandContext>
{
    public override ValueTask<PreconditionResult> EnsureCanExecuteAsync(SlashCommandContext context, IServiceProvider? serviceProvider) =>
        new(PreconditionResult.Fail(reason));
}

/// <summary>Slash commands whose outcome the assertions on <c>ServiceExecutionResult</c> describe (M2-14E).</summary>
public sealed class AssertionModule : ApplicationCommandModule<SlashCommandContext>
{
    private const string Fifty = "abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwx";

    /// <summary>A reason on two lines, longer than the 200 characters a failure message keeps.</summary>
    public const string LongReason = "first line\n" + Fifty + Fifty + Fifty + Fifty + Fifty;

    [ReasonPrecondition(LongReason)]
    [SlashCommand("verbose", "Refused with a long reason")]
    public string Verbose() => "never";

    [ReasonPrecondition("")]
    [SlashCommand("mute", "Refused without a reason")]
    public string Mute() => "never";

    // Answers, then tries again: each refusal (40060) is swallowed, so the module succeeds with refused attempts.
    [SlashCommand("retry", "Answers, then answers again")]
    public async Task Retry(int again)
    {
        await Context.Interaction.SendResponseAsync(InteractionCallback.Message("first"));
        for (var i = 0; i < again; i++)
        {
            try
            {
                await Context.Interaction.SendResponseAsync(InteractionCallback.Message("again"));
            }
            catch (RestException) { }
        }
    }
}

/// <summary>A component type reader that throws (NetCord keeps it in a fail result that is not an exception result).</summary>
public sealed class ThrowingComponentTypeReader : ComponentInteractionTypeReader<ButtonInteractionContext>
{
    public const string Failure = "boom from the component type reader";

    public override ValueTask<ComponentInteractionTypeReaderResult> ReadAsync(
        ReadOnlyMemory<char> input,
        ButtonInteractionContext context,
        ComponentInteractionParameter<ButtonInteractionContext> parameter,
        ComponentInteractionServiceConfiguration<ButtonInteractionContext> configuration,
        IServiceProvider? serviceProvider
    ) => throw new FormatException(Failure);
}

/// <summary>A button whose <c>custom_id</c> parameter is read by <see cref="ThrowingComponentTypeReader"/>.</summary>
public sealed class TallyButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    // custom_id "tally:<value>".
    [ComponentInteraction("tally")]
    public string Tally([ComponentInteractionParameter(TypeReaderType = typeof(ThrowingComponentTypeReader))] string value) => value;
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
        ApplicationCommandInteractionDataOption option,
        AutocompleteInteractionContext context
    ) =>
        new(
            Fruits
                .Where(f => f.StartsWith(option.Value!, StringComparison.Ordinal))
                .Select(f => new ApplicationCommandOptionChoiceProperties(f, f))
        );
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
        ApplicationCommandInteractionDataOption option,
        HttpAutocompleteInteractionContext context
    ) => new([new ApplicationCommandOptionChoiceProperties("cherry", "cherry")]);
}

/// <summary>Describes a cached guild, or its absence, for the <c>Context.Guild</c> tests (M2-10).</summary>
public static class GuildDescription
{
    public const string None = "no guild";

    public static string Of(Guild? guild) =>
        guild is null
            ? None
            : $"{guild.Name}: {guild.Channels.Count} channels, {guild.Roles.Count} roles, {guild.Users.Count} cached users";
}

/// <summary>Application commands of a Gateway bot that read <c>Context.Guild</c>.</summary>
public sealed class GuildSlashModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("where", "Describes the guild")]
    public string Where() => GuildDescription.Of(Context.Guild);
}

/// <summary>A command only a user installation offers, that reads <c>Context.Guild</c> (M2-13B).</summary>
public sealed class UserInstallSlashModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("whereami", "Describes the guild", IntegrationTypes = [ApplicationIntegrationType.UserInstall])]
    public string Where() => GuildDescription.Of(Context.Guild);
}

/// <summary>Commands restricted by what their attributes register (M2-11B): a permission, an age restriction.</summary>
public sealed class RestrictedSlashModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("ban", "Bans someone", DefaultGuildPermissions = Permissions.BanUsers)]
    public string Ban() => "banned";

    [SlashCommand("spicy", "Not for everyone", Nsfw = true)]
    public string Spicy() => "spicy";
}

/// <summary>A command only a user installation offers, in the private channels other than the DM with the bot (M2-13G).</summary>
public sealed class PrivateChannelSlashModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand(
        "whisper",
        "Describes the channel",
        IntegrationTypes = [ApplicationIntegrationType.UserInstall],
        Contexts = [InteractionContextType.DMChannel]
    )]
    public string Whisper() => $"{Context.User.Id} in {Context.Channel.Id}: {GuildDescription.Of(Context.Guild)}";
}

/// <summary>A user command of a Gateway bot that reads <c>Context.Guild</c>.</summary>
public sealed class GuildUserModule : ApplicationCommandModule<UserCommandContext>
{
    [UserCommand("Where")]
    public string Where() => GuildDescription.Of(Context.Guild);
}

/// <summary>A message command of a Gateway bot that reads <c>Context.Guild</c>.</summary>
public sealed class GuildMessageModule : ApplicationCommandModule<MessageCommandContext>
{
    [MessageCommand("Where")]
    public string Where() => GuildDescription.Of(Context.Guild);
}

/// <summary>A slash command of an HTTP bot that reads <c>Interaction.Guild</c> (the HTTP contexts have no <c>Guild</c>).</summary>
public sealed class HttpGuildSlashModule : ApplicationCommandModule<HttpSlashCommandContext>
{
    [SlashCommand("where", "Describes the guild")]
    public string Where() => GuildDescription.Of(Context.Interaction.Guild);
}

/// <summary>A button of a Gateway bot that reads <c>Context.Guild</c>, and opens a modal.</summary>
public sealed class GuildButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    [ComponentInteraction("where")]
    public string Where() => GuildDescription.Of(Context.Guild);

    [ComponentInteraction("form")]
    public ModalProperties Form() =>
        new("where", "Where", [new LabelProperties("Comment", new TextInputProperties("comment", TextInputStyle.Short))]);
}

/// <summary>A modal of a Gateway bot that reads <c>Context.Guild</c>.</summary>
public sealed class GuildModalModule : ComponentInteractionModule<ModalInteractionContext>
{
    [ComponentInteraction("where")]
    public string Where() => GuildDescription.Of(Context.Guild);
}

/// <summary>A button of an HTTP bot that reads <c>Interaction.Guild</c>.</summary>
public sealed class HttpGuildButtonModule : ComponentInteractionModule<HttpButtonInteractionContext>
{
    [ComponentInteraction("where")]
    public string Where() => GuildDescription.Of(Context.Interaction.Guild);
}

/// <summary>A service the tests resolve per execution.</summary>
public sealed class ScopedProbe : IDisposable
{
    public Guid Id { get; } = Guid.NewGuid();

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

/// <summary>A slash command that sends a panel of buttons, to start a component flow through the harness.</summary>
public sealed class PanelCommandModule : ApplicationCommandModule<SlashCommandContext>
{
    [SlashCommand("panel", "Sends a panel")]
    public InteractionMessageProperties Panel() =>
        new()
        {
            Content = "Panel",
            Components =
            [
                new ActionRowProperties([
                    new ButtonProperties("confirm", "Confirm", ButtonStyle.Success),
                    new ButtonProperties("feedback", "Feedback", ButtonStyle.Primary),
                ]),
            ],
        };
}

/// <summary>Buttons of a Gateway bot, one per behaviour the harness must report.</summary>
public sealed class ButtonModule : ComponentInteractionModule<ButtonInteractionContext>
{
    public const string ModuleFailure = "boom from the button";

    [ComponentInteraction("confirm")]
    public string Confirm() => $"confirmed by {Context.User.Username} on {Context.Message.Id}";

    // custom_id "vote:<n>": NetCord parses what follows its separator into the parameter.
    [ComponentInteraction("vote")]
    public string Vote(int choice) => $"vote {choice}";

    [ComponentInteraction("close")]
    public InteractionCallbackProperties Close() => InteractionCallback.ModifyMessage(m => m.Content = "Closed");

    [ComponentInteraction("feedback")]
    public ModalProperties Feedback() =>
        new("feedback", "Feedback", [new LabelProperties("Comment", new TextInputProperties("comment", TextInputStyle.Short))]);

    [ComponentInteraction("channel")]
    public async Task<string> Channel()
    {
        var channel = await Context.Client.Rest.GetChannelAsync(Context.Channel.Id);
        return $"#{((TextGuildChannel)channel).Name}";
    }

    [ComponentInteraction("boom")]
    public string Boom() => throw new InvalidOperationException(ModuleFailure);
}

/// <summary>The modal <see cref="ButtonModule.Feedback"/> opens.</summary>
public sealed class ModalModule : ComponentInteractionModule<ModalInteractionContext>
{
    [ComponentInteraction("feedback")]
    public string Feedback() => $"thanks {Context.User.Username}: {((TextInput)((Label)Context.Components[0]).Component).Value}";
}

/// <summary>A string select of a Gateway bot.</summary>
public sealed class StringMenuModule : ComponentInteractionModule<StringMenuInteractionContext>
{
    [ComponentInteraction("colors")]
    public string Colors() => $"colors {string.Join(',', Context.SelectedValues)}";
}

/// <summary>A user select of a Gateway bot.</summary>
public sealed class UserMenuModule : ComponentInteractionModule<UserMenuInteractionContext>
{
    [ComponentInteraction("who")]
    public string Who() => $"users {string.Join(',', Context.SelectedValues.Select(u => u.Username))}";
}

/// <summary>A role select of a Gateway bot.</summary>
public sealed class RoleMenuModule : ComponentInteractionModule<RoleMenuInteractionContext>
{
    [ComponentInteraction("roles")]
    public string Roles() => $"roles {string.Join(',', Context.SelectedValues.Select(r => r.Name))}";
}

/// <summary>A mentionable select of a Gateway bot.</summary>
public sealed class MentionableMenuModule : ComponentInteractionModule<MentionableMenuInteractionContext>
{
    [ComponentInteraction("ping")]
    public string Ping() =>
        $"mentions {string.Join(',', Context.SelectedValues.Select(m => m switch
    {
        Mentionable.User user => $"@{user.Value.Username}",
        Mentionable.Role role => $"&{role.Value.Name}",
        _ => "?",
    }))}";
}

/// <summary>A channel select of a Gateway bot.</summary>
public sealed class ChannelMenuModule : ComponentInteractionModule<ChannelMenuInteractionContext>
{
    [ComponentInteraction("where")]
    public string Where() => $"channels {string.Join(',', Context.SelectedValues.Select(c => c.Id))}";
}

/// <summary>Every message component of a Gateway bot, in one service.</summary>
public sealed class AnyComponentModule : ComponentInteractionModule<MessageComponentInteractionContext>
{
    [ComponentInteraction("confirm")]
    public string Confirm() => $"{Context.Interaction.GetType().Name} confirm";

    [ComponentInteraction("colors")]
    public string Colors() => $"{Context.Interaction.GetType().Name} colors";
}

/// <summary>Every component and modal of a Gateway bot, in one service.</summary>
public sealed class ComponentEverythingModule : ComponentInteractionModule<ComponentInteractionContext>
{
    [ComponentInteraction("feedback")]
    public string Feedback() => $"{Context.Interaction.GetType().Name} feedback";
}

/// <summary>Buttons of an HTTP bot.</summary>
public sealed class HttpButtonModule : ComponentInteractionModule<HttpButtonInteractionContext>
{
    [ComponentInteraction("confirm")]
    public string Confirm() => $"confirmed by {Context.User.Username}";

    // The HTTP bot's client is the harness's REST client.
    [ComponentInteraction("channel")]
    public async Task<string> Channel()
    {
        var channel = await Context.Client.GetChannelAsync(Context.Channel.Id);
        return $"#{((TextGuildChannel)channel).Name}";
    }
}

/// <summary>A button whose module takes a service of the provider.</summary>
public sealed class ProbeButtonModule(ScopedProbe probe) : ComponentInteractionModule<ButtonInteractionContext>
{
    [ComponentInteraction("confirm")]
    public string Confirm() => $"probe {probe.Id}";
}

/// <summary>A custom button context of a Gateway bot, built by a factory with the scope's provider.</summary>
public sealed class PanelContext(ButtonInteraction interaction, GatewayClient client, IServiceProvider? services)
    : ButtonInteractionContext(interaction, client)
{
    public IServiceProvider? Services => services;
}

/// <summary>A module of the custom button context.</summary>
public sealed class PanelContextModule : ComponentInteractionModule<PanelContext>
{
    [ComponentInteraction("confirm")]
    public string Confirm() => $"probe {((ScopedProbe)Context.Services!.GetService(typeof(ScopedProbe))!).Id}";
}

/// <summary>A custom modal context of an HTTP bot.</summary>
public sealed class HttpFormContext(ModalInteraction interaction, RestClient client) : HttpModalInteractionContext(interaction, client);

/// <summary>A module of the custom HTTP modal context.</summary>
public sealed class HttpFormModule : ComponentInteractionModule<HttpFormContext>
{
    [ComponentInteraction("feedback")]
    public string Feedback() => $"thanks {Context.User.Username}";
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
