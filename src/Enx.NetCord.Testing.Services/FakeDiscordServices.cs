using System.Runtime.ExceptionServices;
using Enx.NetCord.Testing.Services.Internal;
using Microsoft.Extensions.DependencyInjection;
using NetCord;
using NetCord.Services;

namespace Enx.NetCord.Testing.Services;

/// <summary>Runs interactions of a fake against the bot's NetCord services, as the bot receives them.</summary>
/// <remarks>
/// Built by <see cref="FakeDiscordServicesBuilder.BuildAsync"/>. The harness owns one client and disposes it; never the provider, the NetCord
/// services nor the fake. Declare it after the fake, so that it is disposed first.
/// </remarks>
public sealed class FakeDiscordServices : IAsyncDisposable
{
    private readonly InteractionTransport _transport;
    private readonly ServiceRegistration[] _registrations;
    private readonly HarnessClients _clients;
    private readonly IServiceProvider? _services;
    private int _disposed;

    internal FakeDiscordServices(InteractionTransport transport, ServiceRegistration[] registrations, HarnessClients clients, IServiceProvider? services)
    {
        _transport = transport;
        _registrations = registrations;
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
    /// A failure NetCord reports (precondition refused, parameter or type reader failure, command or custom ID not found) is returned in
    /// <see cref="ServiceExecutionResult.Execution"/>, without any message sent to the user. An exception of the module or of a precondition, which
    /// NetCord catches into an <c>IExceptionResult</c>, is rethrown unchanged instead: the snapshot of the interaction is then not returned.
    /// Nothing waits for work the module did not await: use <see cref="FakeDiscordInteractions.WaitForAsync"/>.
    /// </para>
    /// </remarks>
    /// <param name="request">A request of the harness's fake, such as <c>discord.Interactions.SlashCommand(…)</c>.</param>
    /// <param name="cancellationToken">Checked before the interaction is created; afterwards it only abandons the wait.</param>
    /// <returns>NetCord's execution result and the snapshot of the interaction taken when the service returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The request does not match the state, or no service accepts this interaction.</exception>
    /// <exception cref="ObjectDisposedException">The harness or the fake has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task<ServiceExecutionResult> ExecuteAsync(InteractionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        IExecutionResult? execution = null;
        var options = new InteractionExecutionOptions { Transport = _transport, Client = _clients.Rest };
        var interaction = await request.ExecuteAsync(Handle, options, cancellationToken).ConfigureAwait(false);
        return new ServiceExecutionResult(
            execution ?? throw new InvalidOperationException("The service returned no execution result."), interaction);

        async Task Handle(Interaction received) => execution = await RunAsync(received).ConfigureAwait(false);
    }

    /// <summary>Disposes the harness's client; idempotent.</summary>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _clients.Dispose();
        }

        return ValueTask.CompletedTask;
    }

    private async Task<IExecutionResult> RunAsync(Interaction interaction)
    {
        var execute = Route(interaction);

        // One scope per execution, as NetCord.Hosting.Services; a provider without scope factory is passed as is (ADR 0008, § 2).
        IExecutionResult result;
        if (_services?.GetService(typeof(IServiceScopeFactory)) is IServiceScopeFactory scopes)
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                result = await execute(interaction, _clients, scope.ServiceProvider).ConfigureAwait(false);
            }
        }
        else
        {
            result = await execute(interaction, _clients, _services).ConfigureAwait(false);
        }

        // Rethrown if and only if NetCord ranked it an IExceptionResult (module, precondition); a type reader's stays an IFailResult (ADR 0008, § 4).
        if (result is IExceptionResult failure)
        {
            ExceptionDispatchInfo.Throw(failure.Exception);
        }

        return result;
    }

    private ServiceExecutor Route(Interaction interaction)
    {
        if (interaction is AutocompleteInteraction)
        {
            // An autocompletion goes to the service that receives the slash commands, if its autocomplete context matches the transport.
            var commands = _registrations.FirstOrDefault(
                r => r.Family == ServiceFamily.ApplicationCommands && r.InteractionType.IsAssignableFrom(typeof(SlashCommandInteraction)))
                ?? throw new InvalidOperationException(
                    "No service of the harness receives slash commands, so none handles their autocompletion; add an application command service whose context takes a SlashCommandInteraction.");
            var autocomplete = commands.ExecuteAutocomplete
                ?? throw new InvalidOperationException(
                    $"{commands.Description} has no autocomplete context for {(_transport == InteractionTransport.Gateway ? "a Gateway bot" : "an HTTP bot")}: "
                    + $"use ApplicationCommandService<TContext, {(_transport == InteractionTransport.Gateway ? "AutocompleteInteractionContext" : "HttpAutocompleteInteractionContext")}>.");
            return autocomplete;
        }

        var registration = _registrations.FirstOrDefault(r => r.Accepts(interaction))
            ?? throw new InvalidOperationException(
                $"No service of the harness receives a {interaction.GetType().Name}; add one whose context takes it.");
        return registration.Execute;
    }
}
