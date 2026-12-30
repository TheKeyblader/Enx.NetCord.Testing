using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The invites of M4-REST-03: the entity, its detached values, the facts and the inputs. The operations are in FakeDiscordState.Invites.cs.

/// <summary>
/// An invite to a guild channel, keyed by its code. It leaves the state when it is deleted, when it expires (the state forgets it the next
/// time an invite operation runs), when its channel is removed and when a new member uses it for the last time. No route accepts an
/// invite: <see cref="Uses"/> grows only when the seed adds a member through it, or starts where the seed says.
/// </summary>
/// <param name="code">The invite code.</param>
/// <param name="guildId">The guild.</param>
/// <param name="channelId">The channel the invite points to.</param>
/// <param name="inviterId">The user who created the invite, or <see langword="null"/> for none.</param>
/// <param name="maxAge">The lifetime in seconds, 0 for never.</param>
/// <param name="maxUses">The most uses, 0 for unlimited.</param>
/// <param name="temporary">Whether the invite grants temporary membership.</param>
/// <param name="createdAt">When the invite was created.</param>
/// <param name="ordinal">The internal creation order.</param>
internal sealed class InviteEntity(
    string code,
    ulong guildId,
    ulong channelId,
    ulong? inviterId,
    int maxAge,
    int maxUses,
    bool temporary,
    DateTimeOffset createdAt,
    long ordinal
)
{
    internal string Code { get; } = code;
    internal ulong GuildId { get; } = guildId;
    internal ulong ChannelId { get; } = channelId;
    internal ulong? InviterId { get; } = inviterId;
    internal int MaxAge { get; } = maxAge;
    internal int MaxUses { get; } = maxUses;
    internal bool Temporary { get; } = temporary;
    internal DateTimeOffset CreatedAt { get; } = createdAt;
    internal long Ordinal { get; } = ordinal;
    internal int Uses { get; set; }
    internal int? TargetType { get; set; }
    internal ulong? TargetUserId { get; set; }
    internal ulong? TargetApplicationId { get; set; }

    // The `role_ids` given to who joins through the invite; a role deleted since stays listed and is skipped at the arrival.
    internal ImmutableArray<ulong> RoleIds { get; init; } = [];

    /// <summary>Gets the instant the invite stops working, or <see langword="null"/> when it never expires.</summary>
    internal DateTimeOffset? ExpiresAt => ExpiryOf(CreatedAt, MaxAge);

    internal bool IsExpiredAt(DateTimeOffset now) => ExpiresAt is { } expiresAt && now >= expiresAt;

    // A seeded creation instant may be any future one: the end of the lifetime stops at the last instant there is.
    internal static DateTimeOffset? ExpiryOf(DateTimeOffset createdAt, int maxAge)
    {
        if (maxAge == 0)
        {
            return null;
        }

        return createdAt > DateTimeOffset.MaxValue.AddSeconds(-maxAge) ? DateTimeOffset.MaxValue : createdAt.AddSeconds(maxAge);
    }

    internal InviteSnapshot ToSnapshot() =>
        new(
            Code,
            GuildId,
            ChannelId,
            InviterId,
            MaxAge,
            MaxUses,
            Temporary,
            Uses,
            CreatedAt,
            ExpiresAt,
            TargetType,
            TargetUserId,
            TargetApplicationId,
            Ordinal
        )
        {
            RoleIds = RoleIds,
        };
}

/// <summary>A detached invite.</summary>
/// <param name="Code">The invite code.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelId">The channel the invite points to.</param>
/// <param name="InviterId">The user who created the invite, or <see langword="null"/> for none.</param>
/// <param name="MaxAge">The lifetime in seconds, 0 for never.</param>
/// <param name="MaxUses">The most uses, 0 for unlimited.</param>
/// <param name="Temporary">Whether the invite grants temporary membership.</param>
/// <param name="Uses">How many times the invite was used.</param>
/// <param name="CreatedAt">When the invite was created.</param>
/// <param name="ExpiresAt">When the invite stops working, or <see langword="null"/> for never.</param>
/// <param name="TargetType">The type of target (1 stream, 2 embedded application), or <see langword="null"/> for none.</param>
/// <param name="TargetUserId">The user whose stream the invite shows, or <see langword="null"/>.</param>
/// <param name="TargetApplicationId">The embedded application the invite opens, or <see langword="null"/>.</param>
/// <param name="Ordinal">The internal creation order.</param>
internal sealed record InviteSnapshot(
    string Code,
    ulong GuildId,
    ulong ChannelId,
    ulong? InviterId,
    int MaxAge,
    int MaxUses,
    bool Temporary,
    int Uses,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    int? TargetType,
    ulong? TargetUserId,
    ulong? TargetApplicationId,
    long Ordinal
)
{
    /// <summary>
    /// Gets the roles given to who joins through the invite, as they were kept at its creation (a role deleted since stays listed); empty
    /// without one.
    /// </summary>
    internal ImmutableArray<ulong> RoleIds { get; init; } = [];
}

