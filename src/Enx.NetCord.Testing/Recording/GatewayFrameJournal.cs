namespace Enx.NetCord.Testing.Recording;

/// <summary>
/// The journal of the Gateway frames of one fake, both directions, closes included (ADR 0009, § 10). Internal: the public
/// <c>Recorded.GatewayFrames</c> projection (<see cref="DiscordRecording"/>) is built from <see cref="SnapshotFrom"/>. Distinct from the REST
/// journal.
/// </summary>
/// <remarks>
/// Leaf lock: nothing else is taken, awaited or called under it. A writer holds the Gateway lock, so the order of the entries is the order of
/// the transitions; a reader takes only the lock of the journal, never the Gateway's.
/// </remarks>
internal sealed class GatewayFrameJournal
{
    private readonly Lock _gate = new();
    private readonly List<GatewayFrameEntry> _entries = [];

    /// <summary>Adds a frame. Call under the Gateway lock.</summary>
    /// <param name="entry">The frame.</param>
    public void Record(GatewayFrameEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
        }
    }

    /// <summary>Returns the frames recorded so far, in order.</summary>
    /// <returns>A copy of the list; the entries are immutable.</returns>
    public IReadOnlyList<GatewayFrameEntry> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries];
        }
    }

    /// <summary>Returns the frames recorded from a position on, in order.</summary>
    /// <param name="start">The number of frames already seen.</param>
    /// <returns>A copy of the tail of the list (empty when nothing is new); the entries are immutable.</returns>
    public IReadOnlyList<GatewayFrameEntry> SnapshotFrom(int start)
    {
        lock (_gate)
        {
            return start >= _entries.Count ? [] : _entries.GetRange(start, _entries.Count - start);
        }
    }
}
