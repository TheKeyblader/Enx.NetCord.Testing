using System.Runtime.ExceptionServices;
using Enx.NetCord.Testing.Services.Internal;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Gateway;
using NetCord.Services;

namespace Enx.NetCord.Testing.Services;

/// <summary>Runs interactions and text commands of a fake against the bot's NetCord services, as the bot receives them.</summary>
/// <remarks>
/// Built by <see cref="FakeDiscordServicesBuilder.BuildAsync"/>. The harness owns one client and disposes it; never the provider, the NetCord
/// services nor the fake. Declare it after the fake, so that it is disposed first.
/// </remarks>
public sealed class FakeDiscordServices : IAsyncDisposable
{
    private readonly FakeDiscord _discord;
    private readonly InteractionTransport _transport;
    private readonly ServiceRegistration[] _registrations;
    private readonly TextCommandRegistration? _textCommands;
    private readonly HarnessClients _clients;
    private readonly IServiceProvider? _services;
    private readonly ExecutionJournal _commandExecutions = new();
    private readonly ExecutionJournal _interactionExecutions = new();
    private int _disposed;

    internal FakeDiscordServices(
        FakeDiscord discord,
        InteractionTransport transport,
        ServiceRegistration[] registrations,
        TextCommandRegistration? textCommands,
        HarnessClients clients,
        IServiceProvider? services
    )
    {
        _discord = discord;
        _transport = transport;
        _registrations = registrations;
        _textCommands = textCommands;
        _clients = clients;
        _services = services;
    }

    /// <summary>Creates the interaction, runs the matching service in a new scope and returns both outcomes.</summary>
    /// <remarks>
    /// <para>
    /// The request is executed as <see cref="InteractionRequest.ExecuteAsync(Func{Interaction, Task}, InteractionExecutionOptions?, CancellationToken)"/>
    /// does, with the harness's transport and client. The interaction NetCord reads goes to the one service whose context takes it (an
    /// autocompletion to the service that takes slash commands; a click, a choice or a modal submission to the component interaction service
    /// whose context takes it, which finds its handler by the custom ID), with a context built on the harness's client; the service runs with the
    /// provider of a new scope (see <see cref="FakeDiscordServicesBuilder.UseServices"/>).
    /// </para>
    /// <para>
    /// On a connected harness (<see cref="FakeDiscordServicesBuilder.ConnectGateway"/>), the interaction reaches the client by
    /// <c>INTERACTION_CREATE</c>, as <see cref="InteractionRequest.DispatchAsync"/> sends it: <c>Interaction.Guild</c> is then the guild of the
    /// client's cache. The routing, the scope and both outcomes are the same, and a module that suspends is awaited. Every other client ready on
    /// the same shard receives the interaction too: when it answers first, the response of the harness's module is refused (<c>40060</c>), which
    /// is rethrown as any exception of the module. Do not call this method from a gateway handler then, for the reasons
    /// <see cref="FakeDiscordGateway.FlushAsync"/> gives.
    /// </para>
    /// <para>
    /// The exception a handler of such a client throws before the Gateway is idle is rethrown too, in an <see cref="AggregateException"/> when the
    /// module also threw by then. A module still suspended is then not awaited, and this call does not report what it throws later. A handler of
    /// another client that throws once the Gateway is idle does not fail this call: only <see cref="FakeDiscordInteractions.WaitForAsync"/> reports it.
    /// </para>
    /// <para>
    /// A failure NetCord reports (precondition refused, parameter or type reader failure, command or custom ID not found) is returned in
    /// <see cref="ServiceExecutionResult.Execution"/>, without any message sent to the user. An exception of the module or of a precondition, which
    /// NetCord catches into an <c>IExceptionResult</c>, is rethrown unchanged instead: the snapshot of the interaction is then not returned.
    /// Nothing waits for work the module did not await: use <see cref="FakeDiscordInteractions.WaitForAsync"/>.
    /// </para>
    /// </remarks>
    /// <param name="request">A request of the harness's fake, such as <c>discord.Interactions.SlashCommand(…)</c>.</param>
    /// <param name="cancellationToken">
    /// Checked before the interaction is created; afterwards it only abandons the wait. On a connected harness, the message of the exception then
    /// gives the ID of the interaction, for <see cref="FakeDiscordInteractions.GetResult"/>.
    /// </param>
    /// <returns>NetCord's execution result and the snapshot of the interaction taken when the service returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The request does not match the state, or no service accepts this interaction. On a connected harness, also when no client is ready on the
    /// interaction's shard, or when the interaction went to the shard of another client.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The harness or the fake has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<ServiceExecutionResult> ExecuteAsync(InteractionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfDisposed();
        if (_clients.IsConnected)
        {
            return await DispatchAsync(request, cancellationToken).ConfigureAwait(false);
        }

