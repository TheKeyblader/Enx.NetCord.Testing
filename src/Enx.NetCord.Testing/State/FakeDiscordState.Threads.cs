using NetCord;

namespace Enx.NetCord.Testing.State;

// Threads (ADR 0020): their creation, what they show and what they are told apart from the other channels by. A thread is a channel of the
// state, kept out of the channel list of its guild (GuildEntity.ThreadIds, ChannelEntity.ThreadIds of the parent). The message operations work
// on it like on any channel; its permissions are those of its parent (FakeDiscordState.Permissions.cs).
internal sealed partial class FakeDiscordState
{
    /// <summary>The auto-archive duration of a thread when neither the request nor its parent gives one, in minutes.</summary>
    internal const int DefaultThreadAutoArchiveDuration = 1440;

    private const int HasThreadFlag = 1 << 5;
    private const int ThreadCreatedMessageType = 18;
    private const int ThreadStarterMessageType = 21;

    /// <summary>
    /// Creates a thread in a text or announcement channel, from one of its messages or not (ADR 0020, § 2). The routes and the seed both come
    /// here. Refusals, in order, before anything is allocated or written: the parent (access), its family
    /// (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>), for the bot <c>CREATE_PRIVATE_THREADS</c> for a private thread and
    /// <c>CREATE_PUBLIC_THREADS</c> otherwise, then for a thread started from a message the message
    /// (<see cref="StateFailureKind.UnknownMessage"/>), its type (<see cref="StateFailureKind.InvalidMessageType"/>) and whether it already had a
    /// thread (<see cref="StateFailureKind.ThreadAlreadyCreated"/>, even once that thread is deleted); otherwise the requested type
    /// (<see cref="StateFailureKind.InvalidThreadType"/>); then the name and the owner, who must be a member of the guild.
    /// <para>
    /// One commit: the thread and its owner as first member, then, in this order, <see cref="ThreadCreated"/>,
    /// <see cref="ThreadMembersUpdated"/> for the owner, a <see cref="MessageEdited"/> for the message the thread starts from
    /// (<c>HAS_THREAD</c>), and a <see cref="MessageCreated"/> for the <c>THREAD_CREATED</c> system message in the parent: with the ID of the
    /// thread for a public thread not started from a message, with a new ID for a thread started from a message that is no longer the last one.
    /// </para>
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The thread to create.</param>
    /// <returns>The thread.</returns>
    internal StateResult<ChannelSnapshot> CreateThread(StateCaller caller, CreateThreadInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            // The due threads are archived before this one is written, with its instant: a thread created archived comes after them.
            DateTimeOffset? instant = null;
            var access = ResolveOperationChannelUnderLock(caller, input.ParentId, ref instant);
            if (!access.TryGetValue(out var parent))
            {
                return access.Failure;
            }

            if (ChannelTraits.Of(parent.Kind).Family != ChannelFamily.Text)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, parent.Id);
            }

            var guild = _guilds[parent.GuildId!.Value];
            var announcement = parent.Kind == ChannelKind.GuildAnnouncement;
            var publicKind = announcement ? ChannelKind.AnnouncementThread : ChannelKind.PublicThread;
            var defaultKind = announcement ? ChannelKind.AnnouncementThread : ChannelKind.PrivateThread;
            var requested = input.MessageId is not null ? (int)publicKind : input.Type ?? (int)(input.Public ? publicKind : defaultKind);

            var required =
                requested == (int)ChannelKind.PrivateThread ? RoutePermissions.CreatePrivateThreads : RoutePermissions.CreatePublicThreads;
            if (CheckPermissionsUnderLock(caller, guild, parent, required) is { } missing)
            {
                return missing;
            }

            MessageEntity? origin = null;
            if (input.MessageId is { } messageId)
            {
                if (!_messages.TryGetValue(messageId, out origin) || origin.ChannelId != parent.Id)
                {
                    return new StateFailure(StateFailureKind.UnknownMessage, messageId);
                }

                if (!IsUserMessageType(origin.Type))
                {
                    return new StateFailure(StateFailureKind.InvalidMessageType, messageId);
                }

                if ((origin.Flags & HasThreadFlag) != 0)
                {
                    return new StateFailure(StateFailureKind.ThreadAlreadyCreated, messageId);
                }
            }
            else
            {
                // A text channel takes public and private threads, an announcement channel only announcement ones.
                var allowed = announcement
                    ? new[] { (int)ChannelKind.AnnouncementThread }
                    : [(int)ChannelKind.PublicThread, (int)ChannelKind.PrivateThread];
                if (!allowed.Contains(requested))
                {
                    return new StateFailure(StateFailureKind.InvalidThreadType, parent.Id, Choices: EquatableArray<int>.From(allowed));
                }
            }

            if (!IsValidChannelName(input.Name))
            {
                return new StateFailure(StateFailureKind.InvalidChannelName, parent.Id);
            }

            if (!_users.TryGetValue(input.OwnerId, out var owner))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.OwnerId);
            }

            if (!_members.TryGetValue((guild.Id, owner.Id), out var ownerMember))
            {
                return new StateFailure(StateFailureKind.UnknownMember, owner.Id);
            }

            // Every ID is allocated before the first write: a generator that throws leaves the state as it was. A thread started from a
            // message has its ID; its system message takes a new one when the message is no longer the last one of the parent.
            var now = instant ?? ReadClock();
            var id = origin?.Id ?? ResolveNewId(input.Id, now);
            ulong? newSystemId = origin is not null && parent.LastMessageId != origin.Id ? ResolveNewId(null, now) : null;
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.ThreadCreate, id, now);
            _assigned.Add(id);

            var kind = (ChannelKind)requested;
            var thread = new ChannelEntity(id, kind, NextOrdinal())
            {
                GuildId = guild.Id,
                Name = input.Name,
                ParentId = parent.Id,
                RateLimitPerUser = input.RateLimitPerUser ?? parent.DefaultThreadRateLimitPerUser ?? 0,
                Thread = new ThreadSettings(owner.Id, now)
                {
                    AutoArchiveDuration = input.AutoArchiveDuration
                        ?? parent.DefaultAutoArchiveDuration
                        ?? DefaultThreadAutoArchiveDuration,
                    Invitable = kind != ChannelKind.PrivateThread || input.Invitable,
                    StartedFromMessage = origin is not null,
                },
            };
            var membership = new ThreadMembership(now);
            thread.Thread.Members.Add(owner.Id, membership);
            _channels.Add(id, thread);
            guild.ThreadIds.Add(id);
            parent.ThreadIds.Add(id);

            // The THREAD_CREATED system message of the parent: for a public thread only.
            MessageEntity? system = null;
            if (origin is not null)
            {
                origin.Flags |= HasThreadFlag;
                if (newSystemId is { } systemId)
                {
                    _assigned.Add(systemId);
                    system = ThreadCreatedMessage(systemId, parent, thread, owner.Id);
                }
            }
            else if (kind != ChannelKind.PrivateThread)
            {
                system = ThreadCreatedMessage(id, parent, thread, owner.Id);
                system.Flags = HasThreadFlag;
            }

            if (system is not null)
            {
                _messages.Add(system.Id, system);
                parent.MessageIds.Add(system.Id);
                if (parent.LastMessageId is not { } lastId || system.Id > lastId)
                {
                    parent.LastMessageId = system.Id;
                }
            }

            var snapshot = SnapshotOfChannelUnderLock(thread);
            Publish(new ThreadCreated(NextChangeNumber(), snapshot));
            Publish(
                new ThreadMembersUpdated(
                    NextChangeNumber(),
                    snapshot,
                    [ThreadMemberDetailsUnderLock(thread, owner.Id, membership)],
                    [],
                    IsCreation: true
                )
            );

            if (origin is not null)
            {
                PublishMessageEdited(parent, origin);
            }

            if (system is not null)
            {
                Publish(new MessageCreated(NextChangeNumber(), Snapshot(system, guild.Id), owner.ToSnapshot(), ownerMember.ToSnapshot()));
            }

            // A thread seeded archived or locked: created as any other, then updated, in the same commit.
            if (input.Archived || input.Locked)
            {
                SetThreadMetadataUnderLock(thread, input.Archived, input.Locked, autoArchiveDuration: null, now);
                snapshot = SnapshotOfChannelUnderLock(thread);
                Publish(new ThreadUpdated(NextChangeNumber(), snapshot, Unarchived: false));
            }

            RecordAuditUnderLock(audit, AuditChanges.Thread(before: null, snapshot));
            return snapshot;
        }
    }

    // The system message of a new thread (type 18): its content is the name, and its reference names the thread, with no message.
    private MessageEntity ThreadCreatedMessage(ulong id, ChannelEntity parent, ChannelEntity thread, ulong ownerId) =>
        new(id, parent.Id, ownerId, NextOrdinal())
        {
            Type = ThreadCreatedMessageType,
            Content = thread.Name!,
            Reference = new MessageReferenceValue(null, thread.Id, parent.GuildId),
        };

    /// <summary>
    /// The detached channel as it is now; a thread also carries the bot's membership of it. Call only under the lock.
    /// </summary>
    private ChannelSnapshot SnapshotOfChannelUnderLock(ChannelEntity channel)
    {
        var snapshot = channel.ToSnapshot();
        return snapshot.Thread is { } thread && _botId is { } botId && channel.Thread!.Members.TryGetValue(botId, out var membership)
            ? snapshot with
            {
                Thread = thread with { BotMember = new ThreadMemberSnapshot(channel.Id, botId, membership.JoinedAt, membership.Flags) },
            }
            : snapshot;
    }

    /// <summary>
    /// The thread a message of its parent started, or whose <c>THREAD_CREATED</c> message it is: both have the ID of the thread. Read when the
    /// message is projected, never stored. Call only under the lock.
    /// </summary>
    private ChannelSnapshot? ThreadOfMessageUnderLock(MessageEntity message) =>
        _channels.TryGetValue(message.Id, out var thread) && thread.Thread is not null && thread.ParentId == message.ChannelId
            ? SnapshotOfChannelUnderLock(thread)
            : null;

    /// <summary>Whether an ID names the starter message of a channel: the channel is a thread started from a message. Call only under the lock.</summary>
    private static bool IsStarterMessage(ChannelEntity channel, ulong messageId) =>
        messageId == channel.Id && channel.Thread is { StartedFromMessage: true };

    /// <summary>
    /// Projects the starter message of a thread (type 21, ADR 0020, § 2), which is not stored since it has the ID of the message the thread was
    /// started from. It shows that message, its author and its instant; once that message is deleted, the owner of the thread stands as author
    /// and <c>referenced_message</c> is <see langword="null"/>. Call only under the lock, for a thread started from a message.
    /// </summary>
    private MessageSnapshot StarterMessageUnderLock(ChannelEntity thread)
    {
        var origin = _messages.TryGetValue(thread.Id, out var found) && found.ChannelId == thread.ParentId ? found : null;
        return new MessageSnapshot(
            thread.Id,
            thread.Id,
            thread.GuildId,
            origin?.AuthorId ?? thread.Thread!.OwnerId,
            string.Empty,
            origin is null ? thread.Thread!.CreateTimestamp : Snowflake.CreatedAt(origin.Id),
            EditedTimestamp: null,
            Tts: false,
            Pinned: false,
            ThreadStarterMessageType,
            Flags: 0,
            origin?.Ordinal ?? thread.Ordinal
        )
        {
            Reference = new MessageReferenceValue(thread.Id, thread.ParentId!.Value, thread.GuildId),
            ReferencedMessage = origin is null ? null : Snapshot(origin, thread.GuildId),
            Webhook = origin?.Webhook,
        };
    }

    /// <summary>
    /// Removes the threads of a channel about to be deleted, by ascending ID, each with its messages, and without a fact of its own (hypothesis,
    /// ADR 0020, § 6): Discord announces the deletion of the parent alone, as for the messages of a channel. Call only under the lock.
    /// </summary>
    private void RemoveThreadsOfChannelUnderLock(ChannelEntity parent)
    {
        foreach (var threadId in parent.ThreadIds.ToList())
        {
            RemoveChannelUnderLock(_channels[threadId]);
        }
    }

    /// <summary>Which threads of a channel a member sees, in growing order.</summary>
    private enum ThreadAccess
    {
        /// <summary>None: the channel itself is not seen, even for a thread the member is in.</summary>
        None,

        /// <summary>The public ones, and the private ones the member is in.</summary>
        Joined,

        /// <summary>All of them: the member has <c>MANAGE_THREADS</c> in the channel.</summary>
        All,
    }

    // What a member sees of the threads of a channel: the only judgment of it, for one thread as for the bot's gain of access. Call only
    // under the lock.
    private ThreadAccess ThreadAccessUnderLock(GuildEntity guild, ChannelEntity parent, MemberEntity member) =>
        !IsViewedUnderLock(guild, parent, member) ? ThreadAccess.None
        : (ChannelPermissionsUnderLock(guild, parent, member) & (ulong)Permissions.ManageThreads) != 0 ? ThreadAccess.All
        : ThreadAccess.Joined;

    private bool IsThreadViewedUnderLock(GuildEntity guild, ChannelEntity thread, MemberEntity member) =>
        ThreadAccessUnderLock(guild, _channels[thread.ParentId!.Value], member) switch
        {
            ThreadAccess.All => true,
            ThreadAccess.Joined => thread.Kind != ChannelKind.PrivateThread || thread.Thread!.Members.ContainsKey(member.UserId),
            _ => false,
        };

    // Whether a private thread is closed to a member who sees its parent: they are neither in it nor a moderator. False for any other channel.
    private bool IsOutOfPrivateThreadUnderLock(GuildEntity guild, ChannelEntity channel, MemberEntity member) =>
        channel.Kind == ChannelKind.PrivateThread
        && !channel.Thread!.Members.ContainsKey(member.UserId)
        && ThreadAccessUnderLock(guild, _channels[channel.ParentId!.Value], member) == ThreadAccess.Joined;
}
