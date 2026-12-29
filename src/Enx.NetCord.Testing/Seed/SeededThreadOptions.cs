namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded thread. A setting left out takes the default of the parent channel.</summary>
public sealed class SeededThreadOptions
{
    /// <summary>Gets the minutes of inactivity before Discord archives the thread: 60, 1440, 4320 or 10080.</summary>
    /// <remarks>Defaults to the parent's default, or 1440. The fake records the value and archives no thread on its own.</remarks>
    public int? AutoArchiveDuration { get; init; }

    /// <summary>Gets the slowmode of the thread, in seconds (0 to 21600). <see langword="null"/> takes the parent's default.</summary>
    public int? Slowmode { get; init; }

    /// <summary>
    /// Gets whether members without <c>MANAGE_THREADS</c> may add others. Only a private thread can set it to <see langword="false"/>.
    /// </summary>
    public bool Invitable { get; init; } = true;
}
