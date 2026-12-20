using NetCord.Rest;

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

    /// <summary>Gets the components of the message, as the bot would send them; <see langword="null"/> or empty for none.</summary>
    /// <remarks>
    /// Only the fake's bot authors components; they are checked like a REST request's and stored as Discord returns them
    /// (a select menu set at the top level is wrapped in its action row, every component gets an <c>id</c>). They are written
    /// when the message is seeded: changing a component afterwards does not change the message.
    /// </remarks>
    public IEnumerable<IMessageComponentProperties>? Components { get; init; }

    /// <summary>Gets whether the message has the <c>IS_COMPONENTS_V2</c> flag: it then needs components and an empty content.</summary>
    public bool ComponentsV2 { get; init; }
}
