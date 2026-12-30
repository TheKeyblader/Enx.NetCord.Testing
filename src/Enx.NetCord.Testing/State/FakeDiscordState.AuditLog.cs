using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The audit log (ADR 0023). An operation that has an author and changes something writes its entry itself, in its commit:
// PrepareAuditUnderLock after its refusals and before its first write, RecordAuditUnderLock after its writes and its Publish calls. The
// author and the reason are no parameter of the operations: they follow the flow of execution, set by the REST pipeline around a handler
// and by a gesture of the seed that names its moderator.
internal sealed partial class FakeDiscordState
{
    /// <summary>The longest reason of an audit log entry, in Unicode code points (<c>audit-log.mdx</c>).</summary>
    internal const int MaxAuditLogReasonLength = 512;

    // "Audit log entries are stored for 45 days" (audit-log.mdx).
    private static readonly TimeSpan AuditLogRetention = TimeSpan.FromDays(45);

    private readonly AsyncLocal<AuditOrigin?> _auditOrigin = new();

    /// <summary>A reason as an entry and a ban keep it: an empty or blank one is none (hypothesis, UR-243).</summary>
    internal static string? NormalizeAuditLogReason(string? reason) => string.IsNullOrWhiteSpace(reason) ? null : reason;

    /// <summary>
    /// Signs, with <paramref name="origin"/>, the entries of the operations run by this flow of execution until the scope is disposed;
    /// <see langword="null"/>: they write none. Neither a request of the bot nor a gesture of the seed sees the origin of another flow.
    /// </summary>
    /// <param name="origin">Who acts, or <see langword="null"/> for nobody.</param>
    /// <returns>The scope that restores the previous origin.</returns>
    internal AuditOriginScope ActAs(AuditOrigin? origin)
    {
        var previous = _auditOrigin.Value;
        _auditOrigin.Value = origin;
        return new(_auditOrigin, previous);
    }

    /// <summary>Restores, when disposed, the origin that was in place before <see cref="ActAs"/>.</summary>
    internal readonly struct AuditOriginScope(AsyncLocal<AuditOrigin?> slot, AuditOrigin? previous) : IDisposable
    {
        public void Dispose() => slot.Value = previous;
    }

    // Whether the current origin is this user, for the actions that write nothing about oneself (a departure is no kick).
    private bool IsAuditAuthor(ulong userId) => _auditOrigin.Value?.AuthorId == userId;

    /// <summary>
    /// The entry an operation will record, with the current origin and its ID already allocated, so that nothing can throw once the operation
    /// writes. Nothing is written here: an ID reserved for a draft that is not recorded stays unused (ADR 0003). Call only under the lock,
    /// after the refusals of the operation and before its first write, once for each entry, in the order they will be recorded.
    /// </summary>
    /// <returns>The draft, or <see langword="null"/> when nobody signs the action.</returns>
    private AuditLogEntrySnapshot? PrepareAuditUnderLock(GuildEntity guild, int action, ulong? targetId, DateTimeOffset now) =>
        _auditOrigin.Value is { } origin
            ? new(ResolveNewId(null, now), guild.Id, action, origin.AuthorId, targetId, origin.Reason, now)
            : null;

    /// <summary>
    /// Stores a prepared entry and publishes <see cref="AuditLogEntryCreated"/>. Never refuses, never allocates. Call only under the lock,
    /// after the writes and the facts of the operation.
    /// </summary>
    private void RecordAuditUnderLock(AuditLogEntrySnapshot? draft)
    {
        if (draft is null)
        {
            return;
        }

        _assigned.Add(draft.Id);
        _guilds[draft.GuildId].AuditLog.Add(draft);
        Publish(new AuditLogEntryCreated(NextChangeNumber(), draft));
    }

    /// <summary>
    /// Reads the audit log of a guild (<c>GET /guilds/{guild_id}/audit-logs</c>). The <see cref="StateCaller.Bot"/> caller needs
    /// <c>VIEW_AUDIT_LOG</c>. An entry older than 45 days on the fake's clock is left out; nothing is removed by a read.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="query">The filters and the page.</param>
    /// <returns>
    /// The page, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or
    /// <see cref="StateFailureKind.MissingPermissions"/>.
    /// </returns>
    internal StateResult<AuditLogPage> ListAuditLog(StateCaller caller, ulong guildId, AuditLogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied, ref now);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ViewAuditLog) is { } refusal)
            {
                return refusal;
            }

            var oldest = (now ?? ReadClock()) - AuditLogRetention;
            var matching = guild.AuditLog.Where(entry =>
                entry.CreatedAt >= oldest
                && (query.UserId is not { } author || entry.AuthorId == author)
                && (query.Action is not { } action || entry.Action == action)
                && (query.TargetId is not { } target || entry.TargetId == target)
                && (query.Before is { } before ? entry.Id < before : query.After is not { } after || entry.Id > after)
            );
            var ordered = query is { Before: null, After: not null }
                ? matching.OrderBy(entry => entry.Id)
                : matching.OrderByDescending(entry => entry.Id);
            ImmutableArray<AuditLogEntrySnapshot> entries = [.. ordered.Take(query.Limit)];

            // IDs are unique across the fake, so a target that is a user ID is that user.
            var userIds = entries
                .Select(entry => entry.AuthorId)
                .Concat(entries.Select(entry => entry.TargetId).OfType<ulong>().Where(_users.ContainsKey))
                .Distinct()
                .Order();
            return new AuditLogPage(entries, [.. userIds.Select(id => _users[id].ToSnapshot())]);
        }
    }
}
