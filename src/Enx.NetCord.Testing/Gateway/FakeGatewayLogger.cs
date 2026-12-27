using Enx.NetCord.Testing.Rest;
using NetCord.Logging;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The logger of one client, or of one shard (ADR 0009, amendment 09D): it passes every call on to the caller's logger, unchanged, then keeps with
/// its interaction the exception of a handler, which NetCord catches and only logs.
/// </summary>
/// <remarks>
/// An exception belongs to the interaction whose frame the current flow handles (<see cref="GatewayFlow"/>), whatever the event of the handler that
/// threw: neither the logged state, a private type or name of NetCord, nor the text is read. It is not an <see cref="IRestLogger"/>: the factory
/// gives the REST client the logger NetCord would have found in the caller's configuration.
/// </remarks>
/// <param name="inner">The caller's logger, or <see langword="null"/>.</param>
/// <param name="context">The shared configuration of the fake: its state, and whether it is closed.</param>
/// <param name="provider">The provider of the client, or of the shard; <see langword="null"/> attributes nothing.</param>
internal sealed class FakeGatewayLogger(IGatewayLogger? inner, RestPipelineContext context, FakeWebSocketConnectionProvider? provider)
    : IGatewayLogger
{
    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        try
        {
            inner?.Log(logLevel, state, exception, formatter);
        }
        finally
        {
            // Even when the caller's logger throws, which NetCord swallows.
            Observe(logLevel, exception);
        }
    }

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => inner?.IsEnabled(logLevel) ?? false;

    // Never throws: it runs in a finally block that may already carry the exception of the caller's logger.
    private void Observe(LogLevel logLevel, Exception? exception)
    {
        if (
            exception is null
            || logLevel < LogLevel.Error
            || GatewayFlow.Current is not { InteractionId: { } interactionId, SessionNumber: { } sessionNumber } mark
            || !ReferenceEquals(mark.Connection.Provider, provider) // another client, used by the handler, logged its own error in this flow
            || context.Interceptions.IsClosed
        )
        {
            return;
        }

        context.State.RecordInteractionHandlerFault(interactionId, sessionNumber, exception);
    }
}
