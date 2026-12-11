namespace Enx.NetCord.Testing.Rest;

/// <summary>
/// The fake's journal of terminal REST attempts, in the order they were added. The public <c>Recorded.Requests</c>
/// projection (<see cref="DiscordRecording"/>) is built from <see cref="SnapshotFrom"/>.
/// </summary>
/// <remarks>
/// The journal is also a source of wake-up for the readers that wait on an interaction (ADR 0007, § 4 and amendment 07C): adding an attempt that
/// <see cref="RestAttempt.InteractionId"/> attaches to an interaction completes the signal that <see cref="ArmAttachedSignal"/> returned.
/// </remarks>
internal sealed class RestJournal : IRestAttemptSink
{
    private readonly Lock _gate = new();
    private readonly List<RestAttempt> _attempts = [];

    // One signal for the whole journal, like the one of the state (amendment 07C): a condition is re-evaluated at least after every attached
    // attempt, so one attempt wakes the waiters of every interaction. Replaced and completed together, under the lock of the journal.
    private TaskCompletionSource _attached = NewAttachedSignal();

    /// <inheritdoc />
    public void Record(RestAttempt attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);

        lock (_gate)
        {
            _attempts.Add(attempt);

            // Raised after the attempt is in the list, under the lock: a reader woken by it reads the journal again and finds the attempt.
            // The signal runs its continuations asynchronously, so no code of a waiter runs under this lock.
            if (attempt.InteractionId is not null)
            {
                var raised = _attached;
                _attached = NewAttachedSignal();
                raised.TrySetResult();
            }
        }
    }

    /// <summary>
    /// Returns the signal that the next attempt attached to an interaction completes. A reader calls it <b>before</b> it reads the journal
    /// (<see cref="SnapshotAttachedTo"/>): an attempt added after the read has completed the signal it holds, so no wake-up is lost.
    /// </summary>
    /// <returns>A task completed, asynchronously, by the next attached attempt; completing it never runs the code of a waiter.</returns>
    public Task ArmAttachedSignal()
    {
        lock (_gate)
        {
            return _attached.Task;
        }
    }

    /// <summary>Returns the attempts recorded so far, in recording order.</summary>
    /// <returns>A copy of the list; the attempts themselves are detached records.</returns>
    public IReadOnlyList<RestAttempt> Snapshot()
    {
        lock (_gate)
        {
            return [.. _attempts];
        }
    }

    /// <summary>Returns the attempts recorded from a position on, in recording order.</summary>
    /// <param name="start">The number of attempts already seen.</param>
    /// <returns>A copy of the tail of the list (empty when nothing is new).</returns>
    public IReadOnlyList<RestAttempt> SnapshotFrom(int start)
    {
        lock (_gate)
        {
            return start >= _attempts.Count ? [] : [.. _attempts.Skip(start)];
        }
    }

    /// <summary>Returns the attempts attached to an interaction, in recording order.</summary>
    /// <param name="interactionId">The interaction.</param>
    /// <returns>A copy of the matching attempts (empty when none is attached).</returns>
    public IReadOnlyList<RestAttempt> SnapshotAttachedTo(ulong interactionId)
    {
        lock (_gate)
        {
            return [.. _attempts.Where(attempt => attempt.InteractionId == interactionId)];
        }
    }

    // The single factory of the signal: the option is the invariant that keeps a waiter from running under the lock (amendment 07C).
    private static TaskCompletionSource NewAttachedSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
