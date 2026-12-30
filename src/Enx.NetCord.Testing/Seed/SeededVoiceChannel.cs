using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded voice or stage channel, puts members in voice in it and creates message fixtures in its chat.</summary>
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

    /// <inheritdoc cref="SeededTextChannel.SetPermissionOverwrite"/>
    public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default) =>
        SeedGuard.SetPermissionOverwrite(_fake, Id, targetId, allow, deny);

    /// <inheritdoc cref="SeededTextChannel.RemovePermissionOverwrite"/>
    public void RemovePermissionOverwrite(ulong targetId) => SeedGuard.RemovePermissionOverwrite(_fake, Id, targetId);

    /// <inheritdoc cref="SeededTextChannel.Invite"/>
    public string Invite(ulong inviterId, SeededInviteOptions? options = null) => SeedGuard.CreateInvite(_fake, Id, inviterId, options);

    /// <summary>Creates a scheduled event hosted in this channel: a stage event in a stage channel, a voice event otherwise.</summary>
    /// <remarks>
    /// The fake never starts such an event by itself: see <see cref="SeededGuild.StartScheduledEvent"/>. No permission is checked and no
    /// REST request is recorded.
    /// </remarks>
    /// <param name="name">The name, 1 to 100 characters.</param>
    /// <param name="creatorId">The ID of a member of the guild.</param>
    /// <param name="start">The scheduled start; it may be in the past.</param>
    /// <param name="end">The scheduled end, after <paramref name="start"/>, or <see langword="null"/> for none.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="description">The description, 1 to 1000 characters, or <see langword="null"/> for none.</param>
    /// <returns>The event ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A length is out of bounds, or <paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="end"/> is not after <paramref name="start"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the user does not exist, the user is not a member of the guild, the guild already has 100 scheduled or active events, or
    /// the ID was already assigned. Nothing is written.
    /// </exception>
    public ulong ScheduledEvent(
        string name,
        ulong creatorId,
        DateTimeOffset start,
        DateTimeOffset? end = null,
        ulong? id = null,
        string? description = null
    ) => SeedScheduledEvents.CreateInChannel(_fake, Id, name, creatorId, start, end, id, description);

    /// <summary>Opens the stage of this stage channel, as a stage moderator would, and returns the ID of the stage instance.</summary>
    /// <remarks>
    /// The stage is guild only, has no scheduled event, and stays open until it is closed: an empty channel does not close it. A stage
    /// channel has one stage at most. To open the stage of a scheduled event, start the event:
    /// <see cref="SeededGuild.StartScheduledEvent"/>. No permission is checked, no voice state changes, no message is posted and no REST
    /// request is recorded.
    /// </remarks>
    /// <param name="topic">The topic, 1 to 120 characters.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <returns>The stage instance ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topic"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The length of <paramref name="topic"/> is out of bounds, or <paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel does not exist, is not a stage channel or already has an open stage, or the ID was already assigned. Nothing is written.
    /// </exception>
    public ulong OpenStage(string topic, ulong? id = null) => SeedStageInstances.Open(_fake, Id, topic, id);

    /// <summary>Closes the stage, as a moderator would or as Discord does once no speaker is left.</summary>
    /// <remarks>A stage that goes with a scheduled event completes that event. No REST request is recorded.</remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel does not exist or has no open stage. Nothing is written.</exception>
    public void CloseStage() => SeedStageInstances.Close(_fake, Id);

    /// <summary>Makes a member join this channel, move to it from another voice channel of the guild, or change their self mute and deafen flags in it.</summary>
    /// <remarks>
    /// <para>
    /// The requested voice state replaces the previous one, as the Gateway opcode 4 does: with no options, the user neither muted nor deafened
    /// themselves. Nothing is published when nothing changes. In a stage channel the member arrives in the audience, <c>suppress</c> set. The
    /// mute and deafen a moderator set stay on the membership and are carried by the new voice state. The state publishes the change the
    /// Gateway sends as <c>VOICE_STATE_UPDATE</c>; no REST request is recorded, no ID is allocated, and neither the <c>CONNECT</c> permission
    /// nor the user limit is checked. The voice state ends with the membership or the channel; no Gateway session ends it.
    /// </para>
    /// <para>
    /// The bot joins voice through its own Gateway client only. Once it is in voice, this moves it as a moderator would, without options:
    /// its session and its own settings are kept.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <param name="options">The self mute and deafen flags, or <see langword="null"/> for neither.</param>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot and <paramref name="options"/> is not <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the user does not exist, the user is not a member of the guild, or is the bot outside of voice. Nothing is written.
    /// </exception>
    public void Join(ulong userId, SeededVoiceStateOptions? options = null) => SeedGuard.JoinVoice(_fake, Id, userId, options);

    /// <summary>Makes a member leave this channel, on their own or disconnected by a moderator other than the bot.</summary>
    /// <remarks>
    /// The member must be in this channel. The state publishes the change the Gateway sends as <c>VOICE_STATE_UPDATE</c> with a
    /// <see langword="null"/> channel; no REST request is recorded. The bot can be disconnected too.
    /// </remarks>
    /// <param name="userId">The ID of a member in this channel.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the user does not exist, or the user is not in this channel. Nothing is written.</exception>
    public void Leave(ulong userId) => SeedGuard.LeaveVoice(_fake, Id, userId);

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
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
    /// <exception cref="ArgumentException">
    /// The components of <paramref name="options"/> are not a structure Discord accepts, contain <see langword="null"/> or cannot be written by NetCord,
    /// they are set by an author who is not the bot, <see cref="SeededMessageOptions.ComponentsV2"/> is set with a content, without
    /// components, with stickers or with a <see cref="SeededMessageOptions.Poll"/>, there are more than three stickers, or the poll is not
    /// one Discord accepts.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the author does not exist in this fake, the ID was already assigned, the channel already has 250 pinned messages,
    /// the replied-to message is not a message of this channel (unknown, deleted, ephemeral, or of another channel) or is a system
    /// message, or a sticker does not exist, is not available, or is not one the author can send in this channel. Nothing is written.
    /// </exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null) =>
        SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>
    /// Makes a user react to a message of the chat of this channel, as a user other than the bot would (the bot reacts through REST). Idempotent
    /// like the route: the same user reacting again with the same emoji changes nothing. The state publishes the same change as the REST route.
    /// </summary>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a new reaction needs that custom emoji to exist in this fake.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction (counted in <c>count_details.burst</c>, listed with <c>type=1</c>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The message or the user does not exist in this fake, the custom emoji of a new reaction does not exist in this fake (seed it with
    /// <see cref="SeededGuild.Emoji"/> or <see cref="DiscordSeed.ApplicationEmoji"/>), or the message already has 20 other emojis.
    /// </exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>Makes a user pin a message of the chat of this channel, as a user other than the bot would (the bot pins through REST).</summary>
    /// <remarks>
    /// The state publishes the same changes as <c>PUT /channels/{channel_id}/messages/pins/{message_id}</c>, with no REST
    /// request: the message becomes pinned and a "pinned a message" system message authored by <paramref name="userId"/> is
    /// created in the channel, with an allocated ID. Idempotent like the route: pinning a pinned message changes nothing.
    /// To create a message that is already pinned, with no system message, use <see cref="SeededMessageOptions.Pinned"/>.
    /// A new pin also writes a <c>MESSAGE_PIN</c> audit log entry signed by <paramref name="userId"/>, which takes a second ID.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The message or the user does not exist in this fake, the message is a system message that cannot be pinned, or the channel already has 250 pinned messages.
    /// </exception>
    public void Pin(ulong messageId, ulong userId) => SeedGuard.PinMessage(_fake, Id, messageId, userId);

    /// <summary>Makes a user start typing in the chat of this channel, as a user other than the bot would (the bot types through REST).</summary>
    /// <remarks>
    /// Nothing is stored and nothing expires: every call publishes the same change as <c>POST /channels/{channel_id}/typing</c>,
    /// with no REST request. A user who is not a member of the guild is accepted, as for a message.
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the user does not exist in this fake. Nothing is written.</exception>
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
    /// The channel or the message does not exist in this fake (an ephemeral message included), the message has a poll, it would be left
    /// empty, or it is a Components V2 message given a content. Nothing is written.
    /// </exception>
    public void EditMessage(ulong messageId, string content) => SeedGuard.EditMessage(_fake, Id, messageId, content);

    /// <summary>Makes a user vote for an answer of the poll of a message of this chat, as <see cref="SeededTextChannel.Vote"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of a user of this fake, not a bot.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the vote, as for a text channel. Nothing is written.</exception>
    public void Vote(ulong messageId, int answerId, ulong userId) => SeedGuard.AddPollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Makes a user remove their vote, as <see cref="SeededTextChannel.RemoveVote"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of the voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the removal, as for a text channel. Nothing is written.</exception>
    public void RemoveVote(ulong messageId, int answerId, ulong userId) => SeedGuard.RemovePollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Ends the poll of a message of this chat now, as <see cref="SeededTextChannel.EndPoll"/>.</summary>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake, the message has no poll, or the poll has ended.
    /// </exception>
    public void EndPoll(ulong messageId) => SeedGuard.EndPoll(_fake, Id, messageId);

    /// <summary>Deletes a message of the chat of this channel: by its author, or by a moderator when one is named.</summary>
    /// <remarks>
    /// The state publishes the same change as <c>DELETE /channels/{channel_id}/messages/{message_id}</c>, with no REST request. Its
    /// ID is never reused. The message may be anyone's, the bot's included. No permission of the moderator is checked, and no ID is
    /// allocated unless a moderator other than the author is named: the audit log entry takes one. A second message of the same author
    /// deleted by the same moderator in the same channel within five minutes adds to the count of that entry.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="moderatorId">
    /// The member who deletes, the bot included, or <see langword="null"/> when the author does. When given and not the author, a
    /// <c>MESSAGE_DELETE</c> audit log entry names them and targets the author.
    /// </param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake (already deleted, or ephemeral), the message is a system message that
    /// cannot be deleted, or the moderator is not a member of the guild. Nothing is written.
    /// </exception>
    public void DeleteMessage(ulong messageId, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.DeleteMessage(_fake, Id, messageId, moderatorId, reason);

    /// <summary>Removes the reaction a user added to a message: the counterpart of <see cref="Reaction"/>, with the same emoji syntax.</summary>
    /// <remarks>
    /// The state publishes the same change as <c>DELETE …/reactions/{emoji_name}/{user_id}</c>, with no REST request. Unlike the
    /// route, the gesture needs a reaction to remove, so a second call throws. A normal and a super reaction are removed separately.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>; a custom emoji is identified by its ID.</param>
    /// <param name="userId">The ID of the user whose reaction is removed.</param>
    /// <param name="burst"><see langword="true"/> to remove the super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake, or the user has no such reaction on the message. Nothing is written.
    /// </exception>
    public void RemoveReaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.RemoveReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>
    /// Makes a member write a message in the chat of this channel that triggers an auto moderation rule, as
    /// <see cref="SeededTextChannel.TriggerAutoModeration"/>.
    /// </summary>
    /// <param name="ruleId">The ID of an enabled rule of the guild about sent messages.</param>
    /// <param name="content">The content the member writes.</param>
    /// <param name="authorId">The ID of a member of the guild who is not a bot.</param>
    /// <param name="matchedKeyword">The word or phrase of the rule that matched, reported as it is.</param>
    /// <param name="matchedContent">The part of the content that matched, reported as it is.</param>
    /// <returns>The ID of the message, or <see langword="null"/> when the rule blocks it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="content"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the trigger, as for a text channel. Nothing is written.</exception>
    public ulong? TriggerAutoModeration(
        ulong ruleId,
        string content,
        ulong authorId,
        string? matchedKeyword = null,
        string? matchedContent = null
    ) => SeedAutoModeration.Trigger(_fake, Id, ruleId, content, authorId, matchedKeyword, matchedContent);
}