        IExecutionResult? execution = null;
        var options = new InteractionExecutionOptions { Transport = _transport, Client = _clients.Rest };
        var interaction = await request.ExecuteAsync(Handle, options, cancellationToken).ConfigureAwait(false);
        return new ServiceExecutionResult(
            execution ?? throw new InvalidOperationException("The service returned no execution result."),
            interaction
        );

        async Task Handle(Interaction received) => execution = await RunAsync(Route(received), received).ConfigureAwait(false);
    }

    /// <summary>Waits for the Gateway to be idle and for the command of this message to end, then returns NetCord's result.</summary>
    /// <remarks>
    /// <para>
    /// The harness runs the service of <c>AddCommands</c> for each message its connected client receives; the test creates the message (seed or
    /// REST), then reads the outcome here, as often as it wants. A module that suspends is awaited, without any timer: pass the test's token.
    /// What the bot answered is in <see cref="FakeDiscord.Recorded"/>.
    /// </para>
    /// <para>
    /// A failure NetCord reports (command not found, precondition refused, parameter or type reader failure) is returned in
    /// <see cref="TextCommandResult.Execution"/>. An exception of the module, of a precondition, of the prefix function or of the context factory
    /// is rethrown unchanged; it stays silent if the test never waits for the message.
    /// </para>
    /// <para>Do not call it from a gateway handler, for the reasons <see cref="FakeDiscordGateway.FlushAsync"/> gives.</para>
    /// </remarks>
    /// <param name="messageId">The ID of the message, created after <see cref="FakeDiscordServicesBuilder.BuildAsync"/>.</param>
    /// <param name="cancellationToken">Abandons the wait; the module is neither interrupted nor informed.</param>
    /// <returns>NetCord's result for the message.</returns>
    /// <exception cref="InvalidOperationException">
    /// No command was run for the message (not received, for instance because it is not in a channel the bot can see; author is a bot; prefix
    /// absent; content hidden without the <c>MessageContent</c> intent): the exception says why. Also thrown when the harness has no text command
    /// service, or when the Gateway does not settle.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The harness or the fake has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<TextCommandResult> WaitForCommandAsync(ulong messageId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_textCommands is null)
        {
            throw new InvalidOperationException("The harness has no text command service; add one with AddCommands.");
        }

        await _discord.Gateway.FlushAsync(cancellationToken).ConfigureAwait(false);
        var execution = _commandExecutions.Find(messageId)
            ?? throw new InvalidOperationException(
                $"No MESSAGE_CREATE for message {messageId} reached the harness's gateway client (intents: {_clients.Intents}). The message must be "
                    + "created after BuildAsync, in a channel the bot can see (ViewChannel) of a guild it is a member of (GuildMessages), or in a DM with "
                    + "the bot (DirectMessages)."
            );
        switch (await WaitForOutcomeAsync(execution, cancellationToken).ConfigureAwait(false))
        {
            case ExecutionOutcome.Completed completed:
                return new TextCommandResult(messageId, completed.Execution);

            case ExecutionOutcome.Ignored ignored:
                var hidden =
                    ignored.ContentMissing && !_clients.Intents.HasFlag(GatewayIntents.MessageContent)
                        ? $" The content reached the harness empty: its gateway client did not request GatewayIntents.MessageContent (intents: {_clients.Intents}). "
                            + "Pass a configuration that requests it to ConnectGateway."
                        : string.Empty;
                throw new InvalidOperationException($"Message {messageId} was not run as a command: {ignored.Reason}{hidden}");

            case var outcome:
                throw Rethrow(outcome);
        }
    }

    /// <summary>Ends the session of a connected client and disposes the harness's client; idempotent.</summary>
    /// <remarks>
    /// A connected client closes its session as a bot that stops does (close code 1000). Executions in progress are not awaited. Disposing the
    /// fake first is tolerated.
    /// </remarks>
    /// <returns>A task that completes when the client is disposed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_clients.IsConnected)
        {
            _clients.Gateway.MessageCreate -= OnMessageCreateAsync;
            _clients.Gateway.InteractionCreate -= OnInteractionCreateAsync;
        }

        await _clients.CloseAsync().ConfigureAwait(false);
    }

    /// <summary>Subscribes the handlers of the harness, then connects its gateway client and waits until it is ready.</summary>
    /// <param name="cancellationToken">Abandons the connection.</param>
    /// <returns>A task that completes when the client is ready.</returns>
    internal Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_textCommands is not null)
        {
            _clients.Gateway.MessageCreate += OnMessageCreateAsync;
        }

        _clients.Gateway.InteractionCreate += OnInteractionCreateAsync;
        return _clients.ConnectAsync(cancellationToken);
    }

    private static Exception Rethrow(ExecutionOutcome outcome)
    {
        if (outcome is ExecutionOutcome.Threw threw)
        {
            threw.Exception.Throw();
        }

        return new InvalidOperationException($"Unexpected outcome {outcome}.");
    }

    // The two handlers enter the execution before their first await: NetCord invokes them before it reads the next frame, so the entry exists once
    // the Gateway is idle (services.md, « Courses »). No exception leaves this one: NetCord would only log it.
    private async ValueTask OnMessageCreateAsync(Message message)
    {
        if (_commandExecutions.TryBegin(message.Id) is not { } execution)
        {
            return;
        }

        ExecutionOutcome outcome;
        try
        {
            outcome = await InScopeAsync(services => _textCommands!.RunAsync(message, _clients.Gateway, services)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            outcome = new ExecutionOutcome.Threw(ExceptionDispatchInfo.Capture(exception));
        }

        execution.SetResult(outcome);
    }

    // The exception of the execution leaves this handler, once its outcome is noted: NetCord logs it and the fake keeps it with the interaction, as
    // that of any handler, for request.DispatchAsync and WaitForAsync (ADR 0009, amendment 09D, point 5).
    private async ValueTask OnInteractionCreateAsync(Interaction interaction)
    {
        if (_interactionExecutions.TryBegin(interaction.Id) is not { } execution)
        {
            return;
        }

        ServiceExecutor execute;
        try
        {
            execute = Route(interaction);
        }
        catch (Exception refusal)
        {
            // Only noted, for ExecuteAsync: an interaction the test sends to another client must not fail because the harness does not serve it.
            execution.SetResult(new ExecutionOutcome.Threw(ExceptionDispatchInfo.Capture(refusal)));
            return;
        }

        IExecutionResult result;
        try
        {
            result = await RunAsync(execute, interaction).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            execution.SetResult(new ExecutionOutcome.Threw(ExceptionDispatchInfo.Capture(exception)));
            throw;
        }

        execution.SetResult(new ExecutionOutcome.Completed(result));
    }

    private async Task<ServiceExecutionResult> DispatchAsync(InteractionRequest request, CancellationToken cancellationToken)
    {
        // Rethrows the exception of a module that never suspended, and the outcome is then not read: one failure, one rethrow (amendment 09D, point 5).
        var interactionId = (await request.DispatchAsync(cancellationToken).ConfigureAwait(false)).InteractionId;
        var execution = _interactionExecutions.Find(interactionId)
            ?? throw new InvalidOperationException(
                $"INTERACTION_CREATE for interaction {interactionId} did not reach the harness's gateway client."
            );

        ExecutionOutcome outcome;
        try
        {
            outcome = await WaitForOutcomeAsync(execution, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException canceled) when (cancellationToken.IsCancellationRequested)
        {
            // The interaction exists and only the result would have told its ID.
            throw new OperationCanceledException(
                $"The wait for interaction {interactionId} was canceled; the interaction exists and its module may still be running.",
                canceled,
                cancellationToken
            );
        }

        _interactionExecutions.Remove(interactionId);

        // Taken now, not by DispatchAsync: a module that suspended may have answered since.
        return outcome is ExecutionOutcome.Completed completed
            ? new ServiceExecutionResult(completed.Execution, _discord.Interactions.GetResult(interactionId))
            : throw Rethrow(outcome);
    }

    // The barrier does not see a module that suspends: its own task is awaited, then the dispatches born from its late requests. Always both, since
    // an execution seen completed may have suspended and ended after the barrier.
    private async Task<ExecutionOutcome> WaitForOutcomeAsync(Task<ExecutionOutcome> execution, CancellationToken cancellationToken)
    {
        var outcome = await execution.WaitAsync(cancellationToken).ConfigureAwait(false);
        await _discord.Gateway.FlushAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    private async Task<IExecutionResult> RunAsync(ServiceExecutor execute, Interaction interaction)
    {
        var result = await InScopeAsync(services => execute(interaction, _clients, services)).ConfigureAwait(false);

        // Rethrown if and only if NetCord ranked it an IExceptionResult (module, precondition); a type reader's stays an IFailResult (ADR 0008, § 4).
        if (result is IExceptionResult failure)
        {
            ExceptionDispatchInfo.Throw(failure.Exception);
        }

        return result;
    }

    // One scope per execution, as NetCord.Hosting.Services; a provider without scope factory is passed as is (ADR 0008, § 2).
    private async ValueTask<T> InScopeAsync<T>(Func<IServiceProvider?, ValueTask<T>> run)
    {
        if (_services?.GetService(typeof(IServiceScopeFactory)) is not IServiceScopeFactory scopes)
        {
            return await run(_services).ConfigureAwait(false);
        }

        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await run(scope.ServiceProvider).ConfigureAwait(false);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    private ServiceExecutor Route(Interaction interaction)
    {
        if (interaction is AutocompleteInteraction)
        {
            // An autocompletion goes to the service that receives the slash commands, if its autocomplete context matches the transport.
            var commands = _registrations.FirstOrDefault(r =>
                r.Family == ServiceFamily.ApplicationCommands && r.InteractionType.IsAssignableFrom(typeof(SlashCommandInteraction))
            )
                ?? throw new InvalidOperationException(
                    "No service of the harness receives slash commands, so none handles their autocompletion; add an application command service whose context takes a SlashCommandInteraction."
                );
            var autocomplete = commands.ExecuteAutocomplete
                ?? throw new InvalidOperationException(
                    $"{commands.Description} has no autocomplete context for {(_transport == InteractionTransport.Gateway ? "a Gateway bot" : "an HTTP bot")}: "
                        + $"use ApplicationCommandService<TContext, {(_transport == InteractionTransport.Gateway ? "AutocompleteInteractionContext" : "HttpAutocompleteInteractionContext")}>."
                );
            return autocomplete;
        }

        var registration = _registrations.FirstOrDefault(r => r.Accepts(interaction))
            ?? throw new InvalidOperationException(
                $"No service of the harness receives a {interaction.GetType().Name}; add one whose context takes it."
            );
        return registration.Execute;
    }
}
