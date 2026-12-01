using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded DM or group DM channel and creates message fixtures in it.</summary>
/// <remarks>Only the bot and the current recipients of the channel can author a message or react.</remarks>
public sealed class SeededDMChannel
{
    private readonly FakeDiscord _fake;

    internal SeededDMChannel(FakeDiscord fake, ulong id)
    {
        _fake = fake;
        Id = id;
    }

    /// <summary>Gets the channel ID.</summary>
    public ulong Id { get; }

    /// <summary>Creates a message by the bot or a recipient and returns the message ID.</summary>
    /// <remarks>
    /// With an explicit <paramref name="id"/> the message timestamp is the millisecond encoded in that ID, so a test can
    /// compose a snowflake to seed an old message; fixtures need not be created in chronological order.
    /// </remarks>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The ID of the bot (<see cref="FakeDiscord.ApplicationId"/>) or of a recipient of this channel.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists (the bot left the group), the author is unknown or is not a participant of the channel, or the ID was already assigned.
    /// </exception>
    public ulong Message(string content, ulong authorId, ulong? id = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        SeedGuard.ValidateId(id);
        _fake.ThrowIfDisposed();

        return SeedGuard.Unwrap(_fake.State.CreateMessage(StateCaller.Fixture, new CreateMessageInput(Id, authorId, content, id))).Id;
    }

    /// <summary>
    /// Makes the bot or a recipient react to a message of this channel, as a user other than the bot would (the bot reacts through REST).
    /// Idempotent like the route: the same user reacting again with the same emoji changes nothing. The state publishes the same change as
    /// the REST route.
    /// </summary>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a custom emoji need not exist.</param>
    /// <param name="userId">The ID of the bot or of a recipient of this channel.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction (counted in <c>count_details.burst</c>, listed with <c>type=1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it, the user is unknown or is not a participant of the channel, or the message already has 20 other emojis.
    /// </exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false)
        => SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);
}
