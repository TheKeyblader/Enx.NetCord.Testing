namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded guild member; <see langword="null"/> (or empty) means none.</summary>
/// <remarks>
/// The member is born with these settings: the Gateway sends them in <c>GUILD_MEMBER_ADD</c> (<c>GUILD_CREATE</c> for the bot),
/// and no <c>GUILD_MEMBER_UPDATE</c> follows. The values are read and copied when <c>SeededGuild.Member</c> is called. To change a member that already exists, use
/// <see cref="SeededGuild.SetMemberRoles"/>, <see cref="SeededGuild.SetMemberNickname"/> or <see cref="SeededGuild.SetMemberTimeout"/>.
/// </remarks>
public sealed class SeededMemberOptions
{
    /// <summary>Gets the roles of the member, other than <c>@everyone</c>, which every member has.</summary>
    /// <remarks>
    /// Each one is a role of the guild; duplicates count once. The ID of the guild (<c>@everyone</c>) is refused with an
    /// <see cref="ArgumentException"/>, and the managed role of the bot (<see cref="SeededGuild.BotRoleId"/>) with an
    /// <see cref="InvalidOperationException"/>. The sequence is read once.
    /// </remarks>
    public IEnumerable<ulong>? RoleIds { get; init; }

    /// <summary>Gets the guild nickname, at most 32 characters; <see langword="null"/> or empty for none.</summary>
    public string? Nickname { get; init; }

    /// <summary>Gets how long the member is timed out, counted from the fake's clock at creation: more than zero and at most 28 days.</summary>
    /// <remarks>
    /// Nothing expires: once the instant is passed it is still returned, and means "no longer timed out", as with Discord. A member
    /// who has the <c>ADMINISTRATOR</c> permission cannot be timed out.
    /// </remarks>
    public TimeSpan? TimedOutFor { get; init; }

    /// <summary>Gets the instant the member joined; <see langword="null"/> for the fake's clock.</summary>
    /// <remarks>Not compared to the clock nor to the user's ID. Stored and returned as the same instant in UTC.</remarks>
    public DateTimeOffset? JoinedAt { get; init; }

    /// <summary>Gets the code of the live invite of the guild the member joins through; <see langword="null"/> for none.</summary>
    /// <remarks>
    /// The invite (see <see cref="SeededTextChannel.Invite"/>) is used once more, and the use that reaches its maximum deletes it: the
    /// Gateway then sends <c>INVITE_DELETE</c> before <c>GUILD_MEMBER_ADD</c>. The membership does not keep the code: neither
    /// <c>GUILD_MEMBER_ADD</c> nor the member search says which invite it was, so a bot tells it, as with Discord, from the uses of the
    /// invites. The bot itself does not join this way. The member also gets the roles of the invite (<c>role_ids</c> of
    /// <c>POST /channels/{channel_id}/invites</c>), in addition to <see cref="RoleIds"/> and already in <c>GUILD_MEMBER_ADD</c>; a role
    /// deleted since the invite was created is skipped. An invite that gives an <c>ADMINISTRATOR</c> role refuses
    /// <see cref="TimedOutFor"/>.
    /// </remarks>
    public string? InviteCode { get; init; }
}
