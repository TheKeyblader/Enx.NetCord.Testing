using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The lists of threads (ADR 0020, § 5): the active ones of a guild and the archived ones of a channel. Both first archive the threads of the
// guild that are due, and show the bot's membership of each thread it is in.
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Lists the active threads of a guild the caller sees (<c>GET /guilds/{guild_id}/threads/active</c>), by descending ID. The access is
    /// that of the channel list.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild.</param>
    /// <returns>The threads, or <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ImmutableArray<ChannelSnapshot>> ListActiveThreads(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            if (_guilds.TryGetValue(guildId, out var existing))
            {
                DateTimeOffset? now = null;
                ArchiveDueThreadsUnderLock(existing, ref now);
            }

            var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return ActiveThreadsUnderLock(guild)
                .Where(thread => caller != StateCaller.Bot || !IsUnseenByBotUnderLock(thread))
                .OrderByDescending(thread => thread.Id)
                .Select(SnapshotOfChannelUnderLock)
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Lists the archived threads of a text, announcement, forum or media channel, the public or the private ones, by descending
    /// <c>archive_timestamp</c> (<c>GET …/threads/archived/public</c> and <c>/private</c>). Refusals, in order: the channel (access), for the
    /// bot <c>READ_MESSAGE_HISTORY</c>, and <c>MANAGE_THREADS</c> for the private ones, then the kind of the channel
    /// (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The parent of the threads.</param>
    /// <param name="isPrivate">Whether to list the private threads instead of the public ones.</param>
    /// <param name="before">Only the threads archived strictly before this instant, or <see langword="null"/> for all.</param>
    /// <param name="limit">The most threads to return.</param>
    /// <returns>The page, or the refusal.</returns>
    internal StateResult<ThreadPage> ListArchivedThreads(
        StateCaller caller,
        ulong channelId,
        bool isPrivate,
        DateTimeOffset? before,
        int limit
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            if (_channels.TryGetValue(channelId, out var existing) && existing.GuildId is { } guildId)
            {
                DateTimeOffset? now = null;
                ArchiveDueThreadsUnderLock(_guilds[guildId], ref now);
            }

            var access = _access.ResolveChannel(caller, channelId);
            if (!access.TryGetValue(out var parent))
            {
                return access.Failure;
            }

            var required = isPrivate ? RoutePermissions.ListPrivateArchivedThreads : RoutePermissions.ReadHistory;
            if (CheckChannelPermissionsUnderLock(caller, parent, required) is { } missing)
            {
                return missing;
            }

            if (ChannelTraits.Of(parent.Kind).Family is not (ChannelFamily.Text or ChannelFamily.Forum))
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, parent.Id);
            }

            var archived = parent
                .ThreadIds.Select(id => _channels[id])
                .Where(thread =>
                    thread.Thread!.Archived
                    && thread.Kind == ChannelKind.PrivateThread == isPrivate
                    && (before is not { } bound || thread.Thread.ArchiveTimestamp < bound)
                )
                .OrderByDescending(thread => thread.Thread!.ArchiveTimestamp)
                .ThenByDescending(thread => thread.Id)
                .ToList();
            return new ThreadPage([.. archived.Take(limit).Select(SnapshotOfChannelUnderLock)], archived.Count > limit);
        }
    }

    // The threads of a guild that are not archived, by ascending ID. Call only under the lock, after the archival of the due ones.
    private IEnumerable<ChannelEntity> ActiveThreadsUnderLock(GuildEntity guild) =>
        guild.ThreadIds.Select(id => _channels[id]).Where(thread => !thread.Thread!.Archived);
}
