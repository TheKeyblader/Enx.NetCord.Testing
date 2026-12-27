using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using NetCord.Services.ComponentInteractions;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>
/// The contexts NetCord provides, recognized without a factory: <c>typeof(TContext)</c> gives the transport, the interaction type and the
/// constructor (ADR 0008, § 4; <c>services.md</c>, « Table des contextes »). Exact types only, without reflection: a context derived from one of
/// them is a custom context, built by a factory.
/// </summary>
internal static class KnownContexts
{
    /// <summary>Registers an application command service whose context NetCord provides.</summary>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service.</param>
    /// <returns>The registration, or <see langword="null"/> when NetCord does not provide <typeparamref name="TContext"/>.</returns>
    public static ServiceRegistration? ApplicationCommands<TContext>(ApplicationCommandService<TContext> service)
        where TContext : IApplicationCommandContext
    {
        var type = typeof(TContext);

        // Gateway contexts: (interaction, GatewayClient).
        if (type == typeof(ApplicationCommandContext))
        {
            return Gateway<ApplicationCommandInteraction, TContext>(service, (i, c) => new ApplicationCommandContext(i, c));
        }

        if (type == typeof(SlashCommandContext))
        {
            return Gateway<SlashCommandInteraction, TContext>(service, (i, c) => new SlashCommandContext(i, c));
        }

        if (type == typeof(UserCommandContext))
        {
            return Gateway<UserCommandInteraction, TContext>(service, (i, c) => new UserCommandContext(i, c));
        }

        if (type == typeof(MessageCommandContext))
        {
            return Gateway<MessageCommandInteraction, TContext>(service, (i, c) => new MessageCommandContext(i, c));
        }

        if (type == typeof(EntryPointCommandContext))
        {
            return Gateway<EntryPointCommandInteraction, TContext>(service, (i, c) => new EntryPointCommandContext(i, c));
        }

        // HTTP twins: (interaction, RestClient).
        if (type == typeof(HttpApplicationCommandContext))
        {
            return Http<ApplicationCommandInteraction, TContext>(service, (i, c) => new HttpApplicationCommandContext(i, c));
        }

        if (type == typeof(HttpSlashCommandContext))
        {
            return Http<SlashCommandInteraction, TContext>(service, (i, c) => new HttpSlashCommandContext(i, c));
        }

        if (type == typeof(HttpUserCommandContext))
        {
            return Http<UserCommandInteraction, TContext>(service, (i, c) => new HttpUserCommandContext(i, c));
        }

        if (type == typeof(HttpMessageCommandContext))
        {
            return Http<MessageCommandInteraction, TContext>(service, (i, c) => new HttpMessageCommandContext(i, c));
        }

        if (type == typeof(HttpEntryPointCommandContext))
        {
            return Http<EntryPointCommandInteraction, TContext>(service, (i, c) => new HttpEntryPointCommandContext(i, c));
        }

        return null;
    }