/// <summary>An invite with what the invite routes render of it: its guild, its channel, its inviter, its target user and the guild's counts, taken under one lock.</summary>
/// <param name="Invite">The invite.</param>
/// <param name="Guild">The guild.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Inviter">The inviter, or <see langword="null"/>.</param>
/// <param name="TargetUser">The target user, or <see langword="null"/>.</param>
/// <param name="MemberCount">The number of members of the guild.</param>
/// <param name="PresenceCount">The number of members who are not offline, the bot never counted.</param>
internal sealed record InviteDetails(
    InviteSnapshot Invite,
    GuildSnapshot Guild,
    ChannelSnapshot Channel,
    UserSnapshot? Inviter,
    UserSnapshot? TargetUser,
    int MemberCount,
    int PresenceCount
)
{
    /// <summary>Gets whether the reader may not see the invite metadata (<c>GET /guilds/{guild_id}/invites</c> without <c>MANAGE_GUILD</c>).</summary>
    internal bool MetadataHidden { get; init; }

    /// <summary>Gets the roles a member would get by joining through the invite now, as they are now.</summary>
    internal ImmutableArray<RoleSnapshot> Roles { get; init; } = [];
}

/// <summary>
/// An invite was created (the Gateway turns it into <c>INVITE_CREATE</c>). Not committed when the request reused an existing invite.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Invite">The invite.</param>
/// <param name="Inviter">The inviter, or <see langword="null"/>.</param>
internal sealed record InviteCreated(long Number, InviteSnapshot Invite, UserSnapshot? Inviter) : StateChange(Number)
{
    /// <summary>Gets the user whose stream the invite shows, set only on the fact queued for the Gateway (<c>target_user</c>).</summary>
    public UserSnapshot? TargetUser { get; init; }
}

/// <summary>
/// An invite was deleted (the Gateway turns it into <c>INVITE_DELETE</c>): by <c>DELETE /invites/{code}</c> or the seed, with its channel, just
/// before the <see cref="ChannelDeleted"/> (hypothesis, UR-088), or by its last use, just before the <see cref="MemberAdded"/> (hypothesis,
/// UR-230). An invite that expires is forgotten without a fact (hypothesis, UR-088).
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="Invite">The invite as it was.</param>
internal sealed record InviteDeleted(long Number, InviteSnapshot Invite) : StateChange(Number);

/// <summary>A request to create an invite for a guild channel.</summary>
/// <param name="ChannelId">The channel.</param>
/// <param name="InviterId">The user who creates the invite (the bot, from REST; any user, from the seed).</param>
/// <param name="MaxAge">The lifetime in seconds (0 for never).</param>
/// <param name="MaxUses">The most uses (0 for unlimited).</param>
/// <param name="Temporary">Whether the invite grants temporary membership.</param>
/// <param name="Unique">Whether to create a new invite rather than reuse a similar one.</param>
/// <param name="TargetType">The type of target (1 or 2), or <see langword="null"/> for none.</param>
/// <param name="TargetUserId">The user whose stream the invite shows (target type 1).</param>
/// <param name="TargetApplicationId">The embedded application the invite opens (target type 2).</param>
/// <param name="RoleIds">The roles given to a member who joins through the invite; judged against the permissions of the bot.</param>
/// <param name="Uses">The uses the invite starts with; seed only.</param>
/// <param name="CreatedAt">When the invite was created, or <see langword="null"/> for the clock's instant; seed only.</param>
internal sealed record CreateInviteInput(
    ulong ChannelId,
    ulong InviterId,
    int MaxAge = FakeDiscordState.DefaultInviteMaxAge,
    int MaxUses = 0,
    bool Temporary = false,
    bool Unique = false,
    int? TargetType = null,
    ulong? TargetUserId = null,
    ulong? TargetApplicationId = null,
    ImmutableArray<ulong> RoleIds = default,
    int Uses = 0,
    DateTimeOffset? CreatedAt = null
);
