using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The members a Gateway session asks for by ID (opcode 8, M3-07). By prefix, or all of them, is SearchGuildMembers (FakeDiscordState.Members.cs).
internal sealed partial class FakeDiscordState
{
    /// <summary>Finds members of a guild by ID, in one read.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userIds">The user IDs; a duplicate counts once.</param>
    /// <returns>The members by ascending user ID and the IDs that are not members, or the refusal of the guild.</returns>
    internal StateResult<MembersById> FindGuildMembers(StateCaller caller, ulong guildId, IReadOnlyList<ulong> userIds)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        lock (_gate)
        {
            var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var isMember = userIds.Distinct().ToLookup(userId => _members.ContainsKey((guild.Id, userId)));
            return new MembersById([.. isMember[true].Order().Select(userId => DetailsOf(guild.Id, userId))], [.. isMember[false]]);
        }
    }
}

/// <summary>The answer to a read of members by ID.</summary>
/// <param name="Found">The members, by ascending user ID.</param>
/// <param name="NotFound">The IDs that are not members of the guild, in the order of the request.</param>
internal sealed record MembersById(ImmutableArray<MemberDetails> Found, ImmutableArray<ulong> NotFound);
