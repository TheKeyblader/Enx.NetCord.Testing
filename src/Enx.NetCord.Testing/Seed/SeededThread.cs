using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing;

/// <summary>A thread created through the seed. Carries the message gestures of a text channel and those of the members of a thread.</summary>
/// <remarks>
/// A thread has no permission overwrite of its own: those of its parent channel apply to it, with <c>SEND_MESSAGES_IN_THREADS</c> in place
/// of <c>SEND_MESSAGES</c>. A private thread is seen by its members and by whoever has <c>MANAGE_THREADS</c> in the parent.
/// </remarks>
public sealed class SeededThread
{
    private readonly FakeDiscord _fake;

    internal SeededThread(FakeDiscord fake, ulong id)
    {
        _fake = fake;
        Id = id;
    }

    /// <summary>
    /// Gets the thread ID; for a thread started from a message, also the ID of that message; for a post, also the ID of its first message.
    /// </summary>
    public ulong Id { get; }

    /// <summary>Creates a message by the specified user in this thread and returns the message ID.</summary>
    /// <remarks>
    /// As <see cref="SeededTextChannel.Message"/>. The author joins the thread when they are a member of the guild who is not in it and the
    /// thread has fewer than 1000 members. A message reopens an archived thread, locked or not, and leaves its lock as it is.
    /// </remarks>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The ID of a user of this fake.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
    /// <exception cref="ArgumentException">
    /// The components, stickers or poll of <paramref name="options"/> are refused, as for a text channel: a <see cref="SeededMessageOptions.Poll"/>
    /// that Discord does not accept, or set with <see cref="SeededMessageOptions.ComponentsV2"/>, included.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the message, as for a text channel. Nothing is written.</exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null) =>
        SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>Makes a member of the guild join the thread on their own: no "added to the thread" system message.</summary>
    /// <remarks>
    /// A seed convenience in a private thread, which Discord only lets a member enter when invited, moderators aside. The state publishes the
    /// same change as <c>PUT /channels/{channel_id}/thread-members/@me</c> does for the bot, with no REST request.
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread no longer exists, the user does not exist or is not a member of the guild, is already a member of the thread, or the thread
    /// has 1000 members. Nothing is written.
    /// </exception>
    public void AddMember(ulong userId) => SeedThreads.AddMember(_fake, Id, userId);

    /// <summary>Makes a member leave the thread on their own: no "removed from the thread" system message.</summary>
    /// <remarks>Leaving the guild also takes a member out of its threads. No REST request is recorded.</remarks>
    /// <param name="userId">The ID of a member of the thread.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread no longer exists, or the user is not a member of it. Nothing is written.
    /// </exception>
    public void RemoveMember(ulong userId) => SeedThreads.RemoveMember(_fake, Id, userId);

    /// <summary>Archives the thread now, as a moderator would, or as Discord does after inactivity.</summary>
    /// <remarks>
    /// The call sets both the archival and the lock. The archive timestamp is the clock of the fake cut to the second, at least one second
    /// after the previous archival of a thread of the parent. A thread that was already due is archived by the fake before the gesture, which
    /// then has nothing left to change and throws, unless it changes the lock. No REST request is recorded.
    /// </remarks>
    /// <param name="locked">The lock of the thread afterwards: when locked, only a member with <c>MANAGE_THREADS</c> reopens it.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread no longer exists, or it is already archived with this lock. The gesture writes nothing.
    /// </exception>
    public void Archive(bool locked = false) => SeedThreads.SetArchival(_fake, Id, archived: true, locked);

    /// <summary>Reopens an archived thread. Called without argument, it also unlocks a thread that is active and locked.</summary>
    /// <remarks>The call sets both the archival and the lock, and counts as activity. No REST request is recorded.</remarks>
    /// <param name="locked">The lock of the thread afterwards; <see langword="true"/> also locks a thread that is active.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread no longer exists, or it is already active with this lock. The gesture writes nothing.
    /// </exception>
    public void Unarchive(bool locked = false) => SeedThreads.SetArchival(_fake, Id, archived: false, locked);

