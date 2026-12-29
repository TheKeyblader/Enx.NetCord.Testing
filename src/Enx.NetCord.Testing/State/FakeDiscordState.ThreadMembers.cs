using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The members of a thread (ADR 0020, § 3). A user enters or leaves on their own (JoinThread, LeaveThread: the bot by the "@me" routes, anyone
// else by the seed), or the bot adds or removes them (AddThreadMember, RemoveThreadMember), which also writes a system message in the thread.
// The author of a message of a thread joins it, and leaving the guild leaves its threads. An archived thread takes and loses members and
// stays archived. A thread member is always a member of the guild.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most members a thread has (<c>opcodes-and-status-codes.mdx</c>, <c>30033</c>).</summary>
    internal const int MaxThreadMembers = 1000;

    private const int RecipientAddMessageType = 1;
    private const int RecipientRemoveMessageType = 2;

    /// <summary>
    /// Makes a user enter a thread on their own (<c>PUT …/thread-members/@me</c>, the seed's <c>AddMember</c>): no system message. Refusals: the
    /// thread (access, or <see cref="StateFailureKind.CannotExecuteOnChannelType"/> for another channel), the user
    /// (<see cref="StateFailureKind.UnknownUser"/>, then <see cref="StateFailureKind.UnknownMember"/> outside the guild), then
    /// <see cref="StateFailureKind.MaxThreadMembers"/>. A member of the thread is accepted again and nothing is written.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user who joins.</param>
    /// <returns><see langword="true"/> when the user was not a member of the thread, or the refusal.</returns>
    internal StateResult<bool> JoinThread(StateCaller caller, ulong threadId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var resolved = ResolveThreadUnderLock(caller, threadId, ref instant);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            if (CheckGuildUserUnderLock(thread.GuildId!.Value, userId) is { } unknown)
            {
                return unknown;
            }

            if (thread.Thread!.Members.ContainsKey(userId))
            {
                return false;
            }

            if (thread.Thread.Members.Count >= MaxThreadMembers)
            {
                return new StateFailure(StateFailureKind.MaxThreadMembers, thread.Id);
            }

            PublishThreadJoinUnderLock(thread, userId, instant ?? ReadClock());
            return true;
        }
    }

    /// <summary>
    /// Makes a user leave a thread on their own (<c>DELETE …/thread-members/@me</c>, the seed's <c>RemoveMember</c>): no system message.
    /// Leaving a thread one is not in succeeds and writes nothing. The owner who leaves stays the owner.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user who leaves.</param>
    /// <returns><see langword="true"/> when the user was a member of the thread, or the refusal.</returns>
    internal StateResult<bool> LeaveThread(StateCaller caller, ulong threadId, ulong userId)
    {
        lock (_gate)
        {
            var resolved = ResolveThreadUnderLock(caller, threadId);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            if (!thread.Thread!.Members.Remove(userId))
            {
                return false;
            }

            Publish(new ThreadMembersUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(thread), [], [userId], IsCreation: false));
            return true;
        }
    }

    /// <summary>
    /// Makes the bot add a member of the guild to a thread (<c>PUT …/thread-members/{user_id}</c>). Refusals, in order: the thread;
    /// for the bot <c>SEND_MESSAGES</c>, read as <c>SEND_MESSAGES_IN_THREADS</c> in a thread
    /// (<see cref="StateFailureKind.MissingPermissions"/>); the user (<see cref="StateFailureKind.UnknownUser"/>,
    /// <see cref="StateFailureKind.UnknownMember"/>); for the bot, a locked thread takes <c>MANAGE_THREADS</c>
    /// (<see cref="StateFailureKind.ThreadLocked"/>), then a private thread that is not <c>invitable</c> takes its creator or
    /// <c>MANAGE_THREADS</c>; then <see cref="StateFailureKind.MaxThreadMembers"/>. Adding a member of the thread succeeds and writes
    /// nothing. Adding someone else writes a system message of type 1 in the thread, after <see cref="ThreadMembersUpdated"/>; the bot
    /// that adds itself only joins.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user to add.</param>
    /// <returns><see langword="true"/> when the user was not a member of the thread, or the refusal.</returns>
    internal StateResult<bool> AddThreadMember(StateCaller caller, ulong threadId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var resolved = ResolveThreadUnderLock(caller, threadId, ref instant);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            if (CheckChannelPermissionsUnderLock(caller, thread, RoutePermissions.SendMessage) is { } missing)
            {
                return missing;
            }

            if (CheckGuildUserUnderLock(thread.GuildId!.Value, userId) is { } unknown)
            {
                return unknown;
            }

            if (CheckThreadNotLockedUnderLock(caller, thread) is { } locked)
            {
                return locked;
            }

            if (
                thread.Kind == ChannelKind.PrivateThread
                && !thread.Thread!.Invitable
                && !IsOwnThreadOfBot(thread)
                && CheckChannelPermissionsUnderLock(caller, thread, RoutePermissions.ManageThreads) is { } closed
            )
            {
                return closed;
            }

            if (thread.Thread!.Members.ContainsKey(userId))
            {
                return false;
            }

            if (thread.Thread.Members.Count >= MaxThreadMembers)
            {
                return new StateFailure(StateFailureKind.MaxThreadMembers, thread.Id);
            }

            // The ID of the system message is allocated before the first write: a generator that throws leaves the state as it was.
            var now = instant ?? ReadClock();
            ulong? messageId = userId == _botId ? null : ResolveNewId(null, now);
            PublishThreadJoinUnderLock(thread, userId, now);
            if (messageId is { } id)
            {
                CreateThreadSystemMessageUnderLock(thread, id, RecipientAddMessageType, now, mentionedId: userId);
            }

            return true;
        }
    }

    /// <summary>
    /// Makes the bot remove a member from a thread (<c>DELETE …/thread-members/{user_id}</c>). Refusals, in order: the thread; for the bot,
    /// <c>MANAGE_THREADS</c>, or being the creator of a private thread (<see cref="StateFailureKind.MissingPermissions"/>). Removing a user
    /// who is not in the thread, unknown ones included, succeeds and writes nothing. Removing someone else writes a system message of type 2
    /// in the thread, after <see cref="ThreadMembersUpdated"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user to remove.</param>
    /// <returns><see langword="true"/> when the user was a member of the thread, or the refusal.</returns>
    internal StateResult<bool> RemoveThreadMember(StateCaller caller, ulong threadId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var resolved = ResolveThreadUnderLock(caller, threadId, ref instant);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            if (
                !(thread.Kind == ChannelKind.PrivateThread && IsOwnThreadOfBot(thread))
                && CheckChannelPermissionsUnderLock(caller, thread, RoutePermissions.ManageThreads) is { } missing
            )
            {
                return missing;
            }

            if (!thread.Thread!.Members.ContainsKey(userId))
            {
                return false;
            }

            var now = instant ?? ReadClock();
            ulong? messageId = userId == _botId ? null : ResolveNewId(null, now);
            thread.Thread.Members.Remove(userId);
            Publish(new ThreadMembersUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(thread), [], [userId], IsCreation: false));
            if (messageId is { } id)
            {
                CreateThreadSystemMessageUnderLock(thread, id, RecipientRemoveMessageType, now, mentionedId: userId);
            }

            return true;
        }
    }

    /// <summary>
    /// Reads the membership of a user in a thread: the thread (access, kind), then <see cref="StateFailureKind.UnknownMember"/> for a user
    /// who is not in it, unknown ones included.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="userId">The user.</param>
    /// <returns>The member, with their guild membership and user, or the refusal.</returns>
    internal StateResult<ThreadMemberDetails> GetThreadMember(StateCaller caller, ulong threadId, ulong userId)
    {
        lock (_gate)
        {
            var resolved = ResolveThreadUnderLock(caller, threadId);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            return thread.Thread!.Members.TryGetValue(userId, out var membership)
                ? ThreadMemberDetailsUnderLock(thread, userId, membership)
                : new StateFailure(StateFailureKind.UnknownMember, userId);
        }
    }

    /// <summary>Lists the members of a thread by ascending user ID.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="threadId">The thread.</param>
    /// <param name="after">Only the users with a greater ID, or <see langword="null"/> for all.</param>
    /// <param name="limit">The most members to return.</param>
    /// <returns>The members, with their guild memberships and users, or the refusal.</returns>
    internal StateResult<ImmutableArray<ThreadMemberDetails>> ListThreadMembers(StateCaller caller, ulong threadId, ulong? after, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            var resolved = ResolveThreadUnderLock(caller, threadId);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            return thread
                .Thread!.Members.Where(pair => after is null || pair.Key > after)
                .Take(limit)
                .Select(pair => ThreadMemberDetailsUnderLock(thread, pair.Key, pair.Value))
                .ToImmutableArray();
        }
    }

    // The same for a read, which needs no instant. Call only under the lock.
    private StateResult<ChannelEntity> ResolveThreadUnderLock(StateCaller caller, ulong threadId)
    {
        DateTimeOffset? now = null;
        return ResolveThreadUnderLock(caller, threadId, ref now);
    }

    // The access to the channel (its due threads archived first), then that it is a thread. `now` is the instant of the operation if the
    // clock was read. Call only under the lock.
    private StateResult<ChannelEntity> ResolveThreadUnderLock(StateCaller caller, ulong threadId, ref DateTimeOffset? now)
    {
        var access = ResolveOperationChannelUnderLock(caller, threadId, ref now);
        if (!access.TryGetValue(out var channel))
        {
            return access.Failure;
        }

        return channel.Thread is null ? new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id) : channel;
    }

    // A thread member is a user of the fake who is in the guild. Call only under the lock.
    private StateFailure? CheckGuildUserUnderLock(ulong guildId, ulong userId) =>
        _members.ContainsKey((guildId, userId)) ? null
        : _users.ContainsKey(userId) ? new StateFailure(StateFailureKind.UnknownMember, userId)
        : new StateFailure(StateFailureKind.UnknownUser, userId);

    private bool IsOwnThreadOfBot(ChannelEntity thread) => thread.Thread!.OwnerId == _botId;

    // Call only under the lock, for a member of the thread.
    private ThreadMemberDetails ThreadMemberDetailsUnderLock(ChannelEntity thread, ulong userId, ThreadMembership membership) =>
        new(
            new ThreadMemberSnapshot(thread.Id, userId, membership.JoinedAt, membership.Flags),
            new MemberDetails(_members[(thread.GuildId!.Value, userId)].ToSnapshot(), _users[userId].ToSnapshot())
        );

    // Writes the membership and publishes its fact. Call only under the lock, for a member of the guild who is not in the thread.
    private void PublishThreadJoinUnderLock(ChannelEntity thread, ulong userId, DateTimeOffset now)
    {
        var membership = new ThreadMembership(now);
        thread.Thread!.Members.Add(userId, membership);
        Publish(
            new ThreadMembersUpdated(
                NextChangeNumber(),
                SnapshotOfChannelUnderLock(thread),
                [ThreadMemberDetailsUnderLock(thread, userId, membership)],
                [],
                IsCreation: false
            )
        );
    }

    /// <summary>
    /// The author of a message of a thread joins it (ADR 0020, § 3): a member of the guild who is not in it, while it has room. Past
    /// <see cref="MaxThreadMembers"/> the message is sent and nobody joins. A message of an interaction or of a webhook does not come here,
    /// nor does the system message of an addition or of a removal. Call only under the lock, before the message is announced.
    /// </summary>
    private void JoinAsAuthorUnderLock(ChannelEntity channel, ulong authorId, DateTimeOffset now)
    {
        if (
            channel.Thread is { } thread
            && thread.Members.Count < MaxThreadMembers
            && !thread.Members.ContainsKey(authorId)
            && _members.ContainsKey((channel.GuildId!.Value, authorId))
        )
        {
            PublishThreadJoinUnderLock(channel, authorId, now);
        }
    }

    /// <summary>Removes a user who is no longer a member of the guild from its threads, without a fact (hypothesis). Call only under the lock.</summary>
    private void RemoveFromThreadsUnderLock(GuildEntity guild, ulong userId)
    {
        foreach (var threadId in guild.ThreadIds)
        {
            _channels[threadId].Thread!.Members.Remove(userId);
        }
    }

    // A system message of a thread, authored by the bot (threads.mdx, "New Message Types"): for a member it added or removed, empty and
    // mentioning them; for a rename, with the new name as content. In an archived thread it is no activity: the thread stays archived. The
    // author does not join. Call only under the lock, with the ID already allocated.
    private void CreateThreadSystemMessageUnderLock(
        ChannelEntity thread,
        ulong messageId,
        int type,
        DateTimeOffset now,
        string content = "",
        ulong? mentionedId = null
    )
    {
        var botId = _botId ?? throw new InvalidOperationException("The fake has no bot identity.");
        _assigned.Add(messageId);
        var message = new MessageEntity(messageId, thread.Id, botId, NextOrdinal()) { Type = type, Content = content };
        if (mentionedId is { } mentioned)
        {
            message.MentionUserIds.Add(mentioned);
        }

        _messages.Add(messageId, message);
        thread.MessageIds.Add(messageId);
        if (thread.LastMessageId is not { } lastId || messageId > lastId)
        {
            thread.LastMessageId = messageId;
        }

        if (!thread.Thread!.Archived)
        {
            thread.Thread.LastActivityAt = now;
        }

        Publish(
            new MessageCreated(
                NextChangeNumber(),
                Snapshot(message, thread.GuildId),
                _users[botId].ToSnapshot(),
                AuthorMemberOf(thread, botId)
            )
        );
    }
}
