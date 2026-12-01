using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded voice or stage channel and creates message fixtures in its chat.</summary>
public sealed class SeededVoiceChannel
{
    private readonly FakeDiscord _fake;

    internal SeededVoiceChannel(FakeDiscord fake, ulong id)
    {
        ArgumentNullException.ThrowIfNull(fake);
        _fake = fake;
        Id = id;
    }

    /// <summary>Gets the channel ID.</summary>
    public ulong Id { get; }

    /// <summary>Creates a message by the specified user in the chat of this channel and returns the message ID.</summary>
    /// <remarks>
    /// With an explicit <paramref name="id"/> the message timestamp is the millisecond encoded in that ID, so a test can
    /// compose a snowflake to seed an old message; fixtures need not be created in chronological order.
    /// </remarks>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The ID of a user of this fake.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the author does not exist in this fake, the ID was already assigned, or the channel already has 250 pinned messages.
    /// </exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null)
        => SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>
    /// Makes a user react to a message of the chat of this channel, as a user other than the bot would (the bot reacts through REST). Idempotent
    /// like the route: the same user reacting again with the same emoji changes nothing. The state publishes the same change as the REST route.
    /// </summary>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a custom emoji need not exist.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction (counted in <c>count_details.burst</c>, listed with <c>type=1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The message or the user does not exist in this fake, or the message already has 20 other emojis.</exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false)
        => SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);
}
