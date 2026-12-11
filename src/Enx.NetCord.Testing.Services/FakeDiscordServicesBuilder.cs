using Enx.NetCord.Testing.Services.Internal;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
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
/// <para>A builder is used once: <see cref="BuildAsync"/> consumes it.</para>
/// </remarks>
public sealed class FakeDiscordServicesBuilder
{
    private readonly FakeDiscord _discord;
    private readonly List<ServiceRegistration> _registrations = [];
    private IServiceProvider? _services;
    private ulong? _guildId;
    private bool _built;

    internal FakeDiscordServicesBuilder(FakeDiscord discord)
    {
        _discord = discord;
    }

    /// <summary>Sets the provider handed to modules and contexts; the caller keeps ownership.</summary>
    /// <remarks>
    /// When the provider resolves <c>IServiceScopeFactory</c>, each execution runs in a new asynchronous scope, disposed before
    /// <see cref="FakeDiscordServices.ExecuteAsync"/> returns, as NetCord.Hosting.Services does; otherwise the provider is passed as is. The harness
    /// registers nothing in it. Without a provider, NetCord's services receive <see langword="null"/>. A client registered in the provider is not
    /// the context's client: the harness always uses its own.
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
    /// <remarks>The bot must be a member of the guild; otherwise the registration of <see cref="BuildAsync"/> fails as Discord answers it.</remarks>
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
                + "AddApplicationCommands(service, createContext) for a Gateway bot, or to AddHttpApplicationCommands(service, createContext) for an HTTP bot.");
        return Add(registration);
    }

    /// <summary>Adds an application command service with a custom context, run as a Gateway bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/>; the factory receives it with the harness's gateway client
    /// (never started, its REST client targets the fake) and the provider of the execution's scope.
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
        ApplicationCommandService<TContext> service, Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext)
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
            service, InteractionTransport.Gateway, (interaction, clients, services) => createContext(interaction, clients.Gateway, services)));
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
        ApplicationCommandService<TContext> service, Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext)
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
            service, InteractionTransport.Http, (interaction, clients, services) => createContext(interaction, clients.Rest, services)));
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
                + "AddComponentInteractions(service, createContext) for a Gateway bot, or to AddHttpComponentInteractions(service, createContext) for an HTTP bot.");
        return Add(registration);
    }

    /// <summary>Adds a component interaction service with a custom context, run as a Gateway bot.</summary>
    /// <remarks>
    /// The service receives every interaction of <typeparamref name="TInteraction"/> (for example <c>ButtonInteraction</c>, or
    /// <c>ModalInteraction</c>); the factory receives it with the harness's gateway client (never started, its REST client targets the fake) and
    /// the provider of the execution's scope.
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
        ComponentInteractionService<TContext> service, Func<TInteraction, GatewayClient, IServiceProvider?, TContext> createContext)
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
            service, InteractionTransport.Gateway, (interaction, clients, services) => createContext(interaction, clients.Gateway, services)));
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
        ComponentInteractionService<TContext> service, Func<TInteraction, RestClient, IServiceProvider?, TContext> createContext)
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(createContext);
        ThrowIfBuilt();
        return Add(ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
            service, InteractionTransport.Http, (interaction, clients, services) => createContext(interaction, clients.Rest, services)));
    }

    /// <summary>Creates the client, registers the application commands against the fake and returns the harness.</summary>
    /// <remarks>
    /// The client is <see cref="FakeDiscord.CreateGatewayClient"/> (never started) for a Gateway bot, <see cref="FakeDiscord.CreateRestClient"/>
    /// for an HTTP bot. Every application command service is given, in the order they were added, to one NetCord
    /// <see cref="ApplicationCommandServiceManager"/>, then one <c>RegisterCommandsAsync</c> sends them all in one request, globally or in the
    /// guild of <see cref="RegisterCommandsInGuild"/>: a real request of the fake, recorded in <see cref="FakeDiscord.Recorded"/>. Without
    /// application command service (a harness of component interaction services only), nothing is sent, so a registry the test filled is
    /// kept. A refused registration propagates NetCord's exception and disposes the client.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the registration.</param>
    /// <returns>The harness; the caller disposes it before the fake.</returns>
    /// <exception cref="InvalidOperationException">No service was added, or the builder was already used.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="RestException">The fake refused the registration (for example <c>50001</c> in a guild the bot is not in).</exception>
    public async Task<FakeDiscordServices> BuildAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfBuilt();
        if (_registrations.Count == 0)
        {
            throw new InvalidOperationException("No service was added to the harness; add one with AddApplicationCommands or AddComponentInteractions.");
        }

        _built = true;
        var transport = _registrations[0].Transport;
        var clients = HarnessClients.Create(_discord, transport);
        try
        {
            var commandServices = _registrations.Where(r => r.CommandService is not null).Select(r => r.CommandService!).ToArray();
            if (commandServices.Length > 0)
            {
                // One request for every service: each overwrite replaces the whole list (ADR 0008, § 3).
                var manager = new ApplicationCommandServiceManager();
                foreach (var service in commandServices)
                {
                    manager.AddService(service);
                }

                await manager.RegisterCommandsAsync(clients.Rest, _discord.ApplicationId, _guildId, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch
        {
            clients.Dispose();
            throw;
        }

        return new FakeDiscordServices(transport, [.. _registrations], clients, _services);
    }

    private FakeDiscordServicesBuilder Add(ServiceRegistration registration)
    {
        if (_registrations.Count > 0 && _registrations[0].Transport != registration.Transport)
        {
            throw new InvalidOperationException(
                $"The harness runs as {Describe(_registrations[0].Transport)}, and {registration.Description} runs as {Describe(registration.Transport)}: "
                + "a bot uses one transport. Create one harness per transport.");
        }

        if (_registrations.FirstOrDefault(registration.Overlaps) is { } existing)
        {
            throw new InvalidOperationException(
                $"{registration.Description} would receive the same interactions as {existing.Description} "
                + $"({registration.InteractionType.Name} and {existing.InteractionType.Name}): only one service may handle an interaction.");
        }

        _registrations.Add(registration);
        return this;
    }

    private static string Describe(InteractionTransport transport)
        => transport == InteractionTransport.Gateway ? "a Gateway bot" : "an HTTP bot";

    private void ThrowIfBuilt()
    {
        if (_built)
        {
            throw new InvalidOperationException("This builder was already used; call discord.Services() for another harness.");
        }
    }
}
