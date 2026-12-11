using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;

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

    // TContext is exactly the type the constructor builds (checked by the caller), so the cast through object always succeeds.
    private static ServiceRegistration Gateway<TInteraction, TContext>(
        ApplicationCommandService<TContext> service, Func<TInteraction, GatewayClient, object> create)
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
        => ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
            service, InteractionTransport.Gateway, (interaction, clients, _) => (TContext)create(interaction, clients.Gateway));

    private static ServiceRegistration Http<TInteraction, TContext>(
        ApplicationCommandService<TContext> service, Func<TInteraction, RestClient, object> create)
        where TInteraction : ApplicationCommandInteraction
        where TContext : IApplicationCommandContext
        => ServiceRegistration.ForApplicationCommands<TInteraction, TContext>(
            service, InteractionTransport.Http, (interaction, clients, _) => (TContext)create(interaction, clients.Rest));
}
