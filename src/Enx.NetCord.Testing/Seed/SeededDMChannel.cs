using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded DM or group DM channel and creates message fixtures in it.</summary>
/// <remarks>
/// Only the participants of the channel can author a message, react or pin: its current recipients and, in a channel it is part of, the bot.
/// In a channel without the bot (<see cref="DiscordSeed.DMChannelBetween"/>, or <see cref="DiscordSeed.GroupDMChannel"/> with
/// <c>withBot: false</c>), the recipients alone do.
/// </remarks>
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

    /// <summary>Creates a message by a participant of the channel (a recipient, or the bot where it is part of it) and returns the message ID.</summary>
    /// <remarks>
    /// With an explicit <paramref name="id"/> the message timestamp is the millisecond encoded in that ID, so a test can
    /// compose a snowflake to seed an old message; fixtures need not be created in chronological order.
    /// </remarks>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The ID of a recipient of this channel, or of the bot (<see cref="FakeDiscord.ApplicationId"/>) where it is part of it.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException">
    /// The components of <paramref name="options"/> are not a structure Discord accepts, contain <see langword="null"/> or cannot be written by NetCord,
    /// the author is not the bot, or <see cref="SeededMessageOptions.ComponentsV2"/> is set with a content or without components.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists (the bot left the group), the author is unknown or is not a participant of the channel, the ID was already assigned,
    /// or the channel already has 250 pinned messages.
    /// </exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null)
        => SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>
    /// Makes a participant of the channel react to one of its messages, as a user other than the bot would (the bot reacts through REST).
    /// Idempotent like the route: the same user reacting again with the same emoji changes nothing. The state publishes the same change as
    /// the REST route.
    /// </summary>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a custom emoji need not exist.</param>
    /// <param name="userId">The ID of a recipient of this channel, or of the bot where it is part of it.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction (counted in <c>count_details.burst</c>, listed with <c>type=1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it, the user is unknown or is not a participant of the channel, or the message already has 20 other emojis.
    /// </exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false)
        => SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>Makes a participant of this channel pin one of its messages, with no REST request.</summary>
    /// <remarks>
    /// The state publishes the same changes as <c>PUT /channels/{channel_id}/messages/pins/{message_id}</c>, with no REST
    /// request: the message becomes pinned and a "pinned a message" system message authored by <paramref name="userId"/> is
    /// created in the channel, with an allocated ID. Idempotent like the route: pinning a pinned message changes nothing.
    /// To create a message that is already pinned, with no system message, use <see cref="SeededMessageOptions.Pinned"/>.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="userId">The ID of a recipient of this channel, or of the bot (<see cref="FakeDiscord.ApplicationId"/>) where it is part of it.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it, the user is unknown or is not a participant of the channel,
    /// the message is a system message that cannot be pinned, or the channel already has 250 pinned messages.
    /// </exception>
    public void Pin(ulong messageId, ulong userId)
        => SeedGuard.PinMessage(_fake, Id, messageId, userId);
}