    /// <summary>Makes a user react to a message of this thread, as <see cref="SeededTextChannel.Reaction"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread; the starter message of the thread takes no reaction.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the reaction, as for a text channel, or the thread is archived.</exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>Makes a user pin a message of this thread, as <see cref="SeededTextChannel.Pin"/>.</summary>
    /// <remarks>
    /// The user is the author of the system message of the pin, and joins the thread as the author of any message does. A new pin also
    /// writes a <c>MESSAGE_PIN</c> audit log entry signed by them.
    /// </remarks>
    /// <param name="messageId">The ID of a message of this thread.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the pin, as for a text channel, or the thread is archived.</exception>
    public void Pin(ulong messageId, ulong userId) => SeedGuard.PinMessage(_fake, Id, messageId, userId);

    /// <summary>Makes a user start typing in this thread, as <see cref="SeededTextChannel.Typing"/>.</summary>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The thread or the user does not exist in this fake. Nothing is written.</exception>
    public void Typing(ulong userId) => SeedGuard.TriggerTyping(_fake, Id, userId);

    /// <summary>Makes the author of a message of this thread replace its content, as <see cref="SeededTextChannel.EditMessage"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread.</param>
    /// <param name="content">The new content.</param>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the edit, as for a text channel, or the thread is archived. Nothing is written.</exception>
    public void EditMessage(ulong messageId, string content) => SeedGuard.EditMessage(_fake, Id, messageId, content);

    /// <summary>Makes a user vote for an answer of the poll of a message of this thread, as <see cref="SeededTextChannel.Vote"/>.</summary>
    /// <remarks>A vote neither reopens an archived thread, nor joins the voter to it, nor counts as activity; a locked thread takes it.</remarks>
    /// <param name="messageId">The ID of a message of this thread that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of a user of this fake, not a bot.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the vote, as for a text channel, or the thread is archived. Nothing is written.</exception>
    public void Vote(ulong messageId, int answerId, ulong userId) => SeedGuard.AddPollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Makes a user remove their vote, as <see cref="SeededTextChannel.RemoveVote"/>; an archived thread lets it.</summary>
    /// <param name="messageId">The ID of a message of this thread that has a poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The ID of the voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the removal, as for a text channel. Nothing is written.</exception>
    public void RemoveVote(ulong messageId, int answerId, ulong userId) => SeedGuard.RemovePollVote(_fake, Id, messageId, answerId, userId);

    /// <summary>Ends the poll of a message of this thread now, as <see cref="SeededTextChannel.EndPoll"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread that has a poll.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The thread or the message does not exist in this fake, the message has no poll, or the poll has ended.
    /// </exception>
    public void EndPoll(ulong messageId) => SeedGuard.EndPoll(_fake, Id, messageId);

    /// <summary>Deletes a message of this thread, as <see cref="SeededTextChannel.DeleteMessage"/>: by its author, or by a moderator when one is named.</summary>
    /// <param name="messageId">The ID of a message of this thread.</param>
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
    /// <exception cref="InvalidOperationException">The state refused the deletion, as for a text channel. Nothing is written.</exception>
    public void DeleteMessage(ulong messageId, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.DeleteMessage(_fake, Id, messageId, moderatorId, reason);

    /// <summary>Removes the reaction a user added to a message of this thread, as <see cref="SeededTextChannel.RemoveReaction"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>.</param>
    /// <param name="userId">The ID of the user whose reaction is removed.</param>
    /// <param name="burst"><see langword="true"/> to remove the super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the removal, as for a text channel. Nothing is written.</exception>
    public void RemoveReaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.RemoveReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>
    /// Makes a member write a message in this thread that triggers an auto moderation rule, as
    /// <see cref="SeededTextChannel.TriggerAutoModeration"/>.
    /// </summary>
    /// <remarks>A message that is not blocked reopens an archived thread and joins its author to it, as <see cref="Message"/> does.</remarks>
    /// <param name="ruleId">The ID of an enabled rule of the guild about sent messages.</param>
    /// <param name="content">The content the member writes.</param>
    /// <param name="authorId">The ID of a member of the guild who is not a bot.</param>
    /// <param name="matchedKeyword">The word or phrase of the rule that matched, reported as it is.</param>
    /// <param name="matchedContent">The part of the content that matched, reported as it is.</param>
    /// <returns>The ID of the message, or <see langword="null"/> when the rule blocks it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="content"/> is empty.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The state refused the trigger, as for a text channel; an exempt channel is the parent of the thread. Nothing is written.
    /// </exception>
    public ulong? TriggerAutoModeration(
        ulong ruleId,
        string content,
        ulong authorId,
        string? matchedKeyword = null,
        string? matchedContent = null
    ) => SeedAutoModeration.Trigger(_fake, Id, ruleId, content, authorId, matchedKeyword, matchedContent);
}
