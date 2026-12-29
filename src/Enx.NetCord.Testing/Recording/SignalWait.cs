using Enx.NetCord.Testing.Rest;

namespace Enx.NetCord.Testing.Recording;

/// <summary>
/// The relay of every wait of the test on a change of the fake (ADR 0007, amendment 07C): it ends with a signal, the test's cancellation or the
/// fake's disposal, and resumes on the thread pool, never on the thread that completed the signal, canceled the token or disposed the fake.
/// </summary>
/// <remarks>
/// <c>CancellationTokenSource.Cancel</c> runs its callbacks synchronously, and neither the task of <c>Task.WaitAsync</c> nor
/// <c>ConfigureAwaitOptions.ForceYielding</c> (which only yields on a task already completed) prevents the rest of the wait, and the test code
/// awaiting it, from running inside the fake's disposal or the test's <c>Cancel()</c>. A relay with
/// <see cref="TaskCreationOptions.RunContinuationsAsynchronously"/> does.
/// </remarks>
internal static class SignalWait
{
    /// <summary>Waits for one of the signals; the caller then takes a new snapshot, with new signals.</summary>
    /// <param name="signal">A signal armed before the source it guards was read for the last snapshot.</param>
    /// <param name="otherSignal">The signal of a second source, armed in the same way, or <see langword="null"/> without one.</param>
    /// <param name="disposal">Canceled by the fake's disposal; its source is never disposed.</param>
    /// <param name="cancellationToken">The test's token; it wins over the disposal.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled; the exception carries that very token.</exception>
    /// <exception cref="ObjectDisposedException">The fake was disposed.</exception>
    public static async Task WaitAsync(Task signal, Task? otherSignal, CancellationToken disposal, CancellationToken cancellationToken)
    {
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Detaches the continuations from their signals, whichever way the wait ends: canceled with the test's token or the fake's disposal,
        // and canceled here once the wait resumed, so the signal that did not fire keeps no continuation of this round (a signal can stay
        // silent for long: the journal's while the state wakes the wait, and the other way round). Canceling a continuation's token removes it
        // from its antecedent and runs none of this wait's code.
        using var detach = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposal);
        using (detach.Token.UnsafeRegister(static relay => ((TaskCompletionSource)relay!).TrySetResult(), resumed))
        {
            Relay(signal, resumed, detach.Token);
            if (otherSignal is not null)
            {
                Relay(otherSignal, resumed, detach.Token);
            }

            await resumed.Task.ConfigureAwait(false);
        }

        // On the pool, after the relay resumed: the continuation still attached is removed; the one that ran is already done.
        detach.Cancel();

        // The caller's own token, not the linked one, as OperationCanceledException.CancellationToken.
        cancellationToken.ThrowIfCancellationRequested();
        if (disposal.IsCancellationRequested)
        {
            throw new ObjectDisposedException(RestPipelineContext.DisposedObjectName);
        }

        static void Relay(Task signal, TaskCompletionSource resumed, CancellationToken cancellationToken) =>
            _ = signal.ContinueWith(
                static (_, relay) => ((TaskCompletionSource)relay!).TrySetResult(),
                resumed,
                cancellationToken,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default
            );
    }
}
