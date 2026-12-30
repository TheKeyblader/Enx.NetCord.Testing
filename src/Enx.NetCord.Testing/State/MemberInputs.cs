namespace Enx.NetCord.Testing.State;

// A partial member update (PATCH /guilds/{guild_id}/members/{user_id} and /@me): null or an unset Change means "unchanged".
// Nick, Avatar, Banner and CommunicationDisabledUntil are three-state: a set Change with a null value clears the field (an empty
// nickname clears it too). RoleIds is the complete new list when given (the implicit @everyone role is ignored). Mute and Deaf are
// kept on the membership; no caller may send them for a member who is not in voice. ChannelId moves the member's voice state to
// another voice or stage channel, or ends it when set to null: unset means "stay".
// TimeoutDuration is the seed's way to set a timeout: the state turns it into CommunicationDisabledUntil, counted from the instant
// of the mutation, and it then replaces that field. No route validator fills it.
// CurrentMember marks PATCH …/members/@me: it keeps the access profile of a sub-resource (403 50001 without the bot), where
// PATCH …/members/{user_id} answers 404 10004 (observed, UR-019; the /@me route was not).
internal sealed record UpdateMemberInput(
    ulong GuildId,
    ulong UserId,
    Change<string> Nick = default,
    IReadOnlyList<ulong>? RoleIds = null,
    bool? Mute = null,
    bool? Deaf = null,
    Change<DateTimeOffset?> CommunicationDisabledUntil = default,
    int? Flags = null,
    Change<string> Avatar = default,
    Change<string> Banner = default,
    TimeSpan? TimeoutDuration = null,
    Change<ulong?> ChannelId = default,
    bool CurrentMember = false
);

// What a new membership starts with (CreateUserAndMember, AddMember): no role but @everyone, no nickname, no timeout and the
// clock's instant unless said otherwise. TimedOutFor is counted from the instant of the mutation. InviteCode is the live invite of
// the guild the member joins through: it is used once more, and the membership does not keep it.
internal sealed record MemberFixture(
    IReadOnlyList<ulong>? RoleIds = null,
    string? Nick = null,
    TimeSpan? TimedOutFor = null,
    DateTimeOffset? JoinedAt = null,
    string? InviteCode = null
);
