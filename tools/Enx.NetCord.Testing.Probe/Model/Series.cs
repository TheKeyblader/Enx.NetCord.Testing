namespace Enx.NetCord.Testing.Probe.Model;

/// <summary>
/// The identifiers a series step captures, one per iteration (<c>{message[1]}</c> … <c>{message[251]}</c>). A later step reads them with
/// <c>ForEach</c>; an iteration that created nothing leaves its item without a value.
/// </summary>
internal sealed class RefList
{
    internal RefList(IReadOnlyList<Ref> items) => Items = items;

    /// <summary>The references, in the order of the iterations.</summary>
    public IReadOnlyList<Ref> Items { get; }

    /// <summary>How many there are.</summary>
    public int Count => Items.Count;
}

/// <summary>
/// A request repeated (<c>Times</c>) or sent once for each item of a list (<c>ForEach</c>): 251 messages, then 251 pins. The step
/// has one expectation for the iterations and, optionally, another for the last one (the 251st pin is refused).
/// </summary>
/// <param name="Count">How many requests.</param>
/// <param name="PerItem">The request of each iteration for a <c>ForEach</c>, or <see langword="null"/> when they are all the step's request.</param>
/// <param name="LastExpectation">The expectation of the last iteration, or <see langword="null"/> for the step's own.</param>
/// <param name="Captured">The identifiers kept from the responses (only from the iterations that created something), or <see langword="null"/>.</param>
/// <param name="CapturePath">Where the identifier is in each response.</param>
/// <param name="CleanupEach">The cleanup of each captured item, registered as the iterations create them.</param>
internal sealed record SeriesSpec(
    int Count,
    IReadOnlyList<ProbeRequestSpec>? PerItem,
    RestExpectation? LastExpectation,
    RefList? Captured,
    string? CapturePath,
    IReadOnlyList<ProbeRequestSpec> CleanupEach
)
{
    /// <summary>
    /// When set, the series stops at the first request Discord refuses (no further one is sent), which is judged by this
    /// expectation; a series that ends without a refusal is a <c>mismatch</c>.
    /// </summary>
    public RestExpectation? Refusal { get; init; }
}
