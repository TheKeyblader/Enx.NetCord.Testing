using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded DM or group DM channel and creates message fixtures in it.</summary>
/// <remarks>
/// Only the participants of the channel can author a message, react, pin or type: its current recipients and, in a channel it is part of, the bot.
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
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
    /// <exception cref="ArgumentException">
    /// The components of <paramref name="options"/> are not a structure Discord accepts, contain <see langword="null"/> or cannot be written by NetCord,
    /// they are set by an author who is not the bot, <see cref="SeededMessageOptions.ComponentsV2"/> is set with a content, without
    /// components, with stickers or with a <see cref="SeededMessageOptions.Poll"/>, there are more than three stickers, or the poll is not
    /// one Discord accepts.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists (the bot left the group), the author is unknown or is not a participant of the channel, the ID was already assigned,
    /// the channel already has 250 pinned messages, the replied-to message is not a message of this channel (unknown, deleted, ephemeral,
    /// or of another channel) or is a system message, or a sticker does not exist, is not available, or is not one the author can send in
    /// this channel. Nothing is written.
    /// </exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null) =>
        SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>
    /// Makes a participant of the channel react to one of its messages, as a user other than the bot would (the bot reacts through REST).
    /// Idempotent like the route: the same user reacting again with the same emoji changes nothing. The state publishes the same change as
    /// the REST route.
    /// </summary>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a new reaction needs that custom emoji to exist in this fake.</param>
    /// <param name="userId">The ID of a recipient of this channel, or of the bot where it is part of it.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction (counted in <c>count_details.burst</c>, listed with <c>type=1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it, the user is unknown or is not a participant of the channel, the custom
    /// emoji of a new reaction does not exist in this fake (seed it with <see cref="SeededGuild.Emoji"/> or
    /// <see cref="DiscordSeed.ApplicationEmoji"/>), or the message already has 20 other emojis.
    /// </exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);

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
    public void Pin(ulong messageId, ulong userId) => SeedGuard.PinMessage(_fake, Id, messageId, userId);

    /// <summary>Makes a participant of this channel start typing in it, as a user other than the bot would (the bot types through REST).</summary>
    /// <remarks>
    /// Nothing is stored and nothing expires: every call publishes the same change as <c>POST /channels/{channel_id}/typing</c>,
    /// with no REST request.
    /// </remarks>
    /// <param name="userId">The ID of a recipient of this channel, or of the bot (<see cref="FakeDiscord.ApplicationId"/>) where it is part of it.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, or the user is unknown or is not a participant of the channel. Nothing is written.
    /// </exception>
    public void Typing(ulong userId) => SeedGuard.TriggerTyping(_fake, Id, userId);

    /// <summary>Makes the author of a message replace its content, with no REST request (the bot under test edits through REST).</summary>
    /// <remarks>
    /// The message may be anyone's, the bot's included.
    /// The state publishes the same change as <c>PATCH /channels/{channel_id}/messages/{message_id}</c>, with no REST request: the
    /// edited timestamp is the clock's instant, the mentions are rebuilt from the content, and every call counts, even with an
    /// unchanged content. Embeds, attachments, components, pins and reactions are kept. As for <see cref="Message"/>, the length
    /// of the content is not limited.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="content">The new content.</param>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it (an ephemeral message included), the message has a poll, it would
    /// be left empty, or it is a Components V2 message given a content. Nothing is written.
    /// </exception>
    public void EditMessage(ulong messageId, string content) => SeedGuard.EditMessage(_fake, Id, messageId, content);

    /// <summary>Makes a participant vote for an answer of the poll of a message, as <see cref="SeededTextChannel.Vote"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of a participant of the channel, not a bot.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The state refused the vote, as for a text channel, or the user is not a participant of the channel. Nothing is written.
    /// </exception>
    public void Vote(ulong messageId, int answerId, ulong userId) => SeedGuard.AddPollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Makes a participant remove their vote, as <see cref="SeededTextChannel.RemoveVote"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of the voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the removal, as for a text channel. Nothing is written.</exception>
    public void RemoveVote(ulong messageId, int answerId, ulong userId) => SeedGuard.RemovePollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Ends the poll of a message of this channel now, as <see cref="SeededTextChannel.EndPoll"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake, the message has no poll, or the poll has ended.
    /// </exception>
    public void EndPoll(ulong messageId) => SeedGuard.EndPoll(_fake, Id, messageId);

    /// <summary>Deletes a message of this channel, as its author would.</summary>
    /// <remarks>
    /// The state publishes the same change as <c>DELETE /channels/{channel_id}/messages/{message_id}</c>, with no REST request. Its
    /// ID is never reused. The message may be anyone's, the bot's included.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it (already deleted, or ephemeral), or it is a system message
    /// that cannot be deleted. Nothing is written.
    /// </exception>
    public void DeleteMessage(ulong messageId) => SeedGuard.DeleteMessage(_fake, Id, messageId);

    /// <summary>Removes the reaction a user added to a message: the counterpart of <see cref="Reaction"/>, with the same emoji syntax.</summary>
    /// <remarks>
    /// The state publishes the same change as <c>DELETE …/reactions/{emoji_name}/{user_id}</c>, with no REST request. Unlike the
    /// route, the gesture needs a reaction to remove, so a second call throws. A normal and a super reaction are removed separately.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a custom emoji is identified by its ID.</param>
    /// <param name="userId">The ID of the user whose reaction is removed: a recipient of this channel, or the bot where it is part of it.</param>
    /// <param name="burst"><see langword="true"/> to remove the super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message does not exist in it, or the user has no such reaction on it. Nothing is written.
    /// </exception>
    public void RemoveReaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.RemoveReaction(_fake, Id, messageId, emoji, userId, burst);
}
