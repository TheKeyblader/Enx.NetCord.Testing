using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

/// <summary>A guild as <c>GET /users/@me/guilds</c> reports it for the bot: the guild and what the bot is in it.</summary>
/// <param name="Guild">The guild.</param>
/// <param name="Owner">Whether the bot owns the guild: the stored owner of the guild is the bot (<c>false</c> for a default seeded guild).</param>
/// <param name="Permissions">The computed permissions of the bot in the guild (ADR 0019, § 1): every one for the owner or an administrator.</param>
/// <param name="MemberCount">The number of members of the guild: every member, the bot and the owner included.</param>
/// <param name="PresenceCount">The number of members who are not offline, the bot never counted.</param>
internal sealed record CurrentUserGuild(GuildSnapshot Guild, bool Owner, ulong Permissions, int MemberCount, int PresenceCount);

internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Lists the guilds the bot is a member of (<c>GET /users/@me/guilds</c>). Guilds are ordered by ID: ascending, the first
    /// <paramref name="limit"/> above <paramref name="after"/> (and under <paramref name="before"/> when both are given); with
    /// <paramref name="before"/> alone, the <paramref name="limit"/> closest below it, **descending**, which is the order NetCord's
    /// paginator needs to walk backwards (it takes the last item of a page as the next cursor, so an ascending page would yield
    /// duplicates or miss guilds). The descending order is chosen for NetCord and is not documented by Discord, which might return
    /// ascending pages of the guilds closest below the cursor; that would make NetCord's <c>PaginationDirection.Before</c> faulty and this
    /// fake would hide it (hypothesis, docs/parity/rest.md).
    /// </summary>
    /// <param name="caller">The caller; the answer is the bot's whoever asks, the parameter keeps every guild lookup behind <see cref="GuildAccess"/>.</param>
    /// <param name="before">The ID the guilds must be under, or <see langword="null"/>.</param>
    /// <param name="after">The ID the guilds must be above, or <see langword="null"/>.</param>
    /// <param name="limit">The page size.</param>
    /// <returns>The page.</returns>
    internal ImmutableArray<CurrentUserGuild> ListCurrentUserGuilds(StateCaller caller, ulong? before, ulong? after, int limit)
    {
        lock (_gate)
        {
            if (_botId is not { } botId)
            {
                return [];
            }

            var visible = _guilds
                .Keys.Where(id => (after is not { } floor || id > floor) && (before is not { } ceiling || id < ceiling))
                .Order()
                .Select(id => _access.ResolveGuild(caller, id, GuildAccessProfile.Hidden))
                .Where(access => access.IsSuccess && _members.ContainsKey((access.Value.Id, botId)))
                .Select(access => access.Value);

            var page = before is not null && after is null ? visible.Reverse().Take(limit) : visible.Take(limit);
            return [.. page.Select(guild => CurrentUserGuildOf(guild, botId))];
        }
    }

    private CurrentUserGuild CurrentUserGuildOf(GuildEntity guild, ulong botId) =>
        new(
            SnapshotOf(guild),
            guild.OwnerId == botId,
            GuildPermissionsUnderLock(guild, _members[(guild.Id, botId)]),
            guild.MemberUserIds.Count,
            PresenceCountUnderLock(guild)
        );

    /// <summary>
    /// Makes the bot leave a guild (<c>DELETE /users/@me/guilds/{guild_id}</c>): its membership goes in one commit, which publishes one
    /// <see cref="MemberRemoved"/> for the bot's own user (the Gateway turns it into <c>GUILD_DELETE</c> for the bot and no longer
    /// dispatches the guild's other facts, ADR 0004 amendment 04B § 3). The guild, its channels, roles and the other members stay in the
    /// state, and <c>guild.Member(botId)</c> in the seed enters again. Profile <see cref="GuildAccessProfile.Hidden"/>, with the bot not
    /// being a member the same as the guild not existing (<see cref="StateFailureKind.UnknownGuild"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>Success, <see cref="StateFailureKind.UnknownGuild"/>, or <see cref="StateFailureKind.CannotLeaveOwnedGuild"/> when the guild stores the bot as its owner.</returns>
    internal StateResult<bool> LeaveGuild(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            // A fixture caller is not stopped by the access check, but the bot still has to be in the guild to leave it.
            if (_botId is not { } botId || !_members.TryGetValue((guildId, botId), out var member))
            {
                return new StateFailure(StateFailureKind.UnknownGuild, guildId);
            }

            if (guild.OwnerId == botId)
            {
                return new StateFailure(StateFailureKind.CannotLeaveOwnedGuild, guildId);
            }

            EndVoiceStateUnderLock(guildId, botId);
            var snapshot = member.ToSnapshot();
            var user = _users[botId].ToSnapshot();
            _members.Remove((guildId, botId));
            guild.MemberUserIds.Remove(botId);
            RemoveFromThreadsUnderLock(guild, botId);
            guild.ApplicationAuthorized = false; // the installation ends with the bot's membership (amendment 04L, § 1)
            RemoveBotRoleUnderLock(guild);

            Publish(new MemberRemoved(NextChangeNumber(), snapshot, user));
            return true;
        }
    }

    /// <summary>
    /// Sets whether a user accepts direct messages from the bot (<c>Seed.SetAcceptsDirectMessages</c>, ADR 0004 amendment 04S); only the
    /// seed calls it. It commits no fact, whether the value changes or not, and reads neither the clock nor the ID generator;
    /// <see cref="CreateMessage"/> judges the value of the moment.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="accepts">Whether the bot can send direct messages to the user.</param>
    /// <returns>Success, or <see cref="StateFailureKind.UnknownUser"/>.</returns>
    internal StateResult<bool> SetAcceptsDirectMessages(ulong userId, bool accepts)
    {
        lock (_gate)
        {
            if (!_users.TryGetValue(userId, out var user))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            user.RefusesBotDirectMessages = !accepts;
            return true;
        }
    }

    /// <summary>
    /// Applies a partial profile update to a user. A change is committed (and <see cref="UserUpdated"/> published) only
    /// when at least one value actually differs, so a repeated or empty update is observable as such.
    /// </summary>
    /// <param name="input">The update.</param>
    /// <returns>The user after the update, or <see cref="StateFailureKind.UnknownUser"/>.</returns>
    internal StateResult<UserSnapshot> UpdateUser(UpdateUserInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            if (!_users.TryGetValue(input.UserId, out var user))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.UserId);
            }

            var changed = false;
            if (input.Username is { } username && !string.Equals(user.Username, username, StringComparison.Ordinal))
            {
                user.Username = username;
                changed = true;
            }

            if (input.ChangeAvatar && !string.Equals(user.AvatarHash, input.AvatarHash, StringComparison.Ordinal))
            {
                user.AvatarHash = input.AvatarHash;
                changed = true;
            }

            if (input.ChangeBanner && !string.Equals(user.BannerHash, input.BannerHash, StringComparison.Ordinal))
            {
                user.BannerHash = input.BannerHash;
                changed = true;
            }

            var snapshot = user.ToSnapshot();
            if (changed)
            {
                Publish(new UserUpdated(NextChangeNumber(), snapshot));
            }

            return snapshot;
        }
    }
}
