namespace Enx.NetCord.Testing.State;

// The update of a thread (ADR 0020, § 5): its name, its metadata and its slowmode.
internal sealed partial class FakeDiscordState
{
    private const int ChannelNameChangeMessageType = 4;

    /// <summary>
    /// Applies <c>PATCH /channels/{channel_id}</c> to a thread. Refusals, in order, before anything is written: the channel (access, then
    /// <see cref="StateFailureKind.CannotExecuteOnChannelType"/> for a channel that is no thread); then, for the <see cref="StateCaller.Bot"/>
    /// caller: a locked thread without <c>MANAGE_THREADS</c> (<see cref="StateFailureKind.ThreadLocked"/>, whatever is sent); the permission
    /// of each field sent (<see cref="StateFailureKind.MissingPermissions"/>, <c>threads.mdx</c>, "Editing &amp; Deleting Threads"); and an
    /// archived thread that the request does not unarchive and yet changes (<see cref="StateFailureKind.ThreadArchived"/>). Last, the name
    /// (<see cref="StateFailureKind.InvalidChannelName"/>).
    /// <para>
    /// Every accepted update commits a <see cref="ThreadUpdated"/>, even one that changes nothing, followed by the
    /// <c>CHANNEL_NAME_CHANGE</c> message of the thread when the name changes. Archiving, unarchiving and changing the auto-archive duration
    /// set <c>archive_timestamp</c> and count as activity; archiving also unpins the thread. A field a thread of its kind has no use for
    /// (<c>invitable</c> on a public thread, <c>flags</c> and <c>applied_tags</c> outside a forum) is accepted and ignored.
    /// </para>
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The update.</param>
    /// <returns>The thread after the update, or the refusal.</returns>
    internal StateResult<ChannelSnapshot> UpdateThread(StateCaller caller, UpdateThreadInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var resolved = ResolveOperationChannelUnderLock(caller, input.ThreadId, ref instant);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            if (thread.Thread is not { } settings)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, thread.Id);
            }

            if (CheckThreadNotLockedUnderLock(caller, thread) is { } locked)
            {
                return locked;
            }

            if (CheckThreadUpdatePermissionsUnderLock(caller, thread, input) is { } missing)
            {
                return missing;
            }

            var invitable = thread.Kind == ChannelKind.PrivateThread ? input.Invitable : null;
            if (
                caller == StateCaller.Bot
                && settings.Archived
                && input.Archived != false
                && (
                    input.Name is not null
                    || input.Locked is not null
                    || input.AutoArchiveDuration is not null
                    || input.RateLimitPerUser is not null
                    || invitable is not null
                )
            )
            {
                return new StateFailure(StateFailureKind.ThreadArchived, thread.Id);
            }

            if (input.Name is { } requested && !IsValidChannelName(requested))
            {
                return new StateFailure(StateFailureKind.InvalidChannelName, thread.Id);
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            var now = instant ?? ReadClock();
            ulong? renameMessageId = input.Name is { } name && name != thread.Name ? ResolveNewId(null, now) : null;

            var unarchived = settings.Archived && input.Archived == false;
            thread.Name = input.Name ?? thread.Name;
            thread.RateLimitPerUser = input.RateLimitPerUser ?? thread.RateLimitPerUser;
            settings.Invitable = invitable ?? settings.Invitable;
            SetThreadMetadataUnderLock(thread, input.Archived, input.Locked, input.AutoArchiveDuration, now);

            Publish(new ThreadUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(thread), unarchived));
            if (renameMessageId is { } id)
            {
                CreateThreadSystemMessageUnderLock(thread, id, ChannelNameChangeMessageType, now, content: thread.Name!);
            }

            return SnapshotOfChannelUnderLock(thread);
        }
    }

    /// <summary>
    /// The gesture of the seed that archives or reopens a thread: it sets both <c>archived</c> and <c>locked</c>, as a moderator would, with
    /// the archive timestamp, the activity and the <see cref="ThreadUpdated"/> of an update.
    /// </summary>
    /// <param name="threadId">The thread.</param>
    /// <param name="archived">Whether the thread is archived afterwards.</param>
    /// <param name="locked">Whether the thread is locked afterwards.</param>
    /// <returns>
    /// Whether anything changed, or <see cref="StateFailureKind.UnknownChannel"/> or <see cref="StateFailureKind.CannotExecuteOnChannelType"/>.
    /// A thread that was due is archived first, by the lazy pass, whatever the answer.
    /// </returns>
    internal StateResult<bool> SetThreadArchival(ulong threadId, bool archived, bool locked)
    {
        lock (_gate)
        {
            DateTimeOffset? instant = null;
            var resolved = ResolveOperationChannelUnderLock(StateCaller.Fixture, threadId, ref instant);
            if (!resolved.TryGetValue(out var thread))
            {
                return resolved.Failure;
            }

            if (thread.Thread is not { } settings)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, thread.Id);
            }

            if (settings.Archived == archived && settings.Locked == locked)
            {
                return false;
            }

            using var view = TrackBotViewUnderLock(thread.GuildId);
            var unarchived = settings.Archived && !archived;
            SetThreadMetadataUnderLock(thread, archived, locked, autoArchiveDuration: null, instant ?? ReadClock());
            Publish(new ThreadUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(thread), unarchived));
            return true;
        }
    }

    // What each field sent takes of the bot (threads.mdx, "Editing & Deleting Threads"; invitable, flags and applied_tags are hypotheses,
    // docs/technical/rest-validation.md). SEND_MESSAGES is read as SEND_MESSAGES_IN_THREADS in a thread. Call only under the lock.
    private StateFailure? CheckThreadUpdatePermissionsUnderLock(StateCaller caller, ChannelEntity thread, UpdateThreadInput input)
    {
        var moderates =
            input.Locked is not null || input.RateLimitPerUser is not null || input.Invitable is not null || input.Flags is not null;
        var edits =
            input.Name is not null || input.Archived == true || input.AutoArchiveDuration is not null || input.AppliedTagIds is not null;
        var reopens = input.Archived == false && thread.Thread!.Archived;

        if ((edits || reopens) && CheckChannelPermissionsUnderLock(caller, thread, RoutePermissions.SendMessage) is { } cannotSend)
        {
            return cannotSend;
        }

        return moderates || (edits && !IsOwnThreadOfBot(thread))
            ? CheckChannelPermissionsUnderLock(caller, thread, RoutePermissions.ManageThreads)
            : null;
    }

    // Writes the archival metadata a request or the seed gives; null leaves a value as it is. Call only under the lock, for a thread.
    private void SetThreadMetadataUnderLock(
        ChannelEntity thread,
        bool? archived,
        bool? locked,
        int? autoArchiveDuration,
        DateTimeOffset now
    )
    {
        var settings = thread.Thread!;
        settings.Locked = locked ?? settings.Locked;

        var durationChanged = autoArchiveDuration is { } duration && duration != settings.AutoArchiveDuration;
        settings.AutoArchiveDuration = autoArchiveDuration ?? settings.AutoArchiveDuration;

        var archivedChanged = archived is { } value && value != settings.Archived;
        settings.Archived = archived ?? settings.Archived;
        if (!archivedChanged && !durationChanged)
        {
            return;
        }

        settings.LastActivityAt = now;
        if (archivedChanged && settings.Archived)
        {
            settings.ArchiveTimestamp = NextArchiveTime(_channels[thread.ParentId!.Value], now);
            thread.Flags &= ~PinnedThreadFlag;
        }
        else
        {
            settings.ArchiveTimestamp = now;
        }
    }
}
