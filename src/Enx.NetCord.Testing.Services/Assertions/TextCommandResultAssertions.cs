using System.Globalization;
using Enx.NetCord.Testing.Services;
using Enx.NetCord.Testing.Services.Internal;
using NetCord.Services;

namespace Enx.NetCord.Testing;

/// <summary>Asserts on the outcome of one text command read by <see cref="FakeDiscordServices.WaitForCommandAsync"/>.</summary>
/// <remarks>
/// <para>
/// The rules are those of <see cref="ServiceExecutionResultAssertions"/>. A success is NetCord's verdict, an execution result that is not an
/// <see cref="IFailResult"/>; it says nothing of what the bot answered, which is asserted on <see cref="FakeDiscord.Recorded"/>. The exception a
/// module or a precondition throws comes out of <see cref="FakeDiscordServices.WaitForCommandAsync"/> and never reaches these assertions; the
/// exception a type reader throws is a failure, which becomes the <see cref="Exception.InnerException"/> of the failed assertion.
/// </para>
/// <para>
/// An assertion reads <see cref="TextCommandResult.Execution"/> at once, without reading the fake or the harness again, so it still holds after
/// they are disposed. A failure is a <see cref="FakeDiscordAssertionException"/>.
/// </para>
/// </remarks>
public static class TextCommandResultAssertions
{
    /// <summary>Asserts that the service ran the command to its end: the execution result is not an <see cref="IFailResult"/>.</summary>
    /// <param name="result">The outcome of the command.</param>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The command failed; the exception of a type reader is the inner exception.</exception>
    public static void ShouldHaveSucceeded(this TextCommandResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Judge(result).EnsureSucceeded();
    }

    /// <summary>Asserts that the command failed: the execution result is an <see cref="IFailResult"/>.</summary>
    /// <param name="result">The outcome of the command.</param>
    /// <returns>The failure, whose <see cref="IFailResult.Message"/> the test may check.</returns>
    /// <remarks>Equivalent to <see cref="ShouldHaveFailed{TFailResult}(TextCommandResult)"/> with <see cref="IFailResult"/>.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">The command succeeded.</exception>
    public static IFailResult ShouldHaveFailed(this TextCommandResult result) => ShouldHaveFailed<IFailResult>(result);

    /// <summary>Asserts that the command failed with a result of the given type, or of a type derived from it.</summary>
    /// <typeparam name="TFailResult">
    /// The expected type of the failure, such as <see cref="PreconditionFailResult"/> or <see cref="NotFoundResult"/>; a base type or an
    /// interface matches every failure that implements it.
    /// </typeparam>
    /// <param name="result">The outcome of the command.</param>
    /// <returns>The failure, typed.</returns>
    /// <remarks>
    /// An <see cref="IExceptionResult"/> never matches: the harness rethrows its exception from
    /// <see cref="FakeDiscordServices.WaitForCommandAsync"/>, so <see cref="TextCommandResult.Execution"/> never holds one, and the failure
    /// message says so.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is <see langword="null"/>.</exception>
    /// <exception cref="FakeDiscordAssertionException">
    /// The command succeeded or failed with another type; the exception of a type reader is the inner exception.
    /// </exception>
    public static TFailResult ShouldHaveFailed<TFailResult>(this TextCommandResult result)
        where TFailResult : IFailResult
    {
        ArgumentNullException.ThrowIfNull(result);
        return Judge(result).EnsureFailed<TFailResult>();
    }

    private static ExecutionVerdict Judge(TextCommandResult result) =>
        new(
            string.Create(CultureInfo.InvariantCulture, $"the command of message {result.MessageId}"),
            nameof(FakeDiscordServices.WaitForCommandAsync),
            result.Execution,
            Interaction: null
        );
}
