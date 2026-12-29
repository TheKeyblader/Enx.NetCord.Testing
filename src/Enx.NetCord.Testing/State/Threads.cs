using System.Collections;
using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The values of a thread (ADR 0020): the block an entity of the Thread family carries, its detached snapshot and the input of its creation.

/// <summary>
/// What only a thread carries (ADR 0020, § 1): set exactly for a <see cref="ChannelFamily.Thread"/> channel. Its counters are not stored here:
/// they are read from the message index of the channel (<see cref="ChannelMessageIds"/>).
/// </summary>
internal sealed class ThreadSettings(ulong ownerId, DateTimeOffset createTimestamp)
{
    internal ulong OwnerId { get; } = ownerId;
    internal bool Archived { get; set; }
    internal DateTimeOffset ArchiveTimestamp { get; set; } = createTimestamp;

    // Minutes of inactivity before Discord archives the thread.
    internal int AutoArchiveDuration { get; set; }
    internal bool Locked { get; set; }

    // Only a private thread shows it: whether a member without MANAGE_THREADS may add others.
    internal bool Invitable { get; set; } = true;
    internal DateTimeOffset CreateTimestamp { get; } = createTimestamp;

    // The creation, then the latest message.
    internal DateTimeOffset LastActivityAt { get; set; } = createTimestamp;

    // Whether the thread was started from a message of its parent: it then shows a projected starter message (type 21).
    internal bool StartedFromMessage { get; init; }

    // The tags of a post, in the order they were applied. Set exactly for a post (a thread of a forum or media channel), whose first message
    // has the ID of the thread and is counted neither by message_count nor by total_message_sent.
    internal ImmutableArray<ulong>? AppliedTagIds { get; set; }

    // By ascending user ID, the order Discord lists the members in.
    internal SortedDictionary<ulong, ThreadMembership> Members { get; } = [];
}

/// <summary>The membership of a user in a thread.</summary>
/// <param name="JoinedAt">When the user last joined the thread.</param>
/// <param name="Flags">The user's thread settings, only used by clients; the fake writes <c>0</c>.</param>
internal sealed record ThreadMembership(DateTimeOffset JoinedAt, int Flags = 0);

/// <summary>The detached membership of a user in a thread.</summary>
/// <param name="ThreadId">The thread ID.</param>
/// <param name="UserId">The user ID.</param>
/// <param name="JoinedAt">When the user last joined the thread.</param>
/// <param name="Flags">The thread member flags.</param>
internal sealed record ThreadMemberSnapshot(ulong ThreadId, ulong UserId, DateTimeOffset JoinedAt, int Flags);

/// <summary>
/// A member of a thread with their membership of the guild and their user: what <c>THREAD_MEMBERS_UPDATE</c> shows of an added member, and
/// what <c>with_member=true</c> reads.
/// </summary>
/// <param name="Thread">The membership of the thread.</param>
/// <param name="Guild">The membership of the guild.</param>
internal sealed record ThreadMemberDetails(ThreadMemberSnapshot Thread, MemberDetails Guild);

/// <summary>The detached thread block of a <see cref="ChannelSnapshot"/>.</summary>
internal sealed record ThreadSnapshot(
    ulong OwnerId,
    bool Archived,
    DateTimeOffset ArchiveTimestamp,
    int AutoArchiveDuration,
    bool Locked,
    bool Invitable,
    DateTimeOffset CreateTimestamp,
    DateTimeOffset LastActivityAt,
    bool StartedFromMessage
)
{
    /// <summary>Gets the number of messages of the thread, the starter message and the first message of a post excluded.</summary>
    internal int MessageCount { get; init; }

    /// <summary>Gets <see cref="MessageCount"/> plus the messages that were deleted: it never goes down.</summary>
    internal int TotalMessageSent { get; init; }

    /// <summary>Gets the number of members of the thread, as stored (the wire stops at 50).</summary>
    internal int MemberCount { get; init; }

    /// <summary>Gets the bot's membership of the thread when the snapshot was taken, or <see langword="null"/>.</summary>
    internal ThreadMemberSnapshot? BotMember { get; init; }

    /// <summary>Gets the tags of a post; <see langword="null"/> for a thread that is no post of a forum or media channel.</summary>
    internal EquatableArray<ulong>? AppliedTagIds { get; init; }
}

/// <summary>
/// The message IDs of a channel, ordered by ID (Discord's ordering). It also remembers how many IDs ever entered it: every message of a channel
/// comes through here, so a thread's <c>total_message_sent</c> needs no bookkeeping in the operations that create and delete messages. The
/// ephemeral messages are kept apart and are not in it.
/// </summary>
internal sealed class ChannelMessageIds : IEnumerable<ulong>
{
    private readonly SortedSet<ulong> _ids = [];

    /// <summary>Gets the number of messages in the channel.</summary>
    internal int Count => _ids.Count;

    /// <summary>Gets the number of messages that were ever in the channel, the deleted ones included.</summary>
    internal int EverAdded { get; private set; }

    internal void Add(ulong id)
    {
        if (_ids.Add(id))
        {
            EverAdded++;
        }
    }

