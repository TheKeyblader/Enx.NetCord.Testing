using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// POST /guilds/{guild_id}/members-search (M1-REST-07B): a route NetCord calls (SearchGuildUsersAsync) that Discord does not document.
// Everything below is what NetCord sends and reads, completed by hypotheses listed in docs/parity/rest.md.

/// <summary>
/// The side of a <see cref="MemberSearchCursor"/> a page is taken from, in the words of the API (NetCord reverses them: its
/// <c>Before</c> sends <c>after</c>). Members are ordered by descending <c>(guild_joined_at, user_id)</c>: <see cref="After"/> goes
/// to the members who joined earlier, <see cref="Before"/> to those who joined later (hypothesis, see the parity row).
/// </summary>
internal enum MemberSearchDirection
{
    /// <summary>The members that follow the cursor in the descending order: the keys below it.</summary>
    After,

    /// <summary>The members that precede the cursor in the descending order: the keys above it.</summary>
    Before,
}

/// <summary>A position in the search order: when the member joined (Unix milliseconds) and their user ID.</summary>
/// <param name="JoinedAtMilliseconds">The <c>guild_joined_at</c> of the cursor, in Unix milliseconds.</param>
/// <param name="UserId">The <c>user_id</c> of the cursor.</param>
internal readonly record struct MemberSearchCursor(long JoinedAtMilliseconds, ulong UserId);

/// <summary>
/// The conditions of one side of a search (<c>and_query</c> or <c>or_query</c>). Every non-null property is one condition: a member
/// satisfies the <c>and_query</c> when it meets all of them, the <c>or_query</c> when it meets at least one; no condition means no
/// constraint.
/// </summary>
internal sealed record MemberSearchTerms
{
    /// <summary>Gets terms that constrain nothing.</summary>
    internal static MemberSearchTerms None { get; } = new();

    /// <summary>Gets the user IDs the member must be one of (<c>user_id.or_query</c>).</summary>
    internal IReadOnlyList<ulong>? UserIds { get; init; }

    /// <summary>
    /// Gets the names a member's username, display name (<c>global_name</c>) or nickname must start with, ignoring case
    /// (<c>usernames.or_query</c>; the display name is a hypothesis, UR-028).
    /// </summary>
    internal IReadOnlyList<string>? Usernames { get; init; }

    /// <summary>Gets the roles of which the member must have at least one (<c>role_ids.or_query</c>).</summary>
    internal IReadOnlyList<ulong>? AnyRoleIds { get; init; }

    /// <summary>Gets the roles the member must all have (<c>role_ids.and_query</c>).</summary>
    internal IReadOnlyList<ulong>? AllRoleIds { get; init; }

    /// <summary>Gets the earliest <c>joined_at</c>, in Unix milliseconds, inclusive (<c>guild_joined_at.range.gte</c>).</summary>
    internal long? JoinedAtFrom { get; init; }

    /// <summary>Gets the latest <c>joined_at</c>, in Unix milliseconds, inclusive (<c>guild_joined_at.range.lte</c>).</summary>
    internal long? JoinedAtTo { get; init; }

    /// <summary>Gets the earliest end of the timeout, in Unix milliseconds, inclusive (<c>safety_signals.communication_disabled_until.range.gte</c>).</summary>
    internal long? TimedOutUntilFrom { get; init; }

    /// <summary>Gets the earliest end of unusual DM activity (<c>safety_signals.unusual_dm_activity_until</c>); the fake never flags any.</summary>
    internal long? UnusualDmActivityUntilFrom { get; init; }

    /// <summary>Gets the wanted value of <c>safety_signals.unusual_account_activity</c>; the fake never flags any account.</summary>
    internal bool? UnusualAccountActivity { get; init; }

    /// <summary>Gets the wanted value of <c>safety_signals.automod_quarantined_username</c>; the fake never quarantines a username.</summary>
    internal bool? AutoModerationQuarantinedUsername { get; init; }

    /// <summary>Evaluates each condition for one member, in a fixed order.</summary>
    /// <param name="member">The membership.</param>
    /// <param name="user">The user.</param>
    /// <returns>One result per condition that is set.</returns>
    internal IEnumerable<bool> Evaluate(MemberSnapshot member, UserSnapshot user)
    {
        if (UserIds is not null)
        {
            yield return UserIds.Contains(user.Id);
        }

        if (Usernames is not null)
        {
            yield return Usernames.Any(name =>
                user.Username.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                || user.GlobalName?.StartsWith(name, StringComparison.OrdinalIgnoreCase) == true
                || member.Nick?.StartsWith(name, StringComparison.OrdinalIgnoreCase) == true
            );
        }

        if (AnyRoleIds is not null)
        {
            yield return AnyRoleIds.Any(member.RoleIds.Contains);
        }

        if (AllRoleIds is not null)
        {
            yield return AllRoleIds.All(member.RoleIds.Contains);
        }

        if (JoinedAtFrom is not null || JoinedAtTo is not null)
        {
            // One condition, whatever the number of bounds: a range with both is "between", not "either".
            var joinedAt = member.JoinedAt.ToUnixTimeMilliseconds();
            yield return (JoinedAtFrom is not { } from || joinedAt >= from) && (JoinedAtTo is not { } to || joinedAt <= to);
        }

        if (TimedOutUntilFrom is { } timeout)
        {
            yield return member.CommunicationDisabledUntil is { } until && until.ToUnixTimeMilliseconds() >= timeout;
        }

        if (UnusualDmActivityUntilFrom is not null)
        {
            yield return false;
        }

        if (UnusualAccountActivity is { } unusual)
        {
            yield return !unusual;
        }

        if (AutoModerationQuarantinedUsername is { } quarantined)
        {
            yield return !quarantined;
        }
    }
}

/// <summary>A search of the members of a guild.</summary>
/// <param name="GuildId">The guild ID.</param>
/// <param name="And">The conditions all of which a member must meet.</param>
/// <param name="Or">The conditions of which a member must meet at least one.</param>
/// <param name="Limit">The page size.</param>
/// <param name="Cursor">The position the page starts from, or <see langword="null"/> for the first page.</param>
/// <param name="Direction">Which side of <paramref name="Cursor"/> the page is on.</param>
internal sealed record SearchMembersInput(
    ulong GuildId,
    MemberSearchTerms And,
    MemberSearchTerms Or,
    int Limit,
    MemberSearchCursor? Cursor = null,
    MemberSearchDirection Direction = MemberSearchDirection.After
);

/// <summary>A page of a member search.</summary>
/// <param name="Members">The members of the page, by descending <c>(joined_at, user_id)</c>.</param>
/// <param name="TotalCount">The number of members that match, whatever the page.</param>
internal sealed record MemberSearchPage(ImmutableArray<MemberDetails> Members, int TotalCount);
