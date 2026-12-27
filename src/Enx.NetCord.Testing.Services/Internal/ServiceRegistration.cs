using NetCord;
using NetCord.Services;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>The families of services; two services of one family must not accept the same interaction (ADR 0008, § 4).</summary>
internal enum ServiceFamily
{
    /// <summary>An <see cref="ApplicationCommandService{TContext}"/>.</summary>
    ApplicationCommands,

    /// <summary>A <see cref="ComponentInteractionService{TContext}"/>: message components and modal submissions.</summary>
    ComponentInteractions,
}

/// <summary>Runs one interaction against a NetCord service: builds the context, then calls the service.</summary>
/// <param name="interaction">The interaction NetCord read from the fake's payload, of the registration's interaction type.</param>
/// <param name="clients">The harness's client.</param>
/// <param name="services">The provider of the execution's scope, or <see langword="null"/>.</param>
/// <returns>NetCord's execution result.</returns>
internal delegate ValueTask<IExecutionResult> ServiceExecutor(Interaction interaction, HarnessClients clients, IServiceProvider? services);

/// <summary>One NetCord service added to a harness, with what routing needs to know about it (ADR 0008, § 4; <c>services.md</c>, « Routage »).</summary>
internal sealed class ServiceRegistration
{
    private ServiceRegistration(
        ServiceFamily family,
        InteractionTransport transport,
        Type interactionType,
        string description,
        ServiceExecutor execute
    )
    {
        Family = family;
        Transport = transport;
        InteractionType = interactionType;
        Description = description;
        Execute = execute;
    }

    /// <summary>Gets the family of the service.</summary>
    public ServiceFamily Family { get; }

    /// <summary>Gets the transport the context of the service implies.</summary>
    public InteractionTransport Transport { get; }

    /// <summary>Gets the type of the interactions the context takes; the service receives every interaction of this type.</summary>
    public Type InteractionType { get; }

    /// <summary>Gets a readable name of the service, for the messages of the harness.</summary>
    public string Description { get; }

    /// <summary>Gets the delegate that runs an interaction of <see cref="InteractionType"/>.</summary>
    public ServiceExecutor Execute { get; }

    /// <summary>Gets the delegate that runs an autocompletion, or <see langword="null"/> when the service has no autocomplete context of its transport.</summary>
    public ServiceExecutor? ExecuteAutocomplete { get; private init; }

    /// <summary>Gets the application command service whose commands <c>BuildAsync</c> registers, or <see langword="null"/> for another family.</summary>
    public IApplicationCommandService? CommandService { get; private init; }

    /// <summary>Gets whether the service receives this interaction.</summary>
    /// <param name="interaction">The interaction NetCord read.</param>
    /// <returns><see langword="true"/> when the interaction is of <see cref="InteractionType"/>.</returns>
    public bool Accepts(Interaction interaction) => InteractionType.IsInstanceOfType(interaction);

    /// <summary>Gets whether two services of one family could receive the same interaction.</summary>
    /// <param name="other">The other registration.</param>
    /// <returns><see langword="true"/> when one interaction type derives from the other.</returns>
    public bool Overlaps(ServiceRegistration other) =>
        Family == other.Family
        && (InteractionType.IsAssignableFrom(other.InteractionType) || other.InteractionType.IsAssignableFrom(InteractionType));

    /// <summary>Registers an application command service whose context the harness builds with <paramref name="createContext"/>.</summary>
    /// <typeparam name="TInteraction">The interaction type the context takes.</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service.</param>
    /// <param name="transport">The transport the context implies.</param>
    /// <param name="createContext">Builds the context from the interaction, the harness's client and the scope's provider.</param>
    /// <returns>The registration.</returns>
    public static ServiceRegistration ForApplicationCommands<TInteraction, TContext>(
        ApplicationCommandService<TContext> service,
        InteractionTransport transport,
        Func<TInteraction, HarnessClients, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext =>
        new(
            ServiceFamily.ApplicationCommands,
            transport,
            typeof(TInteraction),
            $"ApplicationCommandService<{typeof(TContext).Name}>",
            (interaction, clients, services) => service.ExecuteAsync(createContext((TInteraction)interaction, clients, services), services)
        )
        {
            CommandService = service,
            ExecuteAutocomplete = AutocompleteOf(service, transport),
        };

    /// <summary>Registers a component interaction service whose context the harness builds with <paramref name="createContext"/>.</summary>
    /// <remarks>Nothing to register with Discord: <see cref="CommandService"/> stays <see langword="null"/> and <c>BuildAsync</c> sends nothing for it.</remarks>
    /// <typeparam name="TInteraction">The interaction type the context takes (a message component or a modal submission).</typeparam>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service.</param>
    /// <param name="transport">The transport the context implies.</param>
    /// <param name="createContext">Builds the context from the interaction, the harness's client and the scope's provider.</param>
    /// <returns>The registration.</returns>
    public static ServiceRegistration ForComponentInteractions<TInteraction, TContext>(
        ComponentInteractionService<TContext> service,
        InteractionTransport transport,
        Func<TInteraction, HarnessClients, IServiceProvider?, TContext> createContext
    )
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext =>
        new(
            ServiceFamily.ComponentInteractions,
            transport,
            typeof(TInteraction),
            $"ComponentInteractionService<{typeof(TContext).Name}>",
            (interaction, clients, services) => service.ExecuteAsync(createContext((TInteraction)interaction, clients, services), services)
        );

    // The autocomplete context is read on the instance, without reflection: NetCord provides one per transport (services.md, « Autocomplétion »).
    // A service with an autocomplete context of the other transport, or a custom one, has none here.
    private static ServiceExecutor? AutocompleteOf<TContext>(ApplicationCommandService<TContext> service, InteractionTransport transport)
        where TContext : IApplicationCommandContext =>
        (transport, service) switch
        {
            (InteractionTransport.Gateway, ApplicationCommandService<TContext, AutocompleteInteractionContext> gateway) => (
                interaction,
                clients,
                services
            ) =>
                gateway.ExecuteAutocompleteAsync(
                    new AutocompleteInteractionContext((AutocompleteInteraction)interaction, clients.Gateway),
                    services
                ),
            (InteractionTransport.Http, ApplicationCommandService<TContext, HttpAutocompleteInteractionContext> http) => (
                interaction,
                clients,
                services
            ) =>
                http.ExecuteAutocompleteAsync(
                    new HttpAutocompleteInteractionContext((AutocompleteInteraction)interaction, clients.Rest),
                    services
                ),
            _ => null,
        };
}