    internal bool Remove(ulong id) => _ids.Remove(id);

    internal bool Contains(ulong id) => _ids.Contains(id);

    internal SortedSet<ulong> GetViewBetween(ulong lower, ulong upper) => _ids.GetViewBetween(lower, upper);

    /// <summary>A copy of the IDs with one more, for a list that shows a message which is not stored (the starter message of a thread).</summary>
    internal SortedSet<ulong> With(ulong id) => new(_ids) { id };

    internal SortedSet<ulong> All => _ids;

    public IEnumerator<ulong> GetEnumerator() => _ids.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>A page of the archived threads of a channel.</summary>
/// <param name="Threads">The threads, the most recently archived first.</param>
/// <param name="HasMore">Whether older ones are left.</param>
internal sealed record ThreadPage(ImmutableArray<ChannelSnapshot> Threads, bool HasMore);

/// <summary>
/// The update of a thread (<c>FakeDiscordState.UpdateThread</c>): a <see langword="null"/> field was not sent and leaves the value as it is.
/// </summary>
/// <param name="ThreadId">The thread.</param>
/// <param name="Name">The new name.</param>
/// <param name="Archived">Whether the thread is archived.</param>
/// <param name="Locked">Whether the thread is locked.</param>
/// <param name="Invitable">Whether members may add others; only kept for a private thread.</param>
/// <param name="AutoArchiveDuration">The minutes of inactivity.</param>
/// <param name="RateLimitPerUser">The slowmode.</param>
/// <param name="Flags">The channel flags; only <c>PINNED</c> means something, in a forum.</param>
/// <param name="AppliedTagIds">The tags of a post of a forum.</param>
internal sealed record UpdateThreadInput(
    ulong ThreadId,
    string? Name = null,
    bool? Archived = null,
    bool? Locked = null,
    bool? Invitable = null,
    int? AutoArchiveDuration = null,
    int? RateLimitPerUser = null,
    int? Flags = null,
    EquatableArray<ulong>? AppliedTagIds = null
);

/// <summary>
/// The post to create in a forum or media channel (<c>FakeDiscordState.CreatePost</c>): a thread and its first message, which share one ID.
/// </summary>
/// <param name="Thread">
/// The thread, whose <see cref="CreateThreadInput.ParentId"/> is the forum or media channel; <see cref="CreateThreadInput.MessageId"/>,
/// <see cref="CreateThreadInput.Type"/>, <see cref="CreateThreadInput.Public"/> and <see cref="CreateThreadInput.Invitable"/> mean nothing.
/// </param>
/// <param name="Message">The first message; its channel, author and ID are set by the operation.</param>
/// <param name="AppliedTagIds">The tags of the post.</param>
internal sealed record CreatePostInput(CreateThreadInput Thread, CreateMessageInput Message, EquatableArray<ulong> AppliedTagIds = default);

/// <summary>A new post: its thread and its first message.</summary>
/// <param name="Thread">The thread.</param>
/// <param name="Message">The first message, in the thread.</param>
internal sealed record PostSnapshot(ChannelSnapshot Thread, MessageSnapshot Message);

/// <summary>The thread to create (<c>FakeDiscordState.CreateThread</c>).</summary>
/// <param name="ParentId">The text or announcement channel the thread is created in.</param>
/// <param name="Name">The name.</param>
/// <param name="OwnerId">The creator, a member of the guild, who joins the thread.</param>
/// <param name="MessageId">The message of the parent the thread is started from, whose ID it takes, or <see langword="null"/>.</param>
/// <param name="Type">
/// The <c>type</c> requested for a thread that is not started from a message, or <see langword="null"/> for the default of the parent: private
/// in a text channel, an announcement thread in an announcement channel. Ignored with <paramref name="MessageId"/>.
/// </param>
/// <param name="Id">An explicit ID for a thread that is not started from a message, or <see langword="null"/>.</param>
/// <param name="AutoArchiveDuration">The minutes of inactivity, or <see langword="null"/> for the default of the parent.</param>
/// <param name="RateLimitPerUser">The slowmode, or <see langword="null"/> for the default of the parent.</param>
/// <param name="Invitable">Whether members may add others; only kept for a private thread.</param>
/// <param name="Public">
/// Whether to create the public thread of the parent's kind (type 11, or 10 in an announcement channel) when <paramref name="Type"/> is not
/// given: the seed's choice, a request has a private thread by default in a text channel.
/// </param>
/// <param name="Archived">Whether the thread is archived in the same commit: the seed's, a request cannot ask for it.</param>
/// <param name="Locked">Whether the thread is locked in the same commit: the seed's, a request cannot ask for it.</param>
internal sealed record CreateThreadInput(
    ulong ParentId,
    string Name,
    ulong OwnerId,
    ulong? MessageId = null,
    int? Type = null,
    ulong? Id = null,
    int? AutoArchiveDuration = null,
    int? RateLimitPerUser = null,
    bool Invitable = true,
    bool Public = false,
    bool Archived = false,
    bool Locked = false
);
