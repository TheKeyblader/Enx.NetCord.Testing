namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded thread. A setting left out takes the default of the parent channel.</summary>
public sealed class SeededThreadOptions
{
    /// <summary>Gets the minutes of inactivity before Discord archives the thread: 60, 1440, 4320 or 10080.</summary>
    /// <remarks>
    /// Defaults to the parent's default, or 1440. Archiving is lazy: once the clock of the fake passes the deadline, the thread is archived by
    /// the next operation that involves a thread of its guild (a request or a gesture on a thread, a list of threads, a new Gateway session);
    /// nothing is archived before. The default clock is frozen: nothing is archived unless the test advances it. To archive at once, call
    /// <see cref="SeededThread.Archive"/>.
    /// </remarks>
    public int? AutoArchiveDuration { get; init; }

    /// <summary>Gets the slowmode of the thread, in seconds (0 to 21600). <see langword="null"/> takes the parent's default.</summary>
    public int? Slowmode { get; init; }

    /// <summary>Gets whether the thread is created archived.</summary>
    public bool Archived { get; init; }

    /// <summary>Gets whether the thread is created locked: only a member with <c>MANAGE_THREADS</c> writes in it or reopens it.</summary>
    public bool Locked { get; init; }

    /// <summary>
    /// Gets whether members without <c>MANAGE_THREADS</c> may add others. Only a private thread can set it to <see langword="false"/>.
    /// </summary>
    public bool Invitable { get; init; } = true;

    /// <summary>
    /// Gets the tags applied to a post: at most five, all of the forum or media channel. Only <see cref="SeededForumChannel.Post"/> takes
    /// them; a tag given twice is applied once.
    /// </summary>
    public IEnumerable<ulong>? AppliedTagIds { get; init; }
}
