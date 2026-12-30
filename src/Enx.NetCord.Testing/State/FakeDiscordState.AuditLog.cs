using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The audit log (ADR 0023). An operation that has an author and changes something writes its entries itself, in its commit:
// PrepareAuditUnderLock after its refusals and before its first write, RecordAuditUnderLock after its writes and its Publish calls. The
// author and the reason are no parameter of the operations: they follow the flow of execution, set by the REST pipeline around a handler
// and by a gesture of the seed that names its moderator.
internal sealed partial class FakeDiscordState
{
    /// <summary>The longest reason of an audit log entry, in Unicode code points (<c>audit-log.mdx</c>).</summary>
    internal const int MaxAuditLogReasonLength = 512;

    // "Audit log entries are stored for 45 days" (audit-log.mdx).
    private static readonly TimeSpan AuditLogRetention = TimeSpan.FromDays(45);

    // "Requests by the same user in quick succession update the data of the original entry" (audit-log.mdx): the duration is a hypothesis
    // (UR-244), counted from the creation of the entry.
    private static readonly TimeSpan AuditMergeWindow = TimeSpan.FromMinutes(5);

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

    /// <summary>What an operation will record: a new entry, or a count to add to an entry of the log.</summary>
    /// <param name="Entry">The new entry; for a merge, the entry that takes the action.</param>
    /// <param name="Added">The count a merge adds to it, or <see langword="null"/> for a new entry.</param>
    private sealed record AuditDraft(AuditLogEntrySnapshot Entry, int? Added = null);

    /// <summary>
    /// The entry an operation will record, with the current origin and its ID already allocated, so that nothing can throw once the operation
    /// writes. Nothing is written here: an ID reserved for a draft that is not recorded stays unused (ADR 0003). Call only under the lock,
    /// after the refusals of the operation and before its first write, once for each entry, in the order they will be recorded.
    /// </summary>
    /// <remarks>
    /// An action with a count (<see cref="AuditOptions.Count"/>) whose guild has an entry of the same action, author, target and channel,
    /// created less than <see cref="AuditMergeWindow"/> ago, merges into the latest one: no ID is allocated.
    /// </remarks>
    /// <param name="guild">The guild of the log.</param>
    /// <param name="action">One of <see cref="AuditLogAction"/>.</param>
    /// <param name="targetId">What the action is about, or <see langword="null"/>.</param>
    /// <param name="instant">
    /// The instant the operation has read, or <see langword="null"/> when it has read none: the clock is then read only if somebody signs.
    /// </param>
    /// <param name="options">The additional information, or <see langword="null"/>.</param>
    /// <param name="changes">The changes, when the action has some.</param>
    /// <returns>The draft, or <see langword="null"/> when nobody signs the action.</returns>
    private AuditDraft? PrepareAuditUnderLock(
        GuildEntity guild,
        int action,
        ulong? targetId,
        DateTimeOffset? instant,
        AuditOptions? options = null,
        ImmutableArray<AuditChange> changes = default
    )
    {
        if (_auditOrigin.Value is not { } origin)
        {
            return null;
        }

        var now = instant ?? ReadClock();
        if (
            options is { Count: { } count }
            && guild.AuditLog.FindLast(entry =>
                entry.Action == action
                && entry.AuthorId == origin.AuthorId
                && entry.TargetId == targetId
                && entry.Options?.ChannelId == options.ChannelId
                && now - entry.CreatedAt < AuditMergeWindow
            )
                is { } previous
        )
        {
            return new(previous, count);
        }

        return new(
            new(ResolveNewId(null, now), guild.Id, action, origin.AuthorId, targetId, origin.Reason, now)
            {
                Options = options,
                Changes = changes.IsDefault ? [] : changes,
            }
        );
    }

    /// <summary>
    /// Stores a prepared entry and publishes <see cref="AuditLogEntryCreated"/>; a merge only raises the count of its entry, which keeps its
    /// ID and reason and publishes nothing. Never refuses, never allocates. Call only under the lock, after the writes and the facts of the
    /// operation.
    /// </summary>
    private void RecordAuditUnderLock(AuditDraft? draft)
    {
        if (draft is null)
        {
            return;
        }

        var entry = draft.Entry;
        var log = _guilds[entry.GuildId].AuditLog;
        if (draft.Added is { } added)
        {
            var index = log.FindLastIndex(existing => existing.Id == entry.Id);
            var options = log[index].Options!;
            log[index] = log[index] with { Options = options with { Count = options.Count + added } };
            return;
        }

        _assigned.Add(entry.Id);
        log.Add(entry);
        Publish(new AuditLogEntryCreated(NextChangeNumber(), entry));
    }

    /// <summary>
    /// Records an entry that compares an object before and after, with changes only known once the operation has written
    /// (<see cref="AuditChanges"/>). Without any change nothing is recorded, and the ID of the draft stays unused. Never refuses, never
    /// allocates. Call only under the lock, after the writes and the facts of the operation.
    /// </summary>
    private void RecordAuditUnderLock(AuditDraft? draft, ImmutableArray<AuditChange> changes)
    {
        if (draft is not null && !changes.IsEmpty)
        {
            RecordAuditUnderLock(draft with { Entry = draft.Entry with { Changes = changes } });
        }
    }

    // One permission overwrite of a channel (actions 13 to 15): the change is known before the write, so a list written back as it was
    // allocates nothing. Null when nobody signs or nothing differs.
    private AuditDraft? PrepareOverwriteAuditUnderLock(
        GuildEntity guild,
        ulong channelId,
        PermissionOverwriteValue? before,
        PermissionOverwriteValue? after
    )
    {
        var changes = AuditChanges.Overwrite(before, after);
        if (changes.IsEmpty)
        {
            return null;
        }

        var action =
            before is null ? AuditLogAction.ChannelOverwriteCreate
            : after is null ? AuditLogAction.ChannelOverwriteDelete
            : AuditLogAction.ChannelOverwriteUpdate;
        var overwrite = after ?? before!;
        var roleName = overwrite.Kind == PermissionOverwriteKind.Role ? _roles[overwrite.TargetId].Name : null;
        return PrepareAuditUnderLock(
            guild,
            action,
            channelId,
            instant: null,
            new(Id: overwrite.TargetId, Type: overwrite.Kind, RoleName: roleName),
            changes
        );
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

            // The page may show threads: those that are due are archived first, like for any operation that shows one (ADR 0020, § 5).
            RunDeadlinesUnderLock(guild, ref now);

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
            return new AuditLogPage(entries, [.. userIds.Select(id => _users[id].ToSnapshot())])
            {
                Webhooks =
                [
                    .. TargetsOf(entries, AuditLogAction.WebhookCreate, AuditLogAction.WebhookDelete)
                        .Where(_webhooks.ContainsKey)
                        .Select(id => DetailsOf(_webhooks[id])),
                ],
                Threads =
                [
                    .. TargetsOf(entries, AuditLogAction.ThreadCreate, AuditLogAction.ThreadDelete)
                        .Where(_channels.ContainsKey)
                        .Select(id => SnapshotOfChannelUnderLock(_channels[id])),
                ],
            };
        }
    }

    // The targets of the entries about one kind of object, whose actions are a range of values: each once, by ascending ID.
    private static IEnumerable<ulong> TargetsOf(ImmutableArray<AuditLogEntrySnapshot> entries, int first, int last) =>
        entries
            .Where(entry => entry.Action >= first && entry.Action <= last)
            .Select(entry => entry.TargetId)
            .OfType<ulong>()
            .Distinct()
            .Order();
}
