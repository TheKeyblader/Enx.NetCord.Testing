namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded message.</summary>
public sealed class SeededMessageOptions
{
    /// <summary>Gets whether the message is created already pinned.</summary>
    /// <remarks>
    /// The pin time is the fake's clock cut to the second, and at least one second after the most recent pin of
    /// the channel: in one channel, pins are strictly ordered in the order they are made, by the seed or through
    /// REST. It does not depend on the message ID. No "pinned a message" system message is created.
    /// </remarks>
    public bool Pinned { get; init; }
}
