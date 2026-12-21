using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Describes one user interaction; each execution creates a new interaction.</summary>
/// <remarks>
/// A request only checks its own arguments. Everything that depends on the fake's state (the user, the channel, the entities the
/// options name, the bot's membership of the guild) is checked when it is executed, before anything is created.
/// </remarks>
public abstract class InteractionRequest
{
    private protected InteractionRequest(FakeDiscordInteractions owner)
    {
        Owner = owner;
    }

    /// <summary>Gets the interaction controls the request belongs to.</summary>
    internal FakeDiscordInteractions Owner { get; }

    /// <summary>Gets the invoking user's locale.</summary>
    internal string Locale { get; private set; } = InteractionArguments.DefaultLocale;

    /// <summary>Gets whether <see cref="WithLocale"/> set the locale (a submitted modal otherwise keeps the locale of the interaction that opened it).</summary>
    internal bool HasLocale { get; private set; }

    /// <summary>Sets the invoking user's locale; defaults to en-US.</summary>
    /// <param name="locale">A Discord locale, such as <c>en-US</c>, <c>fr</c> or <c>pt-BR</c>.</param>
    /// <returns>This request.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="locale"/> is not a Discord locale.</exception>
    public InteractionRequest WithLocale(string locale)
    {
        Locale = InteractionArguments.ValidateLocale(locale, nameof(locale));
        HasLocale = true;
        return this;
    }

    /// <summary>Gets whether the invoking user installed the application (<see cref="WithUserInstall"/>).</summary>
    internal bool UserInstall { get; private set; }

    /// <summary>
    /// States that the invoking user installed the application to their account: that user installation authorizes the interaction, with the guild
    /// installation where the bot is present. Required in a guild without the bot and in a group DM.
    /// </summary>
    /// <remarks>
    /// A registered global command must allow the user installation in its <c>integration_types</c>. With the user installation alone, the
    /// application's permissions derive from the invoking user's and at most five followup messages can be created.
    /// </remarks>
    /// <returns>This request.</returns>
    /// <exception cref="InvalidOperationException">
    /// The request is a component, authorized by the installation of its message, or the submission of a displayed modal, authorized like the
    /// interaction that opened it.
    /// </exception>
    public InteractionRequest WithUserInstall()
    {
        if (UserInstallRefusal is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        UserInstall = true;
        return this;
    }

    /// <summary>Gets why this request cannot state a user installation (its installations are inherited), or <see langword="null"/> when it can.</summary>
    private protected virtual string? UserInstallRefusal => null;

    /// <summary>Creates the interaction, runs the handler with the NetCord object and returns the outcome.</summary>
    /// <remarks>
    /// The fake serializes the interaction as Discord sends it, NetCord reads it back with <c>Interaction.CreateFromJson</c>, then the
    /// handler runs; an exception of the handler is propagated as is. <paramref name="cancellationToken"/> is checked before the
    /// interaction is created; afterwards it only abandons the wait: the handler is neither interrupted nor informed.
    /// </remarks>
    /// <param name="handler">The bot code to run.</param>
    /// <param name="options">The transport and client, or <see langword="null"/> for the Gateway transport and a client of the fake.</param>
    /// <param name="cancellationToken">Abandons the wait for the handler.</param>
    /// <returns>The outcome of the interaction.</returns>
    /// <exception cref="InvalidOperationException">The request does not match the fake's state; nothing was created.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The transport of <paramref name="options"/> is not a defined value.</exception>
    public Task<InteractionResult> ExecuteAsync(
        Func<Interaction, ValueTask> handler, InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Owner.ExecuteAsync(this, interaction => handler(interaction).AsTask(), options, cancellationToken);
    }

    /// <summary>Creates the interaction, runs the handler with the NetCord object and returns the outcome.</summary>
    /// <remarks>
    /// The fake serializes the interaction as Discord sends it, NetCord reads it back with <c>Interaction.CreateFromJson</c>, then the
    /// handler runs; an exception of the handler is propagated as is. <paramref name="cancellationToken"/> is checked before the
    /// interaction is created; afterwards it only abandons the wait: the handler is neither interrupted nor informed.
    /// </remarks>
    /// <param name="handler">The bot code to run.</param>
    /// <param name="options">The transport and client, or <see langword="null"/> for the Gateway transport and a client of the fake.</param>
    /// <param name="cancellationToken">Abandons the wait for the handler.</param>
    /// <returns>The outcome of the interaction.</returns>
    /// <exception cref="InvalidOperationException">
    /// The request does not match the fake's state (nothing was created), or the handler returned a <see langword="null"/> task.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The transport of <paramref name="options"/> is not a defined value.</exception>
    [OverloadResolutionPriority(1)]
    public Task<InteractionResult> ExecuteAsync(
        Func<Interaction, Task> handler, InteractionExecutionOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Owner.ExecuteAsync(this, handler, options, cancellationToken);
    }

    /// <summary>Creates the interaction in the state: one commit, or an <see cref="InvalidOperationException"/> and nothing.</summary>
    /// <param name="state">The fake's state.</param>
    /// <param name="delivery">How the interaction reaches the bot.</param>
    /// <returns>Everything the payload is projected from.</returns>
    internal abstract InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery);
}
