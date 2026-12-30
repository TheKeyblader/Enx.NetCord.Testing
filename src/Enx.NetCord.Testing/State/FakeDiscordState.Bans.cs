using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The guild ban routes of M1-REST-09: list, read, ban, unban, bulk ban. A ban is keyed by guild and user, outlives the membership, and
// is checked by AddMember (FakeDiscordState.cs) and CheckGuildMemberAdd (FakeDiscordState.Members.cs). The Bot caller needs the
// permissions of the route and, to ban a member, a highest role above theirs (ADR 0019, § 4).
internal sealed partial class FakeDiscordState
{
    /// <summary>The most users a single bulk ban may name (the spec's <c>maxItems</c>).</summary>
    internal const int MaxBulkBanUsers = 200;

    /// <summary>The furthest back a ban may delete messages, in seconds (7 days).</summary>
    internal const int MaxBanDeleteMessageSeconds = 604800;

    private readonly Dictionary<(ulong GuildId, ulong UserId), BanEntity> _bans = [];

    /// <summary>
    /// Lists the bans of a guild by ascending user ID (<c>GET /guilds/{guild_id}/bans</c>). With <paramref name="before"/> the page is the
    /// <paramref name="limit"/> bans closest below that user, still in ascending order, and <paramref name="after"/> is ignored (the docs:
    /// "If both <c>before</c> and <c>after</c> are provided, only <c>before</c> is respected"). The <see cref="StateCaller.Bot"/> caller
    /// needs <c>BAN_MEMBERS</c> or <c>VIEW_AUDIT_LOG</c>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="before">Only bans of users below this ID, or <see langword="null"/>.</param>
    /// <param name="after">Only bans of users above this ID, or <see langword="null"/>.</param>
    /// <returns>
    /// The page, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or
    /// <see cref="StateFailureKind.MissingPermissions"/>.
    /// </returns>
    internal StateResult<ImmutableArray<BanDetails>> ListGuildBans(
        StateCaller caller,
        ulong guildId,
        int limit,
        ulong? before,
        ulong? after
    )
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ReadBans) is { } refusal)
            {
                return refusal;
            }

            var bans = _bans.Values.Where(ban => ban.GuildId == guild.Id);
            IEnumerable<BanEntity> page = before is { } upper
                ? bans.Where(ban => ban.UserId < upper).OrderByDescending(ban => ban.UserId).Take(limit).OrderBy(ban => ban.UserId)
                : bans.Where(ban => after is not { } lower || ban.UserId > lower).OrderBy(ban => ban.UserId).Take(limit);
            return page.Select(DetailsOf).ToImmutableArray();
        }
    }

    /// <summary>
    /// Reads the ban of one user (<c>GET /guilds/{guild_id}/bans/{user_id}</c>). The <see cref="StateCaller.Bot"/> caller needs
    /// <c>BAN_MEMBERS</c> or <c>VIEW_AUDIT_LOG</c>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <returns>
    /// The ban, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/> or <see cref="StateFailureKind.UnknownBan"/>.
    /// </returns>
    internal StateResult<BanDetails> GetGuildBan(StateCaller caller, ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ReadBans) is { } refusal)
            {
                return refusal;
            }

            return _bans.TryGetValue((guild.Id, userId), out var ban)
                ? DetailsOf(ban)
                : new StateFailure(StateFailureKind.UnknownBan, userId);
        }
    }

    /// <summary>Looks a ban up without any access control: for tests, seed and inspection, never for a handler of <c>Rest/</c>.</summary>
    internal BanSnapshot? FindBan(ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            return _bans.TryGetValue((guildId, userId), out var ban) ? ban.ToSnapshot() : null;
        }
    }

    /// <summary>
    /// Bans a user (<c>PUT /guilds/{guild_id}/bans/{user_id}</c>), who need not be a member. Refusals, in order: the guild, <c>BAN_MEMBERS</c>
    /// for the <see cref="StateCaller.Bot"/> caller, an unknown user (<see cref="StateFailureKind.UnknownUser"/>), then
    /// <see cref="StateFailureKind.MissingPermissions"/>: for the <see cref="StateCaller.Bot"/> caller a member whose highest role is not
    /// below its own, and for every caller the guild owner and the bot user (<see cref="CannotBeBanned"/>). In one commit the membership is
    /// removed (<see cref="MemberRemoved"/>), the ban is recorded (<see cref="BanAdded"/>)
    /// and the messages the user sent in the guild during the last <see cref="BanUserInput.DeleteMessageSeconds"/> of the fake's clock are
    /// deleted, channel by channel in ID order: a <see cref="MessageDeleted"/> for a channel with one such message, a
    /// <see cref="MessagesBulkDeleted"/> for a channel with several. Banning a banned user is accepted: the reason is replaced and the
    /// messages are deleted again; no <see cref="BanAdded"/> is published, but a <see cref="BanUpdated"/> is when the reason changed or a
    /// message was deleted (and nothing at all otherwise). The clock is read once.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The ban.</param>
    /// <returns><see langword="true"/> when the user was not banned before, or the refusal.</returns>
    internal StateResult<bool> BanGuildUser(StateCaller caller, BanUserInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.BanMember) is { } refusal)
            {
                return refusal;
            }

            if (!_users.ContainsKey(input.UserId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.UserId);
            }

            // A user who is not a member has no rank: only the permission is needed to ban them.
            if (
                _members.TryGetValue((guild.Id, input.UserId), out var target)
                && CheckMemberBelowBotUnderLock(caller, guild, target) is { } hierarchy
            )
            {
                return hierarchy;
            }

            if (CannotBeBanned(guild, input.UserId))
            {
                return new StateFailure(StateFailureKind.MissingPermissions, input.UserId);
            }

            var now = ReadClock();

            // Banning a banned user writes no entry; neither the removal nor the purge of a ban has one of its own.
            var entry = _bans.ContainsKey((guild.Id, input.UserId))
                ? null
                : PrepareAuditUnderLock(guild, AuditLogAction.MemberBanAdd, input.UserId, now);
            var isNew = ApplyBan(guild, input.UserId, input.Reason, input.DeleteMessageSeconds, now);
            RecordAuditUnderLock(entry);
            return isNew;
        }
    }

    /// <summary>
    /// Lifts a ban (<c>DELETE /guilds/{guild_id}/bans/{user_id}</c>): the guild, <c>BAN_MEMBERS</c> for the <see cref="StateCaller.Bot"/>
    /// caller, then the ban. The user does not become a member again.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <returns>
    /// Success, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/> or <see cref="StateFailureKind.UnknownBan"/>.
    /// </returns>
    internal StateResult<bool> UnbanGuildUser(StateCaller caller, ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.BanMember) is { } refusal)
            {
                return refusal;
            }

            if (!_bans.TryGetValue((guild.Id, userId), out var ban))
            {
                return new StateFailure(StateFailureKind.UnknownBan, userId);
            }

            var entry = PrepareAuditUnderLock(guild, AuditLogAction.MemberBanRemove, userId, instant: null);
            _bans.Remove((guild.Id, userId));
            Publish(new BanRemoved(NextChangeNumber(), ban.ToSnapshot(), _users[userId].ToSnapshot()));
            RecordAuditUnderLock(entry);
            return true;
        }
    }

    /// <summary>
    /// Bans several users (<c>POST /guilds/{guild_id}/bulk-ban</c>) in one commit. The <see cref="StateCaller.Bot"/> caller needs
    /// <c>BAN_MEMBERS</c> and <c>MANAGE_GUILD</c>. A user who does not exist, is out of its reach (a member whose highest role is not below
    /// its own), is the owner or the bot user (<see cref="CannotBeBanned"/>) or is already banned is a failed user: nothing is done for them
    /// and the reason of an existing ban is kept. When no user could
    /// be banned (an empty list included) the whole call is <see cref="StateFailureKind.BanFailed"/> and nothing is written. The facts of
    /// each user who is banned are those of a first ban by <see cref="BanGuildUser"/> (<see cref="MemberRemoved"/>, <see cref="BanAdded"/>,
    /// the purge), user after user in request order. A user who was already banned is a failed user ("were already banned" in Discord's
    /// documentation), so a bulk ban never publishes <see cref="BanUpdated"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The bulk ban.</param>
    /// <returns>The banned and failed users, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or <see cref="StateFailureKind.BanFailed"/>.</returns>
    internal StateResult<BulkBanResult> BulkBanGuildUsers(StateCaller caller, BulkBanInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requested = input.UserIds.ToArray(); // copy: the caller's list may change under us

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.BulkBan) is { } refusal)
            {
                return refusal;
            }

            var eligible = new List<ulong>();
            var failed = ImmutableArray.CreateBuilder<ulong>();
            foreach (var userId in requested)
            {
                if (
                    _users.ContainsKey(userId)
                    && !CannotBeBanned(guild, userId)
                    && !(
                        _members.TryGetValue((guild.Id, userId), out var target)
                        && CheckMemberBelowBotUnderLock(caller, guild, target) is not null
                    )
                    && !_bans.ContainsKey((guild.Id, userId))
                    && !eligible.Contains(userId)
                )
                {
                    eligible.Add(userId);
                }
                else
                {
                    failed.Add(userId);
                }
            }

            if (eligible.Count == 0)
            {
                return new StateFailure(StateFailureKind.BanFailed, guild.Id);
            }

            var now = ReadClock(); // one reading for the whole mutation (ADR 0003)

            // Every entry is prepared before the first ban, and they follow all the bans: one entry for each banned user, in request order.
            var entries = eligible.ConvertAll(userId => PrepareAuditUnderLock(guild, AuditLogAction.MemberBanAdd, userId, now));
            foreach (var userId in eligible)
            {
                ApplyBan(guild, userId, input.Reason, input.DeleteMessageSeconds, now);
            }

            entries.ForEach(RecordAuditUnderLock);

            return new BulkBanResult([.. eligible], failed.ToImmutable());
        }
    }

    /// <summary>
    /// The users no caller bans: the guild owner, who stays a member (ADR 0004, amendment 04D), and the bot user, whose ban is not modeled
    /// (it would leave its managed role and the installation behind). Call only under the lock.
    /// </summary>
    private bool CannotBeBanned(GuildEntity guild, ulong userId) => userId == guild.OwnerId || userId == _botId;

    /// <summary>
    /// Records the ban, removes the membership and deletes the recent messages of the user in the guild, publishing the facts in that
    /// order. Call only under the lock, for an existing user. Returns whether the user was not banned before.
    /// </summary>
    private bool ApplyBan(GuildEntity guild, ulong userId, string? reason, int deleteMessageSeconds, DateTimeOffset now)
    {
        var user = _users[userId].ToSnapshot();
        var key = (guild.Id, userId);

        // What the ban purges is decided before anything is written, so a re-ban that purges nothing and changes nothing publishes nothing.
        var purge = deleteMessageSeconds > 0 ? FindRecentMessagesOf(guild, userId, now - TimeSpan.FromSeconds(deleteMessageSeconds)) : [];

        var isNew = !_bans.TryGetValue(key, out var ban);
        var reasonChanged = false;
        if (ban is null)
        {
            ban = new BanEntity(guild.Id, userId, reason, NextOrdinal());
            _bans.Add(key, ban);
        }
        else if (!string.Equals(ban.Reason, reason, StringComparison.Ordinal))
        {
            ban.Reason = reason;
            reasonChanged = true;
        }

        EndVoiceStateUnderLock(guild.Id, userId);
        if (_members.Remove(key, out var member))
        {
            guild.MemberUserIds.Remove(userId);
            RemoveFromThreadsUnderLock(guild, userId);
            Publish(new MemberRemoved(NextChangeNumber(), member.ToSnapshot(), user));
        }

        if (isNew)
        {
            Publish(new BanAdded(NextChangeNumber(), ban.ToSnapshot(), user));
        }
        else if (reasonChanged || purge.Count > 0)
        {
            Publish(new BanUpdated(NextChangeNumber(), ban.ToSnapshot(), user));
        }

        foreach (var (channel, messageIds) in purge)
        {
            foreach (var messageId in messageIds)
            {
                ForgetMessageUnderLock(messageId);
                channel.MessageIds.Remove(messageId);
            }

            // One message is a MESSAGE_DELETE, several are a MESSAGE_DELETE_BULK (hypothesis, docs/user-review.md UR-027).
            Publish(
                messageIds.Length == 1
                    ? new MessageDeleted(NextChangeNumber(), guild.Id, channel.Id, messageIds[0])
                    : new MessagesBulkDeleted(NextChangeNumber(), guild.Id, channel.Id, messageIds)
            );
        }

        return isNew;
    }

    /// <summary>
    /// Finds the messages a user sent in the channels and threads of a guild since <paramref name="since"/> (the instant encoded in the message
    /// ID, inclusive), by channel ID then ascending message ID, without deleting them. Channels with none are left out. Call only under the
    /// lock.
    /// </summary>
    private List<(ChannelEntity Channel, ImmutableArray<ulong> MessageIds)> FindRecentMessagesOf(
        GuildEntity guild,
        ulong userId,
        DateTimeOffset since
    )
    {
        var found = new List<(ChannelEntity, ImmutableArray<ulong>)>();
        foreach (var channelId in guild.ChannelIds.Concat(guild.ThreadIds).Order())
        {
            var channel = _channels[channelId];
            var ids = channel
                .MessageIds.Where(id => _messages[id].AuthorId == userId && Snowflake.CreatedAt(id) >= since)
                .ToImmutableArray();
            if (!ids.IsEmpty)
            {
                found.Add((channel, ids));
            }
        }

        return found;
    }

    private BanDetails DetailsOf(BanEntity ban) => new(ban.ToSnapshot(), _users[ban.UserId].ToSnapshot());
}
