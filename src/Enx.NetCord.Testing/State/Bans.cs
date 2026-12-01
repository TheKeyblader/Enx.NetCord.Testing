using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The guild bans of M1-REST-09: the entity, its detached values, the facts and the inputs. The operations are in FakeDiscordState.Bans.cs.

/// <summary>
/// A ban of a user from a guild. Bans are keyed by guild and user and outlive the membership: banning removes the membership, and a
/// banned user cannot become a member again until the ban is lifted.
/// </summary>
/// <param name="guildId">The guild.</param>
/// <param name="userId">The banned user.</param>
/// <param name="reason">The reason, or <see langword="null"/> for none.</param>
/// <param name="ordinal">The internal creation order.</param>
internal sealed class BanEntity(ulong guildId, ulong userId, string? reason, long ordinal)
{
    internal ulong GuildId { get; } = guildId;
    internal ulong UserId { get; } = userId;
    internal long Ordinal { get; } = ordinal;
    internal string? Reason { get; set; } = reason;

    internal BanSnapshot ToSnapshot() => new(GuildId, UserId, Reason, Ordinal);
}

/// <summary>A detached ban.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="UserId">The banned user.</param>
/// <param name="Reason">The reason, or <see langword="null"/> for none.</param>
/// <param name="Ordinal">The internal creation order.</param>
internal sealed record BanSnapshot(ulong GuildId, ulong UserId, string? Reason, long Ordinal);

/// <summary>A ban with the user it concerns, as the ban routes read it (the Discord <c>GuildBanResponse</c>).</summary>
/// <param name="Ban">The ban.</param>
/// <param name="User">The banned user.</param>
internal sealed record BanDetails(BanSnapshot Ban, UserSnapshot User);

/// <summary>
/// A user was banned from a guild (the Gateway turns it into <c>GUILD_BAN_ADD</c>). When the user was a member, the
/// <see cref="MemberRemoved"/> fact comes first in the same commit; the messages the ban deleted follow, a <see cref="MessageDeleted"/> for a
/// channel with one and a <see cref="MessagesBulkDeleted"/> for a channel with several. Not committed when the user was already banned
/// (see <see cref="BanUpdated"/>).
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Ban">The ban.</param>
/// <param name="User">The banned user.</param>
internal sealed record BanAdded(long Number, BanSnapshot Ban, UserSnapshot User) : StateChange(Number);

/// <summary>
/// A user who was already banned was banned again, with a different reason or with messages to purge. It is an internal fact: Discord has
/// no event for it, so the Gateway does not translate it (no second <c>GUILD_BAN_ADD</c>, to be confirmed, UR-027). It exists because an
/// effective mutation commits at least one fact (ADR 0003); the purged messages follow as their own facts. A re-ban with the same reason and
/// nothing to purge changes nothing and commits nothing.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Ban">The ban after the update.</param>
/// <param name="User">The banned user.</param>
internal sealed record BanUpdated(long Number, BanSnapshot Ban, UserSnapshot User) : StateChange(Number);

/// <summary>A ban was lifted (the Gateway turns it into <c>GUILD_BAN_REMOVE</c>); the ban is as it was.</summary>
/// <param name="Number">The change number.</param>
/// <param name="Ban">The ban that was lifted.</param>
/// <param name="User">The user who is no longer banned.</param>
internal sealed record BanRemoved(long Number, BanSnapshot Ban, UserSnapshot User) : StateChange(Number);

/// <summary>A request to ban one user.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="UserId">The user to ban; they need not be a member.</param>
/// <param name="Reason">The reason (the <c>X-Audit-Log-Reason</c> header), or <see langword="null"/> for none.</param>
/// <param name="DeleteMessageSeconds">How far back the user's messages in the guild are deleted, 0 for none (at most 604800).</param>
internal sealed record BanUserInput(ulong GuildId, ulong UserId, string? Reason = null, int DeleteMessageSeconds = 0);

/// <summary>A request to ban several users at once.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="UserIds">The users to ban, in request order.</param>
/// <param name="Reason">The reason for every ban, or <see langword="null"/> for none.</param>
/// <param name="DeleteMessageSeconds">How far back the messages of every banned user are deleted, 0 for none (at most 604800).</param>
internal sealed record BulkBanInput(ulong GuildId, IReadOnlyList<ulong> UserIds, string? Reason = null, int DeleteMessageSeconds = 0);

/// <summary>The outcome of a bulk ban that banned at least one user.</summary>
/// <param name="BannedUserIds">The users who are now banned, in request order.</param>
/// <param name="FailedUserIds">The users who could not be banned or already were, in request order.</param>
internal sealed record BulkBanResult(ImmutableArray<ulong> BannedUserIds, ImmutableArray<ulong> FailedUserIds);