    /// <summary>Registers a component interaction service whose context NetCord provides.</summary>
    /// <typeparam name="TContext">The context of the service.</typeparam>
    /// <param name="service">The service.</param>
    /// <returns>The registration, or <see langword="null"/> when NetCord does not provide <typeparamref name="TContext"/>.</returns>
    public static ServiceRegistration? ComponentInteractions<TContext>(ComponentInteractionService<TContext> service)
        where TContext : IComponentInteractionContext
    {
        var type = typeof(TContext);

        // Gateway contexts: (interaction, GatewayClient).
        if (type == typeof(ComponentInteractionContext))
        {
            return Gateway<ComponentInteraction, TContext>(service, (i, c) => new ComponentInteractionContext(i, c));
        }

        if (type == typeof(MessageComponentInteractionContext))
        {
            return Gateway<MessageComponentInteraction, TContext>(service, (i, c) => new MessageComponentInteractionContext(i, c));
        }

        if (type == typeof(ButtonInteractionContext))
        {
            return Gateway<ButtonInteraction, TContext>(service, (i, c) => new ButtonInteractionContext(i, c));
        }

        if (type == typeof(StringMenuInteractionContext))
        {
            return Gateway<StringMenuInteraction, TContext>(service, (i, c) => new StringMenuInteractionContext(i, c));
        }

        if (type == typeof(EntityMenuInteractionContext))
        {
            return Gateway<EntityMenuInteraction, TContext>(service, (i, c) => new EntityMenuInteractionContext(i, c));
        }

        if (type == typeof(UserMenuInteractionContext))
        {
            return Gateway<UserMenuInteraction, TContext>(service, (i, c) => new UserMenuInteractionContext(i, c));
        }

        if (type == typeof(RoleMenuInteractionContext))
        {
            return Gateway<RoleMenuInteraction, TContext>(service, (i, c) => new RoleMenuInteractionContext(i, c));
        }

        if (type == typeof(MentionableMenuInteractionContext))
        {
            return Gateway<MentionableMenuInteraction, TContext>(service, (i, c) => new MentionableMenuInteractionContext(i, c));
        }

        if (type == typeof(ChannelMenuInteractionContext))
        {
            return Gateway<ChannelMenuInteraction, TContext>(service, (i, c) => new ChannelMenuInteractionContext(i, c));
        }

        if (type == typeof(ModalInteractionContext))
        {
            return Gateway<ModalInteraction, TContext>(service, (i, c) => new ModalInteractionContext(i, c));
        }

        // HTTP twins: (interaction, RestClient).
        if (type == typeof(HttpComponentInteractionContext))
        {
            return Http<ComponentInteraction, TContext>(service, (i, c) => new HttpComponentInteractionContext(i, c));
        }

        if (type == typeof(HttpMessageComponentInteractionContext))
        {
            return Http<MessageComponentInteraction, TContext>(service, (i, c) => new HttpMessageComponentInteractionContext(i, c));
        }

        if (type == typeof(HttpButtonInteractionContext))
        {
            return Http<ButtonInteraction, TContext>(service, (i, c) => new HttpButtonInteractionContext(i, c));
        }

        if (type == typeof(HttpStringMenuInteractionContext))
        {
            return Http<StringMenuInteraction, TContext>(service, (i, c) => new HttpStringMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpEntityMenuInteractionContext))
        {
            return Http<EntityMenuInteraction, TContext>(service, (i, c) => new HttpEntityMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpUserMenuInteractionContext))
        {
            return Http<UserMenuInteraction, TContext>(service, (i, c) => new HttpUserMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpRoleMenuInteractionContext))
        {
            return Http<RoleMenuInteraction, TContext>(service, (i, c) => new HttpRoleMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpMentionableMenuInteractionContext))
        {
            return Http<MentionableMenuInteraction, TContext>(service, (i, c) => new HttpMentionableMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpChannelMenuInteractionContext))
        {
            return Http<ChannelMenuInteraction, TContext>(service, (i, c) => new HttpChannelMenuInteractionContext(i, c));
        }

        if (type == typeof(HttpModalInteractionContext))
        {
            return Http<ModalInteraction, TContext>(service, (i, c) => new HttpModalInteractionContext(i, c));
        }

        return null;
    }

    // TContext is exactly the type the constructor builds (checked by the caller), so the cast through object always succeeds.
    private static ServiceRegistration Gateway<TInteraction, TContext>(
        ApplicationCommandService<TContext> service,
        Func<TInteraction, GatewayClient, object> create
    )
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext =>
        ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
            service,
            InteractionTransport.Gateway,
            (interaction, clients, _) => (TContext)create(interaction, clients.Gateway)
        );

    private static ServiceRegistration Http<TInteraction, TContext>(
        ApplicationCommandService<TContext> service,
        Func<TInteraction, RestClient, object> create
    )
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext =>
        ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(service, InteractionTransport.Http, (interaction, clients, _) =>
            (TContext)create(interaction, clients.Rest)
        );

    private static ServiceRegistration Gateway<TInteraction, TContext>(
        ComponentInteractionService<TContext> service,
        Func<TInteraction, GatewayClient, object> create
    )
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext =>
        ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
            service,
            InteractionTransport.Gateway,
            (interaction, clients, _) => (TContext)create(interaction, clients.Gateway)
        );

    private static ServiceRegistration Http<TInteraction, TContext>(
        ComponentInteractionService<TContext> service,
        Func<TInteraction, RestClient, object> create
    )
        where TInteraction : ComponentInteraction
        where TContext : IComponentInteractionContext =>
        ServiceRegistration.ForComponentInteractions<TInteraction, TContext>(
            service,
            InteractionTransport.Http,
            (interaction, clients, _) => (TContext)create(interaction, clients.Rest)
        );
}
