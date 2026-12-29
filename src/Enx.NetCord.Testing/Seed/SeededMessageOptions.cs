using NetCord;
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

    /// <summary>Gets the ID of the message of the same channel this message replies to; <see langword="null"/> when it is not a reply.</summary>
    /// <remarks>
    /// The message gets the type <c>REPLY</c> (19) and references its target, which must exist in the channel and not be
    /// ephemeral, and must not be a system message (such as the "pinned a message" one). Deleting the target afterwards
    /// leaves the reply and its reference; only <c>referenced_message</c> becomes <see langword="null"/>.
    /// </remarks>
    public ulong? ReplyTo { get; init; }

    /// <summary>Gets whether a reply notifies the author of the replied-to message, who is then among its mentions; <see langword="true"/> by default.</summary>
    /// <remarks>
    /// Without <see cref="ReplyTo"/> it has no effect. When <see langword="false"/>, that author is mentioned only if the
    /// content names them. The choice is kept with the reply: a later edit of its content mentions that author according to it,
    /// even once the replied-to message is deleted, unless the edit sends its own allowed mentions.
    /// </remarks>
    public bool MentionRepliedUser { get; init; } = true;

    /// <summary>Gets the IDs of the stickers of the message, three at most; <see langword="null"/> or empty for none.</summary>
    /// <remarks>
    /// Available stickers of this fake, read once when the message is seeded; their order is kept. A message of the bot takes
    /// only those of the guild of its channel, as through REST; another author sends any of them, in a private channel too.
    /// The message keeps their name and format as they are when it is seeded.
    /// </remarks>
    public IEnumerable<ulong>? StickerIds { get; init; }

    /// <summary>Gets the poll of the message; <see langword="null"/> for none.</summary>
    /// <remarks>
    /// Checked like the poll of a REST request and read once when the message is seeded. It lasts 24 hours unless
    /// <c>DurationInHours</c> says otherwise, from the clock's instant; any author takes one, and the content may be empty. A
    /// message with a poll cannot be edited, nor be a Components V2 message. Nothing ends the poll on a timer: once the clock
    /// passes its expiry, the next operation on a guild, a channel or a message ends it first and adds the poll result message.
    /// </remarks>
    public MessagePollProperties? Poll { get; init; }
}
