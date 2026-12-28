using System.Runtime.CompilerServices;
using Enx.NetCord.Testing.Interactions;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Describes one user interaction; each execution creates a new interaction.</summary>
/// <remarks>
/// A request only checks its own arguments. Everything that depends on the fake's state (the user, the channel, the entities the
/// options name, the application's installation in the guild) is checked when it is executed, before anything is created.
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
    /// installation where the application is installed (<c>guild.Member(discord.ApplicationId)</c>, or <c>guild.InstallApplication()</c> without the
    /// bot). Required in a guild where the application is not installed, in a group DM and in a DM between two users
    /// (<see cref="DiscordSeed.DMChannelBetween"/>).
    /// </summary>
    /// <remarks>
    /// A registered global command must allow the user installation in its <c>integration_types</c>. With the user installation alone, the
    /// application's permissions derive from the invoking user's and at most five followup messages can be created. In a guild where the
    /// application is not installed, the responses and followups are ephemeral, whatever their flags, when the invoking user lacks
    /// <c>USE_EXTERNAL_APPS</c>, <c>USE_APPLICATION_COMMANDS</c> or <c>SEND_MESSAGES</c> (all granted to <c>@everyone</c> by default). A user command
    /// is refused there without <c>SEND_MESSAGES</c>, an assumption (see <see cref="FakeDiscordInteractions.UserCommand"/>).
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
        Func<Interaction, ValueTask> handler,
        InteractionExecutionOptions? options = null,
        CancellationToken cancellationToken = default
    )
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
        Func<Interaction, Task> handler,
        InteractionExecutionOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Owner.ExecuteAsync(this, handler, options, cancellationToken);
    }

    /// <summary>
    /// Creates the interaction, delivers it to the connected gateway clients as Discord does (<c>INTERACTION_CREATE</c>), waits until the Gateway
    /// is idle and returns the outcome.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A client of the fake must be ready on the shard of the interaction's guild (shard 0 in any DM or group DM): create it with
    /// <see cref="FakeDiscord.CreateGatewayClient"/>, call <c>StartAsync</c>, then await <c>discord.Gateway.WaitForReadyAsync(client)</c>. No
    /// intent is needed. Every ready session of that shard receives the interaction; its <c>InteractionCreate</c> handlers then run as in
    /// production, and the first accepted response wins. The others are refused (<c>40060</c>): a handler that does not catch that
    /// <see cref="global::NetCord.Rest.RestException"/> throws it, so this method rethrows it instead of returning the outcome.
    /// </para>
    /// <para>
    /// The wait is the one of <see cref="FakeDiscordGateway.FlushAsync"/>: a handler that only awaits this fake has completed. A handler that really
    /// suspends (<c>Task.Delay</c>, <c>Task.Run</c>, I/O) continues afterwards, and the outcome only shows what it had done so far: wait for the
    /// rest with <see cref="FakeDiscordInteractions.WaitForAsync"/> and <see cref="InteractionResult.InteractionId"/>. Without a handler, the outcome
    /// has no response.
    /// </para>
    /// <para>
    /// An exception thrown by a handler of a connected client while it handles this interaction is rethrown unchanged once the Gateway is idle (an
    /// <see cref="AggregateException"/> when several handlers threw); the client's logger still receives it, and what the bot sent before throwing
    /// remains. The outcome is then not returned: <see cref="FakeDiscordInteractions.GetResult"/> reads it, with the ID the handler received. A
    /// handler that throws after it really suspended is reported by <see cref="FakeDiscordInteractions.WaitForAsync"/> instead; NetCord also reports
    /// the failure of an asynchronous handler only once the handlers registered before it on the same client have completed. Work a handler starts without
    /// awaiting it (<c>_ = Task.Run(…)</c>), or whose execution context it suppresses (<c>ExecutionContext.SuppressFlow()</c>), is not seen, and a
    /// late exception that nothing waits for only goes to the client's logger.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> is checked before the interaction is created; afterwards it only abandons the wait, and the message
    /// of the exception gives the ID of the interaction. The request can be dispatched or executed again: each time creates a new interaction.
    /// </para>
    /// <para>
    /// Do not call it from a gateway handler, for the reasons <see cref="FakeDiscordGateway.FlushAsync"/> gives: blocking on it (<c>.Result</c>,
    /// <c>.Wait()</c>) before the handler first suspends never returns, unless the token is canceled; awaiting it does not hang, but suspends
    /// the handler, which the dispatch in progress then no longer waits for.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Abandons the wait; pass the test's token, the fake has no timeout of its own.</param>
    /// <returns>The outcome of the interaction once the Gateway is idle.</returns>
    /// <exception cref="InvalidOperationException">
    /// No ready gateway client covers the shard, or the request does not match the fake's state: nothing was created. Also thrown, once the
    /// interaction is created, when the Gateway does not settle or has stopped (see <see cref="FakeDiscordGateway.FlushAsync"/>): the message then
    /// gives the ID of the interaction, and the inner exception the cause.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake is disposed, or was disposed while waiting.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="Exception">
    /// A handler of a connected client threw while handling this interaction: its exception is rethrown unchanged (an
    /// <see cref="AggregateException"/> when several did). The interaction and what the bot sent remain.
    /// </exception>
    public Task<InteractionResult> DispatchAsync(CancellationToken cancellationToken = default) =>
        Owner.DispatchAsync(this, cancellationToken);

    /// <summary>
    /// Finds the channel the interaction would happen in, without creating or checking anything else: its guild decides the shard that must be
    /// ready before <see cref="Create"/> commits (<see cref="DispatchAsync"/>).
    /// </summary>
    /// <param name="state">The fake's state.</param>
    /// <returns>The channel, or <see langword="null"/> when the target does not exist: <see cref="Create"/> then says so more precisely.</returns>
    internal abstract ChannelSnapshot? FindTargetChannel(FakeDiscordState state);

    /// <summary>Creates the interaction in the state: one commit, or an <see cref="InvalidOperationException"/> and nothing.</summary>
    /// <param name="state">The fake's state.</param>
    /// <param name="delivery">How the interaction reaches the bot.</param>
    /// <returns>Everything the payload is projected from.</returns>
    internal abstract InteractionCreation Create(FakeDiscordState state, InteractionDelivery delivery);
}
