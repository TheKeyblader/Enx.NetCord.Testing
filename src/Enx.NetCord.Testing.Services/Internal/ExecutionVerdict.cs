using NetCord.Services;

namespace Enx.NetCord.Testing.Services.Internal;

/// <summary>
/// One execution result to judge, with what its failure message names: the rules the assertions on <see cref="ServiceExecutionResult"/> and on
/// <see cref="TextCommandResult"/> share (ADR 0012, amendment 12C; ADR 0008, amendment 08B).
/// </summary>
/// <param name="Subject">What was run, after "Expected ", such as "the command of message 1300".</param>
/// <param name="RethrownBy">The method of the harness that rethrows the exception of an <see cref="IExceptionResult"/>.</param>
/// <param name="Execution">The execution result.</param>
/// <param name="Interaction">The interaction the message describes, or <see langword="null"/> for a text command.</param>
internal readonly record struct ExecutionVerdict(
    string Subject,
    string RethrownBy,
    IExecutionResult Execution,
    InteractionResult? Interaction
)
{
    /// <summary>Fails unless the execution succeeded.</summary>
    /// <exception cref="FakeDiscordAssertionException">The execution failed.</exception>
    public void EnsureSucceeded()
    {
        if (Execution is IFailResult)
        {
            throw Failure(
                $"have succeeded, but it failed with {ServiceExecutionAssertionMessage.TypeName(Execution)}.",
                exceptionResultNote: false
            );
        }
    }

    /// <summary>Fails unless the execution failed with the given type.</summary>
    /// <typeparam name="TFailResult">The expected type.</typeparam>
    /// <returns>The failure.</returns>
    /// <exception cref="FakeDiscordAssertionException">The execution succeeded, or failed with another type.</exception>
    public TFailResult EnsureFailed<TFailResult>()
        where TFailResult : IFailResult
    {
        if (Execution is TFailResult failure)
        {
            return failure;
        }

        var wanted = typeof(TFailResult) == typeof(IFailResult) ? string.Empty : $" with {typeof(TFailResult)}";
        var actual = Execution is IFailResult ? $"it failed with {ServiceExecutionAssertionMessage.TypeName(Execution)}" : "it succeeded";
        throw Failure(
            $"have failed{wanted}, but {actual}.",
            exceptionResultNote: typeof(IExceptionResult).IsAssignableFrom(typeof(TFailResult))
        );
    }

    private FakeDiscordAssertionException Failure(string expectation, bool exceptionResultNote)
    {
        var carried = ServiceExecutionAssertionMessage.CarriedException(Execution);
        return new FakeDiscordAssertionException(
            ServiceExecutionAssertionMessage.Build(this, expectation, carried, exceptionResultNote),
            carried
        );
    }
}
