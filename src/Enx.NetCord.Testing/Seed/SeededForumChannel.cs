using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded forum or media channel.</summary>
/// <remarks>A media channel is treated as a forum. Its guidelines, flags and reaction emoji are set through REST.</remarks>
public sealed class SeededForumChannel
{
    private readonly FakeDiscord _fake;

    internal SeededForumChannel(FakeDiscord fake, ulong id)
    {
        ArgumentNullException.ThrowIfNull(fake);
        _fake = fake;
        Id = id;
    }

    /// <summary>Gets the channel ID.</summary>
    public ulong Id { get; }

    /// <summary>Adds a tag to the available tags of this channel and returns its ID.</summary>
    /// <remarks>The Gateway sends CHANNEL_UPDATE; no REST request is recorded.</remarks>
    /// <param name="name">The name, 1 to 20 characters long, that no other tag of the channel has.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="moderated">Whether only a member with <c>MANAGE_THREADS</c> adds the tag to a post or removes it.</param>
    /// <returns>The tag ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or the name is not 1-20 characters long.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel does not exist in this fake, it already has 20 tags, another tag has this name, or the ID was already assigned. Nothing is
    /// written.
    /// </exception>
    public ulong Tag(string name, ulong? id = null, bool moderated = false) => SeedThreads.AddTag(_fake, Id, name, id, moderated);

    /// <summary>Creates a post by a member of the guild: a thread and its first message, which share one ID.</summary>
    /// <remarks>
    /// The author owns the post and joins it. A post needs no tag, even in a channel that requires one. The Gateway sends THREAD_CREATE and
    /// MESSAGE_CREATE; no REST request is recorded.
    /// </remarks>
    /// <param name="name">The title of the post, 1 to 100 characters long.</param>
    /// <param name="content">The content of the first message, 1 to 2000 characters long.</param>
    /// <param name="authorId">The ID of a member of the guild, the bot included.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options of the thread, or <see langword="null"/> for the defaults of the channel.</param>
    /// <returns>The handle of the post.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An explicit ID is zero, or the name, the content or an option is out of bounds.</exception>
    /// <exception cref="ArgumentException">The options close the post to invitations, or apply more than five tags.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel does not exist in this fake, the author is not a member of its guild, a tag is not one of the channel, or the ID was
    /// already assigned. Nothing is written.
    /// </exception>
    public SeededThread Post(string name, string content, ulong authorId, ulong? id = null, SeededThreadOptions? options = null) =>
        SeedThreads.Post(_fake, Id, name, content, authorId, id, options);

    /// <inheritdoc cref="SeededTextChannel.Invite"/>
    public string Invite(ulong inviterId, SeededInviteOptions? options = null) => SeedGuard.CreateInvite(_fake, Id, inviterId, options);

    /// <inheritdoc cref="SeededTextChannel.SetPermissionOverwrite"/>
    public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default) =>
        SeedGuard.SetPermissionOverwrite(_fake, Id, targetId, allow, deny);

    /// <inheritdoc cref="SeededTextChannel.RemovePermissionOverwrite"/>
    public void RemovePermissionOverwrite(ulong targetId) => SeedGuard.RemovePermissionOverwrite(_fake, Id, targetId);
}
