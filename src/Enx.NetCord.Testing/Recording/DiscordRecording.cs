using Enx.NetCord.Testing.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Provides read-only observations from one fake.</summary>
/// <remarks>
/// The journal is neither a source of state nor a Gateway barrier: it only reports what already happened.
/// It is never reset, so a test may keep a snapshot taken before an action and compare it afterwards.
/// </remarks>
public sealed class DiscordRecording
{
    private readonly FakeDiscord _discord;
    private readonly RestJournal _journal;
    private readonly Lock _gate = new();

    // An attempt never changes once recorded, so its projection is computed once and shared by every snapshot.
    private readonly List<RecordedRestRequest> _projected = [];

    // The projections of the attempts attached to an interaction, by attempt (reference identity): InteractionResult.Requests hands out the
    // very instances of Requests (ADR 0012, "Identité").
    private readonly Dictionary<RestAttempt, RecordedRestRequest> _attached = new(ReferenceEqualityComparer.Instance);

    internal DiscordRecording(FakeDiscord discord, RestJournal journal, RouteTable routes)
    {
        _discord = discord;
        _journal = journal;
        Routes = routes;
    }

    /// <summary>Gets the route table of the fake, which resolves the route patterns of the assertions.</summary>
    internal RouteTable Routes { get; }

    /// <summary>Throws when the fake has been disposed.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    internal void ThrowIfDisposed() => _discord.ThrowIfDisposed();

    /// <summary>Gets a detached snapshot of completed REST attempts in recording order.</summary>
    /// <remarks>
    /// Every attempt that reached the in-memory transport and ended is listed once, error responses included.
    /// Two concurrent calls have no predictable relative order. Each read returns a new list, so a snapshot taken earlier never changes; the records themselves are immutable and shared between snapshots.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IReadOnlyList<RecordedRestRequest> Requests
    {
        get
        {
            _discord.ThrowIfDisposed();

            lock (_gate)
            {
                CatchUpUnderLock();
                return [.. _projected];
            }
        }
    }

    /// <summary>
    /// Returns the recorded attempts attached to an interaction, in recording order, as the same instances <see cref="Requests"/> lists
    /// (ADR 0007, § 4; ADR 0012). The journal is read once, by <see cref="RestJournal.SnapshotAttachedTo"/>, before anything else: a reader that
    /// reads the state afterwards sees the effect of every request returned here.
    /// </summary>
    /// <param name="interactionId">The interaction.</param>
    /// <returns>A new read-only list (empty when no attempt is attached).</returns>
    internal IReadOnlyList<RecordedRestRequest> AttachedTo(ulong interactionId)
    {
        var attempts = _journal.SnapshotAttachedTo(interactionId);
        if (attempts.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            // The journal only grows: catching up projects every attempt read above, and later ones, which are not returned.
            CatchUpUnderLock();
            return Array.AsReadOnly(attempts.Select(attempt => _attached[attempt]).ToArray());
        }
    }

    private void CatchUpUnderLock()
    {
        foreach (var attempt in _journal.SnapshotFrom(_projected.Count))
        {
            var projected = RecordedRestRequest.From(attempt);
            _projected.Add(projected);
            if (attempt.InteractionId is not null)
            {
                _attached.Add(attempt, projected);
            }
        }
    }
}
