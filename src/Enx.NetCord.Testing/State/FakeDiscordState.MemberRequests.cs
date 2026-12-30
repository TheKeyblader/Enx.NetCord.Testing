using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The members a Gateway session asks for (opcode 8, M3-07): by ID, or by prefix (an empty one asks for all of them). Each answer is complete,
// members and presences read under one lock (M3-07C): a SetPresence cannot slip between the two.
internal sealed partial class FakeDiscordState
{
    /// <summary>Finds members of a guild by ID, with their presences, in one read.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userIds">The user IDs; a duplicate counts once.</param>
    /// <returns>The members by ascending user ID, their presences and the IDs that are not members, or the refusal of the guild.</returns>
    internal StateResult<MembersById> FindGuildMembers(StateCaller caller, ulong guildId, IReadOnlyList<ulong> userIds)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var isMember = userIds.Distinct().ToLookup(userId => _members.ContainsKey((guild.Id, userId)));
            return MembersWithPresencesUnderLock(
                [.. isMember[true].Order().Select(userId => DetailsOf(guild.Id, userId))],
                [.. isMember[false]]
            );
        }
    }

    /// <summary>
    /// Searches the members of a guild by prefix, as <see cref="SearchGuildMembers"/> does, and reads their presences in the same lock.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="query">The prefix of the username or nickname; empty for every member.</param>
    /// <param name="limit">The maximum number of members.</param>
    /// <returns>The members by ascending user ID and their presences, with no ID not found, or the refusal of the guild.</returns>
    internal StateResult<MembersById> RequestGuildMembers(StateCaller caller, ulong guildId, string query, int limit)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            return access.TryGetValue(out var guild)
                ? MembersWithPresencesUnderLock(SearchMembersUnderLock(guild, query, limit), [])
                : access.Failure;
        }
    }

    private MembersById MembersWithPresencesUnderLock(ImmutableArray<MemberDetails> found, ImmutableArray<ulong> notFound) =>
        new(found, notFound) { Presences = PresencesUnderLock(found.Select(details => details.User.Id)) };
}

/// <summary>The answer to a request for members.</summary>
/// <param name="Found">The members, by ascending user ID.</param>
/// <param name="NotFound">The IDs that are not members of the guild, in the order of the request; empty for a search.</param>
internal sealed record MembersById(ImmutableArray<MemberDetails> Found, ImmutableArray<ulong> NotFound)
{
    /// <summary>Gets the presences of the members of <see cref="Found"/> who are not offline, by ascending user ID.</summary>
    internal ImmutableArray<PresenceSnapshot> Presences { get; init; } = [];
}
