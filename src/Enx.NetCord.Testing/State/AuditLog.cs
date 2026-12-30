using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The audit log (ADR 0023): its values, its fact and the query of its read. The origin, the recorder and the read are in
// FakeDiscordState.AuditLog.cs; each family of operations calls the recorder in its own commit.

/// <summary>The audit log actions the fake writes, by their wire value: NetCord's enumeration does not have all of Discord's.</summary>
internal static class AuditLogAction
{
    public const int MemberKick = 20;
    public const int MemberBanAdd = 22;
    public const int MemberBanRemove = 23;
}

/// <summary>Who the entries written in a flow of execution are signed by (<see cref="FakeDiscordState.ActAs"/>).</summary>
/// <param name="AuthorId">The user who acts.</param>
/// <param name="Reason">The reason of the action, or <see langword="null"/> for none.</param>
internal sealed record AuditOrigin(ulong AuthorId, string? Reason);

/// <summary>An entry of the audit log of a guild: immutable, so it is its own detached value.</summary>
/// <param name="Id">The entry ID, which also carries its creation instant.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Action">The action, one of <see cref="AuditLogAction"/>.</param>
/// <param name="AuthorId">The user who acted.</param>
/// <param name="TargetId">What the action is about, or <see langword="null"/>.</param>
/// <param name="Reason">The reason, or <see langword="null"/> for none.</param>
/// <param name="CreatedAt">The instant of the action on the fake's clock.</param>
internal sealed record AuditLogEntrySnapshot(
    ulong Id,
    ulong GuildId,
    int Action,
    ulong AuthorId,
    ulong? TargetId,
    string? Reason,
    DateTimeOffset CreatedAt
);

/// <summary>
/// An entry was added to the audit log of a guild (the Gateway event <c>GUILD_AUDIT_LOG_ENTRY_CREATE</c>), after the facts of the action it
/// records and in the same commit. Only queued when the bot has <c>VIEW_AUDIT_LOG</c>.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Entry">The entry.</param>
internal sealed record AuditLogEntryCreated(long Number, AuditLogEntrySnapshot Entry) : StateChange(Number);

/// <summary>What <c>GET /guilds/{guild_id}/audit-logs</c> asks for.</summary>
/// <param name="UserId">Only the actions of this user, or <see langword="null"/>.</param>
/// <param name="Action">Only the actions of this type, or <see langword="null"/>.</param>
/// <param name="TargetId">Only the actions about this target, or <see langword="null"/>.</param>
/// <param name="Before">Only entries with an ID below this one, or <see langword="null"/>; with it <paramref name="After"/> is ignored.</param>
/// <param name="After">Only entries with an ID above this one, or <see langword="null"/>.</param>
/// <param name="Limit">The most entries to return.</param>
internal sealed record AuditLogQuery(ulong? UserId, int? Action, ulong? TargetId, ulong? Before, ulong? After, int Limit);

/// <summary>A page of an audit log, detached.</summary>
/// <param name="Entries">The entries, by descending ID, ascending when the query has <c>after</c> alone.</param>
/// <param name="Users">The authors of those entries and the users they are about, by ascending ID, each once.</param>
internal sealed record AuditLogPage(ImmutableArray<AuditLogEntrySnapshot> Entries, ImmutableArray<UserSnapshot> Users);
