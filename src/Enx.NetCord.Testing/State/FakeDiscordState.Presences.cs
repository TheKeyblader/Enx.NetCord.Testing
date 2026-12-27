using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// Presences (M3-07C, amendment 04O of ADR 0004): only the seed sets them. A presence belongs to the user, not to a membership: it does not change
// when the user joins or leaves a guild. The presence of the bot is not modeled.
internal sealed partial class FakeDiscordState
{
    /// <summary>The presence of each user who is not offline.</summary>
    private readonly Dictionary<ulong, PresenceValue> _presences = [];

    /// <summary>
    /// Replaces the whole presence of a user. A presence equal to the current one, the creation instants of the activities apart, changes
    /// nothing. An activity that was already there keeps its creation instant; a new one gets the instant of this mutation. A
    /// <see cref="PresenceUpdated"/> is published for each guild the user is a member of, by ascending guild ID, in this commit; a user of no
    /// guild gets the presence and no fact. The state does not protect the bot: the seed refuses it.
    /// </summary>
    /// <param name="caller">The caller; a presence is not an access-controlled resource, the parameter keeps every operation alike.</param>
    /// <param name="input">The request.</param>
    /// <returns>Whether the presence changed, or <see cref="StateFailureKind.UnknownUser"/>.</returns>
    internal StateResult<bool> SetPresence(StateCaller caller, SetPresenceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            if (!_users.ContainsKey(input.UserId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.UserId);
            }

            var previous = _presences.GetValueOrDefault(input.UserId);
            if (input.Presence is not { } asked)
            {
                if (!_presences.Remove(input.UserId))
                {
                    return false;
                }
            }
            else
            {
                if (previous is not null && IsSamePresence(previous, asked))
                {
                    return false;
                }

                var now = ReadClock();
                _presences[input.UserId] = asked with
                {
                    Activities = EquatableArray<ActivityValue>.From(
                        asked.Activities.Select(activity =>
                            activity with
                            {
                                CreatedAt = previous?.Activities.FirstOrDefault(kept => IsSameActivity(kept, activity))?.CreatedAt ?? now,
                            }
                        )
                    ),
                };
            }

            var presence = new PresenceSnapshot(input.UserId, _presences.GetValueOrDefault(input.UserId));
            foreach (var guildId in _guilds.Keys.Where(id => _members.ContainsKey((id, input.UserId))).Order().ToList())
            {
                Publish(new PresenceUpdated(NextChangeNumber(), guildId, presence));
            }

            return true;
        }
    }

    private static bool IsSamePresence(PresenceValue left, PresenceValue right) =>
        left.Status == right.Status
        && left.Platforms == right.Platforms
        && left.Activities.Count == right.Activities.Count
        && left.Activities.Zip(right.Activities).All(pair => IsSameActivity(pair.First, pair.Second));

    private static bool IsSameActivity(ActivityValue left, ActivityValue right) => left with { CreatedAt = right.CreatedAt } == right;

    /// <summary>The presences of the users who are not offline among <paramref name="userIds"/>, in their order. Call only under the lock.</summary>
    private ImmutableArray<PresenceSnapshot> PresencesUnderLock(IEnumerable<ulong> userIds) =>
        [.. userIds.Where(_presences.ContainsKey).Select(userId => new PresenceSnapshot(userId, _presences[userId]))];

    /// <summary>The presences of the members of a guild who are not offline, by ascending user ID. Call only under the lock.</summary>
    private ImmutableArray<PresenceSnapshot> PresencesOfUnderLock(ulong guildId) =>
        PresencesUnderLock(_guilds[guildId].MemberUserIds.Order());

    /// <summary>
    /// The number of members of a guild who are not offline (<c>approximate_presence_count</c>), the bot never counted since its presence is
    /// not modeled. Call only under the lock.
    /// </summary>
    private int PresenceCountUnderLock(GuildEntity guild) =>
        guild.MemberUserIds.Count(userId => userId != _botId && _presences.ContainsKey(userId));
}
