namespace Enx.NetCord.Testing.State;

// Archived and locked threads (ADR 0020, § 5). Nothing runs on a timer: the threads that are due are archived by whatever operation may
// show a thread of their guild or depend on one, in a commit of their own, before anything of that operation. A thread shows up well beyond
// its own routes (message.thread on the messages of its parent, the resolved channels of an interaction), so the rule is by guild: every
// operation on a channel or a message of a guild runs the pass (ArchiveDueThreadsOfChannelUnderLock), as do the thread lists, the
// projections and the operations that may change what the bot sees (TrackBotViewUnderLock). What an archived or a locked thread then refuses
// is judged by the operations with the checks below. A token route (an incoming webhook, an interaction) judges no permission, so the lock
// never stops it: only the archiving does, and only for an edit.
internal sealed partial class FakeDiscordState
{
    // The flag of a thread pinned in its forum: it is never archived for inactivity, and archiving it removes the flag.
    private const int PinnedThreadFlag = 1 << 1;

    /// <summary>
    /// <see cref="GuildAccess.ResolveChannel"/> for an operation: the threads of the channel's guild that are due are archived first. Every
    /// operation resolves its channel here; only <see cref="ResolveChannelScope"/>, which writes nothing, does not. Call only under the
    /// lock, before any other check.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="now">The instant of the operation; set when the clock was read here, so that the operation writes with the same one.</param>
    private StateResult<ChannelEntity> ResolveOperationChannelUnderLock(StateCaller caller, ulong channelId, ref DateTimeOffset? now)
    {
        ArchiveDueThreadsOfChannelUnderLock(channelId, ref now);
        return _access.ResolveChannel(caller, channelId);
    }

    /// <summary><see cref="ResolveOperationChannelUnderLock(StateCaller, ulong, ref DateTimeOffset?)"/> for an operation that needs no instant.</summary>
    private StateResult<ChannelEntity> ResolveOperationChannelUnderLock(StateCaller caller, ulong channelId)
    {
        DateTimeOffset? now = null;
        return ResolveOperationChannelUnderLock(caller, channelId, ref now);
    }

    /// <summary>
    /// Archives the due threads of the guild of a channel; nothing for a private channel or a channel that does not exist. For an operation
    /// that reaches a channel or a message without <see cref="ResolveOperationChannelUnderLock(StateCaller, ulong, ref DateTimeOffset?)"/>.
    /// Call only under the lock.
    /// </summary>
    private void ArchiveDueThreadsOfChannelUnderLock(ulong channelId, ref DateTimeOffset? now)
    {
        if (_channels.TryGetValue(channelId, out var channel) && channel.GuildId is { } guildId)
        {
            ArchiveDueThreadsUnderLock(_guilds[guildId], ref now);
        }
    }

    /// <summary>
    /// Archives the active threads of a guild whose auto-archive delay has elapsed since their last activity, the pinned ones excepted, by due
    /// instant then by ID, with one <see cref="ThreadUpdated"/> each. The clock is read only when the guild has an active thread. Call only
    /// under the lock.
    /// </summary>
    private void ArchiveDueThreadsUnderLock(GuildEntity guild, ref DateTimeOffset? now)
    {
        List<(ChannelEntity Thread, DateTimeOffset Due)>? active = null;
        foreach (var id in guild.ThreadIds)
        {
            var thread = _channels[id];
            if (thread.Thread is { Archived: false } settings && (thread.Flags & PinnedThreadFlag) == 0)
            {
                (active ??= []).Add((thread, settings.LastActivityAt.AddMinutes(settings.AutoArchiveDuration)));
            }
        }

        if (active is null)
        {
            return;
        }

        var instant = now ??= ReadClock();
        foreach (var (thread, due) in active.Where(x => x.Due <= instant).OrderBy(x => x.Due).ThenBy(x => x.Thread.Id))
        {
            thread.Thread!.Archived = true;
            thread.Thread.ArchiveTimestamp = NextArchiveTime(_channels[thread.ParentId!.Value], due);
            Publish(new ThreadUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(thread), Unarchived: false));
        }
    }

    /// <summary>
    /// The <c>archive_timestamp</c> of a thread being archived: the instant cut to the second, and at least one second after the latest
    /// archival under the same parent. Whole seconds, strictly increasing per parent, because NetCord pages the archived lists with
    /// <c>before</c> written to the second (the rule of <c>NextPinTime</c>). Call only under the lock, to write the value it returns.
    /// </summary>
    private static DateTimeOffset NextArchiveTime(ChannelEntity parent, DateTimeOffset instant)
    {
        var at = instant.AddTicks(-(instant.Ticks % TimeSpan.TicksPerSecond));
        if (parent.LastThreadArchiveTimestamp is { } last && at <= last)
        {
            at = last.AddSeconds(1);
        }

        parent.LastThreadArchiveTimestamp = at;
        return at;
    }

    // An archived thread takes no new content and no edit, whoever asks.
    private static StateFailure? CheckThreadNotArchived(ChannelEntity channel) =>
        channel.Thread is { Archived: true } ? new StateFailure(StateFailureKind.ThreadArchived, channel.Id) : null;

    // A locked thread is closed to the bot without MANAGE_THREADS. Call only under the lock.
    private StateFailure? CheckThreadNotLockedUnderLock(StateCaller caller, ChannelEntity channel) =>
        channel.Thread is { Locked: true } && CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageThreads) is not null
            ? new StateFailure(StateFailureKind.ThreadLocked, channel.Id)
            : null;

    // Editing and pinning: neither in an archived thread, nor in a locked one without MANAGE_THREADS. Call only under the lock.
    private StateFailure? CheckThreadMessagesWritableUnderLock(StateCaller caller, ChannelEntity channel) =>
        CheckThreadNotArchived(channel) ?? CheckThreadNotLockedUnderLock(caller, channel);

    // Deleting messages and removing reactions: closed only in a thread that is both archived and locked (threads.mdx, "Locked Threads").
    // Call only under the lock.
    private StateFailure? CheckThreadMessagesRemovableUnderLock(StateCaller caller, ChannelEntity channel) =>
        channel.Thread is { Archived: true } ? CheckThreadNotLockedUnderLock(caller, channel) : null;

    // Sending in an archived thread unarchives it, in the commit of the message and before its author joins. Call only under the lock, once
    // nothing can refuse the message any more.
    private void UnarchiveForNewMessageUnderLock(ChannelEntity channel, DateTimeOffset now)
    {
        if (channel.Thread is not { Archived: true } thread)
        {
            return;
        }

        thread.Archived = false;
        thread.ArchiveTimestamp = now;
        thread.LastActivityAt = now;
        Publish(new ThreadUpdated(NextChangeNumber(), SnapshotOfChannelUnderLock(channel), Unarchived: true));
    }
}
