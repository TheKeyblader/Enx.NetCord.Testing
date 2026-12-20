using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Services.Internal;
using NetCord.Services;

namespace Enx.NetCord.Testing;

/// <summary>Asserts on the outcome of one interaction run by <see cref="FakeDiscordServices.ExecuteAsync"/>.</summary>
/// <remarks>
/// <para>
/// A success is NetCord's verdict, an execution result that is not an <see cref="IFailResult"/>; it says nothing of what the bot answered.
/// The exception a module or a precondition throws comes out of <see cref="FakeDiscordServices.ExecuteAsync"/> and never reaches these
/// assertions; the exception a type reader throws is a failure, which NetCord keeps in its fail result: it becomes the
/// <see cref="Exception.InnerException"/> of the failed assertion.
/// </para>
/// <para>
/// An assertion reads <see cref="ServiceExecutionResult.Execution"/> at once, without reading the fake or the harness again, so it still holds
/// after they are disposed. A successful assertion returns the instance held by the result; what the bot sent is then asserted with
/// <see cref="InteractionResultAssertions"/> on <see cref="ServiceExecutionResult.Interaction"/>. A failure is a
/// <see cref="FakeDiscordAssertionException"/>.
/// </para>
/// </remarks>
public static class ServiceExecutionResultAssertions
{
    /// <summary>Asserts that the service ran the interaction to its end: the execution result is not an <see cref="IFailResult"/>.</summary>
    /// <param name="result">The outcome of the execution.</param>
    /// <returns>The snapshot of the interaction, <see cref="ServiceExecutionResult.Interaction"/>, to go on with <see cref="InteractionResultAssertions"/>.</returns>
    /// <remarks>
    /// Neither the initial response nor the refused attempts are checked: a module that does not answer, or whose inline answer was refused
    /// (transport <see cref="InteractionTransport.Http"/>), has succeeded.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The execution failed; the exception of a type reader is the inner exception.</exception>
    public static InteractionResult ShouldHaveSucceeded(this ServiceExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var execution = result.Execution;
        if (execution is not IFailResult)
        {
            return result.Interaction;
        }

        var carried = ServiceExecutionAssertionMessage.CarriedException(execution);
        var sentence = $"have succeeded, but it failed with {ServiceExecutionAssertionMessage.TypeName(execution)}.";
        throw new FakeDiscordAssertionException(ServiceExecutionAssertionMessage.Build(result, sentence, carried, exceptionResultNote: false), carried);
    }

    /// <summary>Asserts that the execution failed: the execution result is an <see cref="IFailResult"/>.</summary>
    /// <param name="result">The outcome of the execution.</param>
    /// <returns>The failure, whose <see cref="IFailResult.Message"/> the test may check.</returns>
    /// <remarks>Equivalent to <see cref="ShouldHaveFailed{TFailResult}(ServiceExecutionResult)"/> with <see cref="IFailResult"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The execution succeeded.</exception>
    public static IFailResult ShouldHaveFailed(this ServiceExecutionResult result)
        => ShouldHaveFailed<IFailResult>(result);

    /// <summary>Asserts that the execution failed with a result of the given type, or of a type derived from it.</summary>
    /// <typeparam name="TFailResult">
    /// The expected type of the failure, such as <see cref="PreconditionFailResult"/> or <see cref="NotFoundResult"/>; a base type or an
    /// interface matches every failure that implements it.
    /// </typeparam>
    /// <param name="result">The outcome of the execution.</param>
    /// <returns>The failure, typed.</returns>
    /// <remarks>
    /// An <see cref="IExceptionResult"/> never matches: the harness rethrows its exception from <see cref="FakeDiscordServices.ExecuteAsync"/>,
    /// so <see cref="ServiceExecutionResult.Execution"/> never holds one, and the failure message says so.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">
    /// The execution succeeded or failed with another type; the exception of a type reader is the inner exception.
    /// </exception>
    public static TFailResult ShouldHaveFailed<TFailResult>(this ServiceExecutionResult result)
        where TFailResult : IFailResult
    {
        ArgumentNullException.ThrowIfNull(result);

        var execution = result.Execution;
        if (execution is TFailResult failure)
        {
            return failure;
        }

        var wanted = typeof(TFailResult) == typeof(IFailResult) ? string.Empty : $" with {typeof(TFailResult)}";
        var actual = execution is IFailResult ? $"it failed with {ServiceExecutionAssertionMessage.TypeName(execution)}" : "it succeeded";
        var note = typeof(IExceptionResult).IsAssignableFrom(typeof(TFailResult));
        var carried = ServiceExecutionAssertionMessage.CarriedException(execution);
        throw new FakeDiscordAssertionException(
            ServiceExecutionAssertionMessage.Build(result, $"have failed{wanted}, but {actual}.", carried, note), carried);
    }
}
