namespace Enx.NetCord.Testing;

/// <summary>A thread created through the seed. Carries the message gestures of a text channel.</summary>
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

    /// <summary>Gets the thread ID; for a thread started from a message, also the ID of that message.</summary>
    public ulong Id { get; }

    /// <summary>Creates a message by the specified user in this thread and returns the message ID.</summary>
    /// <remarks>
    /// As <see cref="SeededTextChannel.Message"/>. The author does not become a member of the thread.
    /// </remarks>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The ID of a user of this fake.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
    /// <exception cref="ArgumentException">The components or stickers of <paramref name="options"/> are refused, as for a text channel.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the message, as for a text channel. Nothing is written.</exception>
    public ulong Message(string content, ulong authorId, ulong? id = null, SeededMessageOptions? options = null) =>
        SeedGuard.CreateMessage(_fake, Id, content, authorId, id, options);

    /// <summary>Makes a user react to a message of this thread, as <see cref="SeededTextChannel.Reaction"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread; the starter message of the thread takes no reaction.</param>
    /// <param name="emoji">A unicode emoji (<c>"👍"</c>) or a custom one written <c>name:id</c>.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <param name="burst"><see langword="true"/> for a super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the reaction, as for a text channel.</exception>
    public void Reaction(ulong messageId, string emoji, ulong userId, bool burst = false) =>
        SeedGuard.AddReaction(_fake, Id, messageId, emoji, userId, burst);

    /// <summary>Makes a user pin a message of this thread, as <see cref="SeededTextChannel.Pin"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread.</param>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the pin, as for a text channel.</exception>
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
    /// <exception cref="InvalidOperationException">The state refused the edit, as for a text channel. Nothing is written.</exception>
    public void EditMessage(ulong messageId, string content) => SeedGuard.EditMessage(_fake, Id, messageId, content);

    /// <summary>Deletes a message of this thread, as <see cref="SeededTextChannel.DeleteMessage"/>.</summary>
    /// <param name="messageId">The ID of a message of this thread.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the deletion, as for a text channel. Nothing is written.</exception>
    public void DeleteMessage(ulong messageId) => SeedGuard.DeleteMessage(_fake, Id, messageId);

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
}
