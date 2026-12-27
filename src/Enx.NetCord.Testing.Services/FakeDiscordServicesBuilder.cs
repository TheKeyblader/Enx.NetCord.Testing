using Enx.NetCord.Testing.Services.Internal;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.Commands;
using NetCord.Services.ComponentInteractions;

namespace Enx.NetCord.Testing.Services;

/// <summary>Describes a harness that runs the bot's NetCord services against a fake; obtained from <c>discord.Services()</c>.</summary>
/// <remarks>
/// <para>
/// The test builds its services as its bot does (<c>AddModule</c>, delegate builders, configuration) and passes the instances; the harness never
/// calls <c>AddModule</c> nor reads an assembly. The context of the first service fixes the transport of the harness: a context that takes a
/// <see cref="GatewayClient"/> runs as a Gateway bot (initial responses through the REST callback route), an <c>Http…</c> context as an HTTP
/// bot (initial responses inline). A bot is one or the other: a service of the other transport is refused.
/// </para>
/// <para>
/// The gateway client of a Gateway bot stays disconnected, its cache empty, unless <see cref="ConnectGateway"/> or a text command service
/// (<c>AddCommands</c>) asks for the connection: the harness then receives messages and interactions as events.
/// </para>
/// <para>A builder is used once: <see cref="BuildAsync"/> consumes it.</para>
/// </remarks>
public sealed class FakeDiscordServicesBuilder
{
    private readonly FakeDiscord _discord;
    private readonly List<ServiceRegistration> _registrations = [];
    private IServiceProvider? _services;
    private ulong? _guildId;
    private InteractionTransport? _transport;
    private TextCommandRegistration? _textCommands;
    private GatewayClientConfiguration? _gatewayConfiguration;
    private bool _connect;
    private bool _built;

    internal FakeDiscordServicesBuilder(FakeDiscord discord)
    {
        _discord = discord;
    }

