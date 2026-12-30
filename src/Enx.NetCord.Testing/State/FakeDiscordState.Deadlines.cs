namespace Enx.NetCord.Testing.State;

// What is due without a timer (ADR 0021, § 6): polls end at their expiry, external scheduled events start and complete at their hours
// (ADR 0022, § 2) and threads are archived (ADR 0020, § 5), by whatever operation may show them or depend on them, in commits of their own,
// before anything of that operation. Three entry points, so that no operation has to think of it: the resolution of a channel
// (ResolveOperationChannelUnderLock) or of a guild (ResolveOperationGuildUnderLock) by an operation, the opening of a BotViewCommit, and
// the explicit calls of the few operations that resolve neither. Only a route scope and the unchecked reads for inspection run no pass.
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Ends the polls of the whole fake that are due, starts and completes its due external events, then archives the due threads of
    /// <paramref name="guild"/>. Call only under the lock, before any other check of the operation.
    /// </summary>
    /// <param name="guild">The guild whose threads the operation may show, or <see langword="null"/>.</param>
    /// <param name="now">
    /// The instant of the operation; set when the clock was read here, so that the operation writes with the same one. An operation that
    /// read it earlier passes it, since a result message allocates an ID.
    /// </param>
    private void RunDeadlinesUnderLock(GuildEntity? guild, ref DateTimeOffset? now)
    {
        // What the clock does is signed by nobody, even during the request that observes it (ADR 0023, § 1).
        using var unsigned = ActAs(null);

        EndDuePollsUnderLock(ref now);
        StartAndEndDueScheduledEventsUnderLock(ref now);
        if (guild is not null)
        {
            ArchiveDueThreadsUnderLock(guild, ref now);
        }
    }

    /// <summary><see cref="RunDeadlinesUnderLock"/> for the guild of a channel; a private or unknown channel has no thread. Call only under the lock.</summary>
    private void RunDeadlinesOfChannelUnderLock(ulong channelId, ref DateTimeOffset? now) =>
        RunDeadlinesUnderLock(
            _channels.TryGetValue(channelId, out var channel) && channel.GuildId is { } guildId ? _guilds[guildId] : null,
            ref now
        );

    /// <summary>
    /// <see cref="GuildAccess.ResolveGuild"/> for an operation: the due polls end and the due external events start or complete first. Every
    /// operation resolves its guild here; only <see cref="ResolveGuildScope"/>, which writes nothing, and the filter of the guild list of
    /// the bot do not. No thread is archived: the rule of the threads is that of the operations that show one. Call only under the lock,
    /// before any other check.
    /// </summary>
    private StateResult<GuildEntity> ResolveOperationGuildUnderLock(StateCaller caller, ulong guildId, GuildAccessProfile profile)
    {
        DateTimeOffset? now = null;
        return ResolveOperationGuildUnderLock(caller, guildId, profile, ref now);
    }

    /// <summary>The same for an operation that already read the clock: the pass runs with its instant, and sets it otherwise.</summary>
    private StateResult<GuildEntity> ResolveOperationGuildUnderLock(
        StateCaller caller,
        ulong guildId,
        GuildAccessProfile profile,
        ref DateTimeOffset? now
    )
    {
        RunDeadlinesUnderLock(guild: null, ref now);
        return _access.ResolveGuild(caller, guildId, profile);
    }
}
