using Enx.NetCord.Testing.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest;

/// <summary>
/// The wake-up of the journal (ADR 0007, § 4 and amendment 07C): adding an attempt attached to an interaction completes the signal that a
/// reader armed before it read the journal, with asynchronous continuations, under no lock of a waiter.
/// </summary>
public sealed class RestJournalSignalTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static RestAttempt Attempt(ulong? interactionId = null) =>
        new()
        {
            Method = "GET",
            Path = "/x",
            Outcome = RestAttemptOutcome.Responded,
            InteractionId = interactionId,
        };

    [Fact]
    public void Record_AttemptWithoutAnInteraction_LeavesTheArmedSignalPending()
    {
        var journal = new RestJournal();
        var armed = journal.ArmAttachedSignal();

        journal.Record(Attempt());

        Assert.False(armed.IsCompleted);
        Assert.Same(armed, journal.ArmAttachedSignal());
    }

    [Fact]
    public void Record_AttemptAttachedToAnInteraction_CompletesTheArmedSignalAndArmsANewOne()
    {
        var journal = new RestJournal();
        var armed = journal.ArmAttachedSignal();

        journal.Record(Attempt(5));

        Assert.True(armed.IsCompleted);
        var next = journal.ArmAttachedSignal();
        Assert.NotSame(armed, next);
        Assert.False(next.IsCompleted);
    }

    [Fact]
    public async Task Record_AttachedAttempt_IsAlreadyInTheJournalWhenTheSignalIsCompleted()
    {
        var journal = new RestJournal();
        var armed = journal.ArmAttachedSignal();

        // The reader of the signal reads the journal as soon as it is woken: the attempt that completed the signal must already be there.
        var read = armed.ContinueWith(_ => journal.SnapshotAttachedTo(5), TaskScheduler.Default);
        journal.Record(Attempt(5));

        var seen = await read.WaitAsync(Guard, TestContext.Current.CancellationToken);
        Assert.Equal(5UL, Assert.Single(seen).InteractionId);
    }

    [Fact]
    public void Record_AttachedAttemptBetweenTheArmingAndTheRead_IsSeenByTheReaderThatArmedFirst()
    {
        var journal = new RestJournal();

        // Arm, then an attached attempt arrives before the read: the read sees it and the signal the reader holds is completed (no lost wake-up).
        var armed = journal.ArmAttachedSignal();
        journal.Record(Attempt(5));

        Assert.True(armed.IsCompleted);
        Assert.Single(journal.SnapshotAttachedTo(5));
    }

    [Fact]
    public void SnapshotAttachedTo_SeveralInteractions_KeepsRecordingOrderAndFiltersByInteraction()
    {
        var journal = new RestJournal();
        var first = Attempt(5);
        var other = Attempt(6);
        var second = Attempt(5);
        journal.Record(first);
        journal.Record(Attempt());
        journal.Record(other);
        journal.Record(second);

        Assert.Equal([first, second], journal.SnapshotAttachedTo(5));
        Assert.Equal([other], journal.SnapshotAttachedTo(6));
        Assert.Empty(journal.SnapshotAttachedTo(7));
        Assert.Equal(4, journal.Snapshot().Count);
    }

    [Fact]
    public async Task Record_AttachedAttempt_RunsTheContinuationsOfTheSignalOnAnotherThread()
    {
        var journal = new RestJournal();
        var armed = journal.ArmAttachedSignal();
        using var continued = new ManualResetEventSlim();
        var continuationThread = 0;
        _ = armed.ContinueWith(
            _ =>
            {
                continuationThread = Environment.CurrentManagedThreadId;
                continued.Set();
            },
            TaskContinuationOptions.ExecuteSynchronously
        );

        // A dedicated thread records and then stays alive until the continuation ran: a continuation run inline would run on this very thread,
        // and a thread-pool one cannot reuse the identifier of a thread that is still alive.
        var recordingThread = await Task.Factory.StartNew(
            () =>
            {
                journal.Record(Attempt(5));
                Assert.True(continued.Wait(Guard), "The continuation of the signal never ran.");
                return Environment.CurrentManagedThreadId;
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );

        Assert.NotEqual(recordingThread, continuationThread);
    }
}