    /// <summary>Sets the provider handed to modules and contexts; the caller keeps ownership.</summary>
    /// <remarks>
    /// When the provider resolves <c>IServiceScopeFactory</c>, each execution runs in a new asynchronous scope, disposed before
    /// <see cref="FakeDiscordServices.ExecuteAsync"/> or <see cref="FakeDiscordServices.WaitForCommandAsync"/> returns, as
    /// NetCord.Hosting.Services does; otherwise the provider is passed as is. The harness registers nothing in it. Without a
    /// provider, NetCord's services receive <see langword="null"/>. A client registered in the provider is not the context's
    /// client: the harness always uses its own.
    /// </remarks>
    /// <param name="services">The provider.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The builder was already used.</exception>
    public FakeDiscordServicesBuilder UseServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        ThrowIfBuilt();
        _services = services;
        return this;
    }

    /// <summary>Registers application commands in one guild instead of globally.</summary>
    /// <remarks>The application must be installed in the guild, with or without its bot user; otherwise the registration of <see cref="BuildAsync"/> fails as Discord answers it.</remarks>
    /// <param name="guildId">The ID of the guild.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="guildId"/> is zero.</exception>
    /// <exception cref="InvalidOperationException">The builder was already used.</exception>
    public FakeDiscordServicesBuilder RegisterCommandsInGuild(ulong guildId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(guildId);
        ThrowIfBuilt();
        _guildId = guildId;
        return this;
    }

    /// <summary>Connects the harness's gateway client during <see cref="BuildAsync"/>, with the bot's configuration (transport replaced by the fake's).</summary>
    /// <remarks>
    /// <para>
    /// The harness runs as a Gateway bot whose client is ready when <see cref="BuildAsync"/> returns: its cache is filled, and
    /// <see cref="FakeDiscordServices.ExecuteAsync"/> sends the interactions by <c>INTERACTION_CREATE</c>.
    /// </para>
    /// <para>
    /// The configuration is never modified, and is passed as <see cref="FakeDiscord.CreateGatewayClient"/> takes it: one that leaves
    /// <see cref="GatewayClientConfiguration.Intents"/> <see langword="null"/> gets NetCord's default, without <c>MessageContent</c>. Without
    /// configuration, the harness uses NetCord's defaults, plus <c>MessageContent</c> when it has a text command service. The last call wins.
    /// </para>
    /// <para>
    /// The logger of the configuration receives the exception of a module (or of a precondition, a context factory or the scope) that handles an
    /// interaction, as NetCord logs that of any handler. When the test sends the interaction with <see cref="InteractionRequest.DispatchAsync"/>
    /// itself, that method rethrows it, or <see cref="FakeDiscordInteractions.WaitForAsync"/> when the module had suspended. An interaction no
    /// service of the harness takes only fails <see cref="FakeDiscordServices.ExecuteAsync"/>.
    /// </para>
    /// </remarks>
    /// <param name="configuration">The configuration of the client, or <see langword="null"/> for the defaults.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="InvalidOperationException">The builder was already used, or the harness runs as an HTTP bot.</exception>
    public FakeDiscordServicesBuilder ConnectGateway(GatewayClientConfiguration? configuration = null)
    {
        ThrowIfBuilt();
        UseTransport(InteractionTransport.Gateway, "the gateway connection");
        _connect = true;
        _gatewayConfiguration = configuration;
        return this;
    }

    /// <summary>Adds the text command service, run for each received message that starts with the prefix; connects the gateway client.</summary>
    /// <remarks>
    /// <para>
    /// The rule is the <c>Prefix</c> of NetCord.Hosting.Services: the message of a bot is never a command. The prefix is compared by ordinal. For
    /// several prefixes, a mention or a prefix per guild, pass the bot's prefix function to the other overload.
    /// </para>
    /// <para>
    /// The connection is the one of <see cref="ConnectGateway"/>, whose configuration is kept whatever the order of the calls. The test reads the
    /// outcome of a message with <see cref="FakeDiscordServices.WaitForCommandAsync"/>.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContext">The context of the service: <see cref="CommandContext"/>.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="prefix">The prefix, not empty.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="prefix"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="prefix"/> is empty.</exception>
    /// <exception cref="NotSupportedException">The context is not <see cref="CommandContext"/>; pass a context factory.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or it already has a text command service.
    /// </exception>
    public FakeDiscordServicesBuilder AddCommands<TContext>(CommandService<TContext> service, string prefix)
        where TContext : ICommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ThrowIfBuilt();
        return Add(TextCommandRegistration.For(service, TextCommandRegistration.PrefixOf(prefix), KnownCommandContext<TContext>()));
    }

    /// <summary>
    /// Adds the text command service with the bot's prefix function: the prefix length, or a negative value when the message is not a command;
    /// connects the gateway client.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The function is the <c>GetPrefixLengthAsync</c> of NetCord.Hosting.Services, called for every message received, those of bots included.
    /// Its provider is the one of the execution's scope, <see langword="null"/> without <see cref="UseServices"/>: NetCord.Hosting.Services types
    /// it non-null, so the compiler warns when the bot's function is passed unchanged.
    /// </para>
    /// <para>The connection and the reading of the outcome are those of <see cref="AddCommands{TContext}(CommandService{TContext}, string)"/>.</para>
    /// </remarks>
    /// <typeparam name="TContext">The context of the service: <see cref="CommandContext"/>.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="getPrefixLength">The prefix function.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="getPrefixLength"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The context is not <see cref="CommandContext"/>; pass a context factory.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or it already has a text command service.
    /// </exception>
    public FakeDiscordServicesBuilder AddCommands<TContext>(
        CommandService<TContext> service,
        Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>> getPrefixLength
    )
        where TContext : ICommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(getPrefixLength);
        ThrowIfBuilt();
        return Add(
            TextCommandRegistration.For(service, TextCommandRegistration.PrefixOf(getPrefixLength), KnownCommandContext<TContext>())
        );
    }

    /// <summary>Adds the text command service with a custom context, run for each received message that starts with the prefix.</summary>
    /// <remarks>
    /// The prefix and the connection are those of <see cref="AddCommands{TContext}(CommandService{TContext}, string)"/>. The factory receives the
    /// message, the harness's gateway client and the provider of the execution's scope (<see langword="null"/> without <see cref="UseServices"/>).
    /// </remarks>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="prefix">The prefix, not empty.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="prefix"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or it already has a text command service.
    /// </exception>
    public FakeDiscordServicesBuilder AddCommands<TContext>(
        CommandService<TContext> service,
        string prefix,
        Func<Message, GatewayClient, IServiceProvider?, TContext> createContext
    )
        where TContext : ICommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentException.ThrowIfNullOrEmpty(prefix);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(TextCommandRegistration.For(service, TextCommandRegistration.PrefixOf(prefix), createContext));
    }

    /// <summary>Adds the text command service with a custom context and the bot's prefix function.</summary>
    /// <remarks>
    /// The prefix function and the connection are those of
    /// <see cref="AddCommands{TContext}(CommandService{TContext}, Func{Message, GatewayClient, IServiceProvider?, ValueTask{int}})"/>. The factory
    /// receives the message, the harness's gateway client and the provider of the execution's scope (<see langword="null"/> without
    /// <see cref="UseServices"/>).
    /// </remarks>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="getPrefixLength">The prefix function.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or it already has a text command service.
    /// </exception>
    public FakeDiscordServicesBuilder AddCommands<TContext>(
        CommandService<TContext> service,
        Func<Message, GatewayClient, IServiceProvider?, ValueTask<int>> getPrefixLength,
        Func<Message, GatewayClient, IServiceProvider?, TContext> createContext
    )
        where TContext : ICommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(getPrefixLength);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(TextCommandRegistration.For(service, TextCommandRegistration.PrefixOf(getPrefixLength), createContext));
    }

    /// <summary>Adds an application command service whose context is a NetCord context.</summary>
    /// <remarks>
    /// Recognized contexts: <c>ApplicationCommandContext</c>, <c>SlashCommandContext</c>, <c>UserCommandContext</c>, <c>MessageCommandContext</c>,
    /// <c>EntryPointCommandContext</c> and their <c>Http…</c> twins. Autocompletion is handled when the service is an
    /// <c>ApplicationCommandService&lt;TContext, AutocompleteInteractionContext&gt;</c> (Gateway) or
    /// <c>ApplicationCommandService&lt;TContext, HttpAutocompleteInteractionContext&gt;</c> (HTTP).
    /// </remarks>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The context is not provided by NetCord; pass a context factory.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the context's transport differs from the harness's, or another application command service already receives
    /// the same interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddApplicationCommands<TContext>(ApplicationCommandService<TContext> service)
        where TContext : IApplicationCommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ThrowIfBuilt();
        var registration = KnownContexts.ApplicationCommands(service)
            ?? throw new NotSupportedException(
                $"'{typeof(TContext).FullName}' is not a context NetCord provides; pass a context factory to "
                    + "AddApplicationCommands(service, createContext) for a Gateway bot, or to AddHttpApplicationCommands(service, createContext) for an HTTP bot."
            );
        return Add(registration);
    }

    /// <summary>Adds an application command service with a custom context, run as a Gateway bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/>; the factory receives it with the harness's gateway client
    /// (its REST client targets the fake; connected only with <see cref="ConnectGateway"/>) and the provider of the execution's scope.
    /// </remarks>
    /// <typeparam name="TInteraction">The interaction type the context takes.</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="createContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or another application command service already receives the same interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddApplicationCommands<TInteraction, TContext>(
        ApplicationCommandService<TContext> service,
        Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(
            ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
                service,
                InteractionTransport.Gateway,
                (interaction, clients, services) => createContext(interaction, clients.Gateway, services)
            )
        );
    }

    /// <summary>Adds an application command service with a custom context, run as an HTTP bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/>; the factory receives it with the harness's REST client and the
    /// provider of the execution's scope.
    /// </remarks>
    /// <typeparam name="TInteraction">The interaction type the context takes.</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="createContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as a Gateway bot, or another application command service already receives the same interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddHttpApplicationCommands<TInteraction, TContext>(
        ApplicationCommandService<TContext> service,
        Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(
            ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
                service,
                InteractionTransport.Http,
                (interaction, clients, services) => createContext(interaction, clients.Rest, services)
            )
        );
    }

    /// <summary>Adds a component interaction service (buttons, select menus, modals) whose context is a NetCord context.</summary>
    /// <remarks>
    /// <para>
    /// Recognized contexts: <c>ComponentInteractionContext</c> (every component and modal), <c>MessageComponentInteractionContext</c> (every
    /// message component), <c>ButtonInteractionContext</c>, <c>StringMenuInteractionContext</c>, <c>EntityMenuInteractionContext</c> (user, role,
    /// mentionable and channel menus), <c>UserMenuInteractionContext</c>, <c>RoleMenuInteractionContext</c>,
    /// <c>MentionableMenuInteractionContext</c>, <c>ChannelMenuInteractionContext</c>, <c>ModalInteractionContext</c> and their <c>Http…</c> twins.
    /// </para>
    /// <para>
    /// The service receives every interaction its context takes and finds the handler by the custom ID itself: an unknown custom ID is NetCord's
    /// <c>NotFoundResult</c>, returned in <see cref="ServiceExecutionResult.Execution"/>. A component interaction service registers nothing with
    /// Discord: <see cref="BuildAsync"/> sends no request for it.
    /// </para>
    /// </remarks>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The context is not provided by NetCord; pass a context factory.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the context's transport differs from the harness's, or another component interaction service already
    /// receives the same interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddComponentInteractions<TContext>(ComponentInteractionService<TContext> service)
        where TContext : IComponentInteractionContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ThrowIfBuilt();
        var registration = KnownContexts.ComponentInteractions(service)
            ?? throw new NotSupportedException(
                $"'{typeof(TContext).FullName}' is not a context NetCord provides; pass a context factory to "
                    + "AddComponentInteractions(service, createContext) for a Gateway bot, or to AddHttpComponentInteractions(service, createContext) for an HTTP bot."
            );
        return Add(registration);
    }

    /// <summary>Adds a component interaction service with a custom context, run as a Gateway bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/> (for example <c>ButtonInteraction</c>, or
    /// <c>ModalInteraction</c>); the factory receives it with the harness's gateway client (its REST client targets the fake; connected only with
    /// <see cref="ConnectGateway"/>) and the provider of the execution's scope.
    /// </remarks>
    /// <typeparam name="TInteraction">The interaction type the context takes.</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="createContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as an HTTP bot, or another component interaction service already receives the same
    /// interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddComponentInteractions<TInteraction, TContext>(
        ComponentInteractionService<TContext> service,
        Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(
            ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
                service,
                InteractionTransport.Gateway,
                (interaction, clients, services) => createContext(interaction, clients.Gateway, services)
            )
        );
    }

    /// <summary>Adds a component interaction service with a custom context, run as an HTTP bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/>; the factory receives it with the harness's REST client and
    /// the provider of the execution's scope.
    /// </remarks>
    /// <typeparam name="TInteraction">The interaction type the context takes.</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service, with its modules already added.</param>
    /// <param name="createContext">Builds the context.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="createContext"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The builder was already used, the harness runs as a Gateway bot, or another component interaction service already receives the same
    /// interactions.
    /// </exception>
    public FakeDiscordServicesBuilder AddHttpComponentInteractions<TInteraction, TContext>(
        ComponentInteractionService<TContext> service,
        Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(
            ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
                service,
                InteractionTransport.Http,
                (interaction, clients, services) => createContext(interaction, clients.Rest, services)
            )
        );
    }

    /// <summary>Creates the client, connects it if asked, registers the application commands against the fake and returns the harness.</summary>
    /// <remarks>
    /// <para>
    /// The client is <see cref="FakeDiscord.CreateGatewayClient"/> for a Gateway bot, <see cref="FakeDiscord.CreateRestClient"/> for an HTTP bot.
    /// With <see cref="ConnectGateway"/> or a text command service, the gateway client is then started and ready when this method returns, so that
    /// a message created afterwards reaches the harness; otherwise it is never started.
    /// </para>
    /// <para>
    /// Every application command service is given, in the order they were added, to one NetCord
    /// <see cref="ApplicationCommandServiceManager"/>, then one <c>RegisterCommandsAsync</c> sends them all in one request, globally or in the
    /// guild of <see cref="RegisterCommandsInGuild"/>: a real request of the fake, recorded in <see cref="FakeDiscord.Recorded"/>. Without
    /// application command service (component interaction or text command services only), nothing is sent, so a registry the test filled is
    /// kept. A refused connection registers nothing; a refused connection or registration propagates its exception and disposes the client.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Cancels the connection and the registration.</param>
    /// <returns>The harness; the caller disposes it before the fake.</returns>
    /// <exception cref="InvalidOperationException">
    /// No service was added, or the builder was already used; or the harness has text commands and its configuration requests neither
    /// <c>GuildMessages</c> nor <c>DirectMessages</c>; or the fake refused the session, for example <c>4014</c> for a privileged intent
    /// <see cref="FakeDiscordOptions.PrivilegedIntents"/> does not allow.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="RestException">The fake refused the registration (for example <c>50001</c> in a guild where the application is not installed).</exception>
    public async Task<FakeDiscordServices> BuildAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfBuilt();
        if (_registrations.Count == 0 && _textCommands is null)
        {
            throw new InvalidOperationException(
                "No service was added to the harness; add one with AddApplicationCommands, AddComponentInteractions or AddCommands."
            );
        }

        var transport = _transport ?? throw new InvalidOperationException("The services of the harness did not fix its transport.");
        var configuration = _gatewayConfiguration;
        if (_textCommands is not null)
        {
            // Without a configuration only: the bot's own is never changed, even when it forgets an intent.
            configuration ??= new GatewayClientConfiguration { Intents = GatewayIntents.AllNonPrivileged | GatewayIntents.MessageContent };
            var intents = HarnessClients.IntentsOf(configuration);
            if ((intents & (GatewayIntents.GuildMessages | GatewayIntents.DirectMessages)) == 0)
            {
                throw new InvalidOperationException(
                    "Text commands are run from MESSAGE_CREATE, but the gateway configuration requests neither GuildMessages nor DirectMessages "
                        + $"(intents: {intents})."
                );
            }
        }

        _built = true;
        var clients = HarnessClients.Create(_discord, transport, configuration);
        var harness = new FakeDiscordServices(_discord, transport, [.. _registrations], _textCommands, clients, _services);
        try
        {
            // Before the registration: a refused connection leaves the registry untouched.
            if (_connect)
            {
                await harness.ConnectAsync(cancellationToken).ConfigureAwait(false);
            }

            var commandServices = _registrations.Where(r => r.CommandService is not null).Select(r => r.CommandService!).ToArray();
            if (commandServices.Length > 0)
            {
                // One request for every service: each overwrite replaces the whole list (ADR 0008, § 3).
                var manager = new ApplicationCommandServiceManager();
                foreach (var service in commandServices)
                {
                    manager.AddService(service);
                }

                await manager
                    .RegisterCommandsAsync(clients.Rest, _discord.ApplicationId, _guildId, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            await harness.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return harness;
    }

    private static Func<Message, GatewayClient, IServiceProvider?, TContext> KnownCommandContext<TContext>()
        where TContext : ICommandContext =>
        TextCommandRegistration.KnownContext<TContext>()
        ?? throw new NotSupportedException(
            $"'{typeof(TContext).FullName}' is not a context NetCord provides; pass a context factory to "
                + "AddCommands(service, prefix, createContext) or to AddCommands(service, getPrefixLength, createContext)."
        );

    private FakeDiscordServicesBuilder Add(TextCommandRegistration registration)
    {
        if (_textCommands is { } existing)
        {
            throw new InvalidOperationException(
                $"The harness already has a text command service ({existing.Description}); a harness runs one. Create another harness for another service."
            );
        }

        UseTransport(InteractionTransport.Gateway, registration.Description);
        _textCommands = registration;
        _connect = true;
        return this;
    }

    private void UseTransport(InteractionTransport transport, string description)
    {
        if (_transport is { } current && current != transport)
        {
            throw new InvalidOperationException(
                $"The harness runs as {Describe(current)}, and {description} runs as {Describe(transport)}: "
                    + "a bot uses one transport. Create one harness per transport."
            );
        }

        _transport = transport;
    }

    private FakeDiscordServicesBuilder Add(ServiceRegistration registration)
    {
        UseTransport(registration.Transport, registration.Description);

        if (_registrations.FirstOrDefault(registration.Overlaps) is { } existing)
        {
            throw new InvalidOperationException(
                $"{registration.Description} would receive the same interactions as {existing.Description} "
                    + $"({registration.InteractionType.Name} and {existing.InteractionType.Name}): only one service may handle an interaction."
            );
        }

        _registrations.Add(registration);
        return this;
    }

    private static string Describe(InteractionTransport transport) =>
        transport == InteractionTransport.Gateway ? "a Gateway bot" : "an HTTP bot";

    private void ThrowIfBuilt()
    {
        if (_built)
        {
            throw new InvalidOperationException("This builder was already used; call discord.Services() for another harness.");
        }
    }
}
