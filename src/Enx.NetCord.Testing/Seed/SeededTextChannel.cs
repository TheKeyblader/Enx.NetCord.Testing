using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded guild text or announcement channel and creates message fixtures.</summary>
public sealed class SeededTextChannel
{
    private readonly FakeDiscord _fake;

    internal SeededTextChannel(FakeDiscord fake, ulong id)
    {
        _fake = fake;
        Id = id;
    }

    /// <summary>Gets the text channel ID.</summary>
    public ulong Id { get; }

    /// <summary>Replaces the permission overwrite of a role or a user in this channel, as an administrator would.</summary>
    /// <remarks>
    /// The whole overwrite is replaced: a permission left out of both <paramref name="allow"/> and <paramref name="deny"/> is neutral, and one
    /// given in both is allowed. No permission nor role hierarchy is checked. The state publishes the same changes as
    /// <c>PUT /channels/{channel_id}/permissions/{overwrite_id}</c>, which the Gateway sends as <c>CHANNEL_UPDATE</c>, only if the overwrite
    /// changes; no REST request is recorded and no ID is allocated. The permissions of the members in the channel follow at once. On a
    /// category, the channels that had the same overwrites as it take the new ones too; a channel is born with a copy of its category's.
    /// </remarks>
    /// <param name="targetId">A role of the guild of the channel (the guild ID for <c>@everyone</c>) or a user of this fake, member or not.</param>
    /// <param name="allow">The permissions granted.</param>
    /// <param name="deny">The permissions refused.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, <paramref name="targetId"/> is neither a role of its guild nor a user of this fake, or the channel
    /// already has 1000 overwrites. Nothing is written.
    /// </exception>
    public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default) =>
        SeedGuard.SetPermissionOverwrite(_fake, Id, targetId, allow, deny);

    /// <summary>Removes the permission overwrite of a role or a user from this channel.</summary>
    /// <remarks>
    /// Like <see cref="SetPermissionOverwrite"/>, with the changes of <c>DELETE /channels/{channel_id}/permissions/{overwrite_id}</c>.
    /// </remarks>
    /// <param name="targetId">The role or user of the overwrite.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel no longer exists, or it has no overwrite for <paramref name="targetId"/>.</exception>
    public void RemovePermissionOverwrite(ulong targetId) => SeedGuard.RemovePermissionOverwrite(_fake, Id, targetId);

    /// <summary>Creates a new invite to this channel, as a member allowed to would, and returns its code.</summary>
    /// <remarks>
    /// Always a new invite, whose code is derived from an ID of the fake's snowflake generator, as by
    /// <c>POST /channels/{channel_id}/invites</c>. No permission nor membership is checked: the inviter is any user of the fake, the bot
    /// included, and the guild may be one without the bot. The state publishes the change the Gateway sends as <c>INVITE_CREATE</c>; no
    /// REST request is recorded. A member joins through it with <see cref="SeededMemberOptions.InviteCode"/>, and
    /// <see cref="SeededGuild.DeleteInvite"/> revokes it. The inviter signs an INVITE_CREATE audit log entry, which takes one more ID.
    /// </remarks>
    /// <param name="inviterId">The ID of the user who creates the invite.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the defaults of the route: 24 hours, unlimited uses.</param>
    /// <returns>The code of the invite.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="SeededInviteOptions.MaxAge"/>, <see cref="SeededInviteOptions.MaxUses"/> or <see cref="SeededInviteOptions.Uses"/> is
    /// out of bounds.
    /// </exception>
    /// <exception cref="ArgumentException">The invite would be born used up: its uses reach a nonzero maximum.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the inviter is not a user of this fake, or the invite would already be expired. Nothing is written.
    /// </exception>
    public string Invite(ulong inviterId, SeededInviteOptions? options = null) => SeedGuard.CreateInvite(_fake, Id, inviterId, options);

    /// <summary>Creates a public thread that is not started from a message (type 11, or 10 in an announcement channel).</summary>
    /// <remarks>
    /// The owner joins the thread. The state publishes the same changes as <c>POST /channels/{channel_id}/threads</c>, with no REST
    /// request: the thread, its owner as member, and the "thread created" system message of the channel, which has the ID of the thread.
    /// </remarks>
    /// <param name="name">The name of the thread, 1 to 100 characters.</param>
    /// <param name="ownerId">The ID of a member of the guild, the creator of the thread.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the defaults of the channel.</param>
    /// <returns>The thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or <paramref name="name"/> or an option is out of bounds.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="SeededThreadOptions.Invitable"/> is <see langword="false"/> for a public thread, or
    /// <see cref="SeededThreadOptions.AppliedTagIds"/> is set.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the owner is not a member of its guild, or the ID was already assigned. Nothing is written.
    /// </exception>
    public SeededThread Thread(string name, ulong ownerId, ulong? id = null, SeededThreadOptions? options = null) =>
        SeedThreads.Create(_fake, new CreateThreadInput(Id, name, ownerId, Id: id, Public: true), options);

    /// <summary>Creates a private thread (type 12). Text channels only.</summary>
    /// <remarks>Like <see cref="Thread"/>, but no system message is created in the channel.</remarks>
    /// <param name="name">The name of the thread, 1 to 100 characters.</param>
    /// <param name="ownerId">The ID of a member of the guild, the creator of the thread.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the defaults of the channel.</param>
    /// <returns>The thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or <paramref name="name"/> or an option is out of bounds.</exception>
    /// <exception cref="ArgumentException"><see cref="SeededThreadOptions.AppliedTagIds"/> is set.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists or is an announcement channel, the owner is not a member of its guild, or the ID was already assigned.
    /// Nothing is written.
    /// </exception>
    public SeededThread PrivateThread(string name, ulong ownerId, ulong? id = null, SeededThreadOptions? options = null) =>
        SeedThreads.Create(_fake, new CreateThreadInput(Id, name, ownerId, Type: (int)ChannelKind.PrivateThread, Id: id), options);

    /// <summary>Starts a thread from a message of this channel; the thread takes the ID of the message.</summary>
    /// <remarks>
    /// The message is marked as having a thread, and the owner joins the thread. A "thread created" system message is created in the
    /// channel when the message is no longer its last one. In the thread, the oldest message is the starter message, which shows the message
    /// it was started from.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel.</param>
    /// <param name="name">The name of the thread, 1 to 100 characters.</param>
    /// <param name="ownerId">The ID of a member of the guild, the creator of the thread.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the defaults of the channel.</param>
    /// <returns>The thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="name"/> or an option is out of bounds.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="SeededThreadOptions.Invitable"/> is <see langword="false"/>, or <see cref="SeededThreadOptions.AppliedTagIds"/> is set.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel no longer exists, the message is not one of its messages, is a system message or already had a thread, or the owner is
    /// not a member of the guild. Nothing is written.
    /// </exception>
    public SeededThread ThreadFromMessage(ulong messageId, string name, ulong ownerId, SeededThreadOptions? options = null) =>
        SeedThreads.Create(_fake, new CreateThreadInput(Id, name, ownerId, MessageId: messageId), options);

    /// <summary>Creates a message by the specified user and returns the message ID.</summary>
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
    /// Makes a user react to a message of this channel, as a user other than the bot would (the bot reacts through REST). Idempotent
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

    /// <summary>Makes a user pin a message of this channel, as a user other than the bot would (the bot pins through REST).</summary>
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

    /// <summary>Makes a user start typing in this channel, as a user other than the bot would (the bot types through REST).</summary>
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

    /// <summary>Makes a user vote for an answer of the poll of a message of this channel; the bot cannot vote.</summary>
    /// <remarks>
    /// No REST route votes: a test makes its users do it. The state publishes what Discord sends as <c>MESSAGE_POLL_VOTE_ADD</c>, and the
    /// message is not edited.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of a user of this fake, not a bot.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist, the message has no poll, the poll has ended or has no such answer, the thread is archived,
    /// the user is unknown or a bot, or may not act in the channel, the user already voted for this answer, or already voted for another one
    /// of a single-choice poll. Nothing is written.
    /// </exception>
    public void Vote(ulong messageId, int answerId, ulong userId) => SeedGuard.AddPollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Makes a user remove their vote for an answer of the poll of a message of this channel.</summary>
    /// <remarks>No REST route removes a vote. The state publishes what Discord sends as <c>MESSAGE_POLL_VOTE_REMOVE</c>.</remarks>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of the voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist, the message has no poll, the poll has ended or has no such answer, the user is unknown or
    /// a bot, or may not act in the channel, or the user has no vote for this answer. Nothing is written.
    /// </exception>
    public void RemoveVote(ulong messageId, int answerId, ulong userId) => SeedGuard.RemovePollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Ends the poll of a message of this channel now, as its author would (the bot ends its own polls through REST).</summary>
    /// <remarks>
    /// The state publishes the same changes as <c>POST /channels/{channel_id}/polls/{message_id}/expire</c>, with no REST request: the
    /// message is edited, its expiry being the clock's instant, and a poll result message follows. The poll may be anyone's.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this channel that has a poll.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake, the message has no poll, or the poll has ended.
    /// </exception>
    public void EndPoll(ulong messageId) => SeedGuard.EndPoll(_fake, Id, messageId);

    /// <summary>Deletes a message of this channel: by its author, or by a moderator when one is named.</summary>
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

    /// <summary>Makes a member write a message that triggers an auto moderation rule of the guild, and runs the actions of the rule.</summary>
    /// <remarks>
    /// <para>
    /// The fake matches nothing by itself: this gesture is the only way a rule triggers, and it does not check that
    /// <paramref name="content"/> matches the rule. The message is created, unless an action blocks it; then, by action type, the alert is
    /// posted and the member is timed out, the guild owner and administrators excepted. One <c>AUTO_MODERATION_ACTION_EXECUTION</c> per
    /// action that runs.
    /// </para>
    /// <para>No REST request is recorded.</para>
    /// </remarks>
    /// <param name="ruleId">The ID of an enabled rule of the guild about sent messages.</param>
    /// <param name="content">The content the member writes.</param>
    /// <param name="authorId">The ID of a member of the guild who is not a bot.</param>
    /// <param name="matchedKeyword">The word or phrase of the rule that matched, reported as it is; never checked against the rule.</param>
    /// <param name="matchedContent">The part of the content that matched, reported as it is.</param>
    /// <returns>The ID of the message, or <see langword="null"/> when the rule blocks it: a blocked message does not exist.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="content"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel, the rule or the user does not exist, the rule is disabled or about member profiles, the user is not a member or is a
    /// bot, or the rule exempts the user or the channel. Nothing is written.
    /// </exception>
    public ulong? TriggerAutoModeration(
        ulong ruleId,
        string content,
        ulong authorId,
        string? matchedKeyword = null,
        string? matchedContent = null
    ) => SeedAutoModeration.Trigger(_fake, Id, ruleId, content, authorId, matchedKeyword, matchedContent);
}
