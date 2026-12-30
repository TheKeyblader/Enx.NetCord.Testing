using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The member routes of M1-REST-07: list, search, read, update, give or take a role, remove. Adding a member is AddMember and
// CreateUserAndMember (FakeDiscordState.cs); the bot's own membership is part of the seed (ADR 0004, amendment 04B).
internal sealed partial class FakeDiscordState
{
    /// <summary>The furthest a member timeout may end from now, in days (documented by <c>PATCH /guilds/{guild_id}/members/{user_id}</c>).</summary>
    internal const int MaxMemberTimeoutDays = 28;

    /// <summary>The longest guild nickname, in Unicode code points (<c>nick</c> of <c>PATCH /guilds/{guild_id}/members/{user_id}</c>).</summary>
    internal const int MaxMemberNickLength = 32;

    /// <summary>
    /// Lists the members of a guild by ascending user ID, starting after <paramref name="after"/> (<c>GET /guilds/{guild_id}/members</c>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="after">The highest user ID of the previous page, <c>0</c> for the first page.</param>
    /// <returns>The page, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ImmutableArray<MemberDetails>> ListGuildMembersPage(StateCaller caller, ulong guildId, int limit, ulong after)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return guild
                .MemberUserIds.Where(userId => userId > after)
                .Order()
                .Take(limit)
                .Select(userId => DetailsOf(guild.Id, userId))
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Finds the members whose username or nickname starts with <paramref name="query"/>, ignoring case, by ascending user ID
    /// (<c>GET /guilds/{guild_id}/members/search</c>; the order of Discord's relevance ranking is not modeled).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="query">The prefix.</param>
    /// <param name="limit">The maximum number of members.</param>
    /// <returns>
    /// The members, or <see cref="StateFailureKind.UnknownGuild"/>, which is also the answer of a guild the bot is not in (observed, UR-019).
    /// </returns>
    internal StateResult<ImmutableArray<MemberDetails>> SearchGuildMembers(StateCaller caller, ulong guildId, string query, int limit)
    {
        ArgumentNullException.ThrowIfNull(query);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return SearchMembersUnderLock(guild, query, limit);
        }
    }

    /// <summary>
    /// The prefix search of <see cref="SearchGuildMembers"/>, also the member list of the Gateway (<see cref="RequestGuildMembers"/>): the
    /// members whose username or nickname starts with <paramref name="query"/>, by ascending user ID. Call only under the lock.
    /// </summary>
    private ImmutableArray<MemberDetails> SearchMembersUnderLock(GuildEntity guild, string query, int limit) =>
        guild
            .MemberUserIds.Order()
            .Where(userId =>
                _users[userId].Username.StartsWith(query, StringComparison.OrdinalIgnoreCase)
                || _members[(guild.Id, userId)].Nick?.StartsWith(query, StringComparison.OrdinalIgnoreCase) == true
            )
            .Take(limit)
            .Select(userId => DetailsOf(guild.Id, userId))
            .ToImmutableArray();

    /// <summary>
    /// Searches the members of a guild by conditions and pages through them (<c>POST /guilds/{guild_id}/members-search</c>, a route
    /// NetCord calls that Discord does not document). A member matches when it meets every condition of the <c>and_query</c> and at
    /// least one of the <c>or_query</c> (an empty side constrains nothing). Matches are ordered by descending
    /// <c>(joined_at in milliseconds, user_id)</c>; a cursor keeps the keys below it for <see cref="MemberSearchDirection.After"/>, and
    /// for <see cref="MemberSearchDirection.Before"/> the keys above it, nearest first, then put back in descending order.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The search.</param>
    /// <returns>The page, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<MemberSearchPage> SearchGuildMembersPage(StateCaller caller, SearchMembersInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var matches = guild
                .MemberUserIds.Select(userId => DetailsOf(guild.Id, userId))
                .Where(details => MatchesSearch(details, input))
                .Select(details => (Key: (details.Member.JoinedAt.ToUnixTimeMilliseconds(), details.User.Id), Details: details))
                .ToList();

            IEnumerable<((long, ulong) Key, MemberDetails Details)> page;
            if (input.Cursor is not { } cursor)
            {
                page = matches.OrderByDescending(match => match.Key).Take(input.Limit);
            }
            else
            {
                var position = (cursor.JoinedAtMilliseconds, cursor.UserId);
                page =
                    input.Direction == MemberSearchDirection.After
                        ? matches.Where(match => match.Key.CompareTo(position) < 0).OrderByDescending(match => match.Key).Take(input.Limit)
                        : matches.Where(match => match.Key.CompareTo(position) > 0).OrderBy(match => match.Key).Take(input.Limit).Reverse();
            }

            return new MemberSearchPage([.. page.Select(match => match.Details)], matches.Count);
        }
    }

    private static bool MatchesSearch(MemberDetails details, SearchMembersInput input)
    {
        var all = input.And.Evaluate(details.Member, details.User);
        var any = input.Or.Evaluate(details.Member, details.User).ToList();
        return all.All(result => result) && (any.Count == 0 || any.Contains(true));
    }

    /// <summary>
    /// Checks what comes before the OAuth2 token of <c>PUT /guilds/{guild_id}/members/{user_id}</c>: the guild,
    /// <c>CREATE_INSTANT_INVITE</c> for the <see cref="StateCaller.Bot"/> caller (<see cref="StateFailureKind.MissingPermissions"/>) and
    /// the ban. Whether the user is already a member is not looked at: Discord reads the token first (observed, UR-019), and the fake has no valid token.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <returns>
    /// Success, <see cref="StateFailureKind.UnknownGuild"/> (also for a guild the bot is not in, observed, UR-019),
    /// <see cref="StateFailureKind.MissingPermissions"/> or <see cref="StateFailureKind.UserBanned"/> (a banned user cannot be added, M1-REST-09).
    /// </returns>
    internal StateResult<bool> CheckGuildMemberAdd(StateCaller caller, ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.AddMember) is { } refusal)
            {
                return refusal;
            }

            return _bans.ContainsKey((guildId, userId)) ? new StateFailure(StateFailureKind.UserBanned, userId) : true;
        }
    }

    /// <summary>Reads one member of a guild (<c>GET /guilds/{guild_id}/members/{user_id}</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <returns>
    /// The member, <see cref="StateFailureKind.UnknownGuild"/> (also for a guild the bot is not in, observed, UR-001),
    /// <see cref="StateFailureKind.UnknownUser"/> or <see cref="StateFailureKind.UnknownMember"/>.
    /// </returns>
    internal StateResult<MemberDetails> GetGuildMember(StateCaller caller, ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            var resolved = ResolveMember(caller, guildId, userId, GuildAccessProfile.Hidden);
            return resolved.TryGetValue(out var member) ? DetailsOf(member) : resolved.Failure;
        }
    }

    /// <summary>
    /// Applies a partial update to a member (<c>PATCH /guilds/{guild_id}/members/{user_id}</c> and <c>/@me</c>). Every refusal comes
    /// before the first write, in this order: the guild, the member, the roles, the permissions and the role hierarchy that the fields sent
    /// need of the <see cref="StateCaller.Bot"/> caller (<see cref="CheckMemberUpdateUnderLock"/>), the timeout (more than 28 days away, then
    /// the owner and administrators, which no caller can time out), then voice:
    /// <c>mute</c>, <c>deaf</c> or a channel change for a member who is not in voice, whoever the caller is
    /// (<see cref="StateFailureKind.UserNotConnectedToVoice"/>), and the channel. <see cref="UpdateMemberInput.TimeoutDuration"/>
    /// is turned into an instant, counted from the clock's instant of this mutation, before those checks. In the role list,
    /// <c>@everyone</c> is ignored, like in <see cref="AddMember"/>; an unknown role is ignored for the <see cref="StateCaller.Bot"/>
    /// caller (observed, UR-019) and refused for the seed. A <see cref="MemberUpdated"/> is published only when a value of the member
    /// actually changes, then a <see cref="VoiceStateUpdated"/> only when the member is in voice and the voice state changes.
    /// Then up to three audit log entries, in this order (hypothesis, UR-244): one for the nickname, timeout, mute and deafen that change,
    /// one for the roles given and taken away, one for a move or a disconnection.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The update.</param>
    /// <returns>The member after the update, or the refusal.</returns>
    internal StateResult<MemberDetails> UpdateGuildMember(StateCaller caller, UpdateMemberInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requestedRoleIds = input.RoleIds?.ToArray(); // copy: the caller's list may change under us

        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(input.GuildId);
            var profile = input.CurrentMember ? GuildAccessProfile.Denied : GuildAccessProfile.Hidden;
            var resolved = ResolveMember(caller, input.GuildId, input.UserId, profile);
            if (!resolved.TryGetValue(out var member))
            {
                return resolved.Failure;
            }

            var guild = _guilds[input.GuildId];
            List<ulong>? roleIds = null;
            if (requestedRoleIds is not null)
            {
                roleIds = [];
                foreach (var roleId in requestedRoleIds)
                {
                    if (!_roles.TryGetValue(roleId, out var role) || role.GuildId != guild.Id)
                    {
                        // Discord ignores a role it does not know (observed, UR-019); a seed that names one is a mistake of the test.
                        if (caller == StateCaller.Bot)
                        {
                            continue;
                        }

                        return new StateFailure(StateFailureKind.UnknownRole, roleId);
                    }

                    if (roleId != guild.Id && !roleIds.Contains(roleId))
                    {
                        roleIds.Add(roleId);
                    }
                }

                if (guild.BotRoleId is { } botRoleId)
                {
                    // The seed never takes the managed role from the bot; the route refuses a list that does (ADR 0019, § 4).
                    if (caller == StateCaller.Fixture && member.UserId == _botId && !roleIds.Contains(botRoleId))
                    {
                        roleIds.Add(botRoleId);
                    }

                    if (roleIds.Contains(botRoleId) != member.RoleIds.Contains(botRoleId))
                    {
                        return ManagedRoleFailure(botRoleId);
                    }
                }
            }

            if (CheckMemberUpdateUnderLock(caller, guild, member, input, roleIds) is { } refusal)
            {
                return refusal;
            }

            var now = ReadClock();
            var communicationDisabledUntil = input.TimeoutDuration is { } duration
                ? Change<DateTimeOffset?>.To(now + duration)
                : input.CommunicationDisabledUntil;
            if (communicationDisabledUntil is { IsSet: true, Value: { } until } && until > now)
            {
                if (IsTimeoutTooFar(until, now))
                {
                    return new StateFailure(StateFailureKind.InvalidMemberTimeout, member.UserId);
                }

                // Nobody times out the owner or an administrator (documented).
                if (IsOwnerOrAdministrator(guild, member))
                {
                    return new StateFailure(StateFailureKind.MissingPermissions, member.UserId);
                }
            }

            // Discord refuses a server mute or deafen for a member who is not in voice (documented, observed for `mute`, UR-019): a rule
            // of the target, so the seed meets it too (amendment 04N of ADR 0004). Nothing can move or disconnect a member who is not there.
            _voiceStates.TryGetValue((guild.Id, member.UserId), out var voice);
            if (voice is null && (input.ChannelId.IsSet || input.Mute is not null || input.Deaf is not null))
            {
                return new StateFailure(StateFailureKind.UserNotConnectedToVoice, member.UserId);
            }

            ChannelEntity? destination = null;
            if (input.ChannelId is { IsSet: true, Value: { } channelId })
            {
                var channel = ResolveVoiceChannelUnderLock(guild.Id, channelId);
                if (!channel.TryGetValue(out destination))
                {
                    return channel.Failure;
                }
            }

            var updateEntry = PrepareMemberUpdateAuditUnderLock(guild, member, input, communicationDisabledUntil, now);
            var rolesEntry = roleIds is null
                ? null
                : PrepareMemberRolesAuditUnderLock(
                    guild,
                    member.UserId,
                    added: roleIds.Except(member.RoleIds),
                    removed: member.RoleIds.Except(roleIds),
                    now
                );
            var voiceEntry = PrepareMemberVoiceAuditUnderLock(guild, voice, input.ChannelId, destination, now);

            var voiceChanged =
                voice is not null
                && ((input.Mute is { } newMute && member.Mute != newMute) || (input.Deaf is { } newDeaf && member.Deaf != newDeaf));
            var changed = false;
            if (input.Nick.IsSet)
            {
                var nick = NicknameOf(input.Nick);
                if (!string.Equals(member.Nick, nick, StringComparison.Ordinal))
                {
                    member.Nick = nick;
                    changed = true;
                }
            }

            if (roleIds is not null && !roleIds.ToHashSet().SetEquals(member.RoleIds))
            {
                member.RoleIds.Clear();
                member.RoleIds.AddRange(roleIds);
                changed = true;
            }

            if (input.Mute is { } mute && member.Mute != mute)
            {
                member.Mute = mute;
                changed = true;
            }

            if (input.Deaf is { } deaf && member.Deaf != deaf)
            {
                member.Deaf = deaf;
                changed = true;
            }

            if (communicationDisabledUntil.IsSet && member.CommunicationDisabledUntil != communicationDisabledUntil.Value)
            {
                member.CommunicationDisabledUntil = communicationDisabledUntil.Value;
                changed = true;
            }

            if (input.Flags is { } flags && member.Flags != flags)
            {
                member.Flags = flags;
                changed = true;
            }

            if (input.Avatar.IsSet && !string.Equals(member.AvatarHash, input.Avatar.Value, StringComparison.Ordinal))
            {
                member.AvatarHash = input.Avatar.Value;
                changed = true;
            }

            if (input.Banner.IsSet && !string.Equals(member.BannerHash, input.Banner.Value, StringComparison.Ordinal))
            {
                member.BannerHash = input.Banner.Value;
                changed = true;
            }

            if (changed)
            {
                Publish(new MemberUpdated(NextChangeNumber(), member.ToSnapshot(), _users[member.UserId].ToSnapshot()));
            }

            // One VOICE_STATE_UPDATE for the whole request, after the member's own update (hypothesis, see the technical notes).
            if (input.ChannelId is { IsSet: true, Value: null })
            {
                EndVoiceStateUnderLock(guild.Id, member.UserId);
            }
            else if (voice is not null)
            {
                if (destination is not null && voice.ChannelId != destination.Id)
                {
                    MoveVoiceState(voice, destination);
                    voiceChanged = true;
                }

                if (voiceChanged)
                {
                    PublishVoiceStateUnderLock(SnapshotOf(voice, member), member);
                }
            }

            RecordAuditUnderLock(updateEntry);
            RecordAuditUnderLock(rolesEntry);
            RecordAuditUnderLock(voiceEntry);
            return DetailsOf(member);
        }
    }

    // The nickname a member update asks for: an empty one is none.
    private static string? NicknameOf(Change<string> nick) => string.IsNullOrEmpty(nick.Value) ? null : nick.Value;

    // The MEMBER_UPDATE entry of an update: only the keys that change (the keys are a hypothesis, UR-245), and no entry without one.
    private AuditDraft? PrepareMemberUpdateAuditUnderLock(
        GuildEntity guild,
        MemberEntity member,
        UpdateMemberInput input,
        Change<DateTimeOffset?> communicationDisabledUntil,
        DateTimeOffset now
    )
    {
        var changes = ImmutableArray.CreateBuilder<AuditChange>();
        if (input.Nick.IsSet && NicknameOf(input.Nick) is var nick && !string.Equals(member.Nick, nick, StringComparison.Ordinal))
        {
            changes.Add(new("nick", Text(member.Nick), Text(nick)));
        }

        if (communicationDisabledUntil is { IsSet: true, Value: var until } && member.CommunicationDisabledUntil != until)
        {
            changes.Add(new("communication_disabled_until", Instant(member.CommunicationDisabledUntil), Instant(until)));
        }

        if (input.Mute is { } mute && member.Mute != mute)
        {
            changes.Add(new("mute", new AuditBoolean(member.Mute), new AuditBoolean(mute)));
        }

        if (input.Deaf is { } deaf && member.Deaf != deaf)
        {
            changes.Add(new("deaf", new AuditBoolean(member.Deaf), new AuditBoolean(deaf)));
        }

        return changes.Count == 0
            ? null
            : PrepareAuditUnderLock(guild, AuditLogAction.MemberUpdate, member.UserId, now, changes: changes.ToImmutable());

        static AuditValue? Text(string? value) => value is null ? null : new AuditText(value);
        static AuditValue? Instant(DateTimeOffset? value) => value is { } instant ? new AuditInstant(instant) : null;
    }

    // The MEMBER_ROLE_UPDATE entry of a request: one, whatever the number of roles, with at most an "$add" and a "$remove" that each list
    // theirs (hypothesis, UR-244), and none when no role is given nor taken away.
    private AuditDraft? PrepareMemberRolesAuditUnderLock(
        GuildEntity guild,
        ulong userId,
        IEnumerable<ulong> added,
        IEnumerable<ulong> removed,
        DateTimeOffset? instant
    )
    {
        var changes = ImmutableArray.CreateBuilder<AuditChange>();
        Add("$add", added);
        Add("$remove", removed);
        return changes.Count == 0
            ? null
            : PrepareAuditUnderLock(guild, AuditLogAction.MemberRoleUpdate, userId, instant, changes: changes.ToImmutable());

        void Add(string key, IEnumerable<ulong> roleIds)
        {
            ImmutableArray<AuditNamedObject> roles = [.. roleIds.Order().Select(id => new AuditNamedObject(id, _roles[id].Name))];
            if (!roles.IsEmpty)
            {
                changes.Add(new(key, Old: null, new AuditNamedObjects(roles)));
            }
        }
    }

    // The MEMBER_MOVE or MEMBER_DISCONNECT entry of an update, without a target (hypothesis, UR-244). A member who is not in voice was
    // refused above, and a move to the channel they are in changes nothing.
    private AuditDraft? PrepareMemberVoiceAuditUnderLock(
        GuildEntity guild,
        VoiceStateEntity? voice,
        Change<ulong?> channelId,
        ChannelEntity? destination,
        DateTimeOffset now
    )
    {
        if (voice is null || !channelId.IsSet)
        {
            return null;
        }

        if (channelId.Value is null)
        {
            return PrepareAuditUnderLock(guild, AuditLogAction.MemberDisconnect, targetId: null, now, new(Count: 1));
        }

        return destination is not null && voice.ChannelId != destination.Id
            ? PrepareAuditUnderLock(guild, AuditLogAction.MemberMove, targetId: null, now, new(ChannelId: destination.Id, Count: 1))
            : null;
    }

    /// <summary>
    /// What the fields of a member update need of the <see cref="StateCaller.Bot"/> caller (ADR 0019, §§ 2 and 4), judged once the member is
    /// found: each field sent needs its permission, whether or not it changes anything. A nickname and a timeout also need the member below
    /// the bot, a role given or taken away needs that role below the bot. <paramref name="roleIds"/> is the list the member would have, or
    /// <see langword="null"/> when the roles are not sent. Call only under the lock.
    /// </summary>
    private StateFailure? CheckMemberUpdateUnderLock(
        StateCaller caller,
        GuildEntity guild,
        MemberEntity member,
        UpdateMemberInput input,
        List<ulong>? roleIds
    )
    {
        if (caller == StateCaller.Fixture)
        {
            return null;
        }

        StateFailure? Missing(Permissions permissions, ChannelEntity? channel = null) =>
            CheckPermissionsUnderLock(caller, guild, channel, RequiredPermissions.All(permissions));

        if (input.Nick.IsSet)
        {
            // The route of the current member has its own permission, and nobody is above themselves there.
            var refusal = input.CurrentMember
                ? Missing(Permissions.ChangeNickname)
                : Missing(Permissions.ManageNicknames) ?? CheckMemberBelowBotUnderLock(caller, guild, member);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        if (roleIds is not null)
        {
            if (Missing(Permissions.ManageRoles) is { } refusal)
            {
                return refusal;
            }

            // Only the roles given or taken away are limited by the hierarchy, not the member who gets them (permissions.mdx).
            foreach (var roleId in roleIds.Except(member.RoleIds).Concat(member.RoleIds.Except(roleIds)))
            {
                if (CheckRoleBelowBotUnderLock(caller, guild, _roles[roleId]) is { } hierarchy)
                {
                    return hierarchy;
                }
            }
        }

        // Muting, deafening and disconnecting are judged in the voice channel the member is in, whose overwrites count (hypothesis), on the
        // effective value: without VIEW_CHANNEL or CONNECT there, the bot has none of them (permissions.mdx, "Implicit Permissions"). In
        // the guild for a member who is not in voice, refused afterwards anyway.
        var current = _voiceStates.TryGetValue((guild.Id, member.UserId), out var state) ? _channels[state.ChannelId] : null;

        if (input.Mute is not null && Missing(Permissions.MuteUsers, current) is { } mute)
        {
            return mute;
        }

        if (input.Deaf is not null && Missing(Permissions.DeafenUsers, current) is { } deaf)
        {
            return deaf;
        }

        if (input.ChannelId.IsSet)
        {
            // A move is judged in the channel of arrival, where it takes CONNECT too; a disconnection where the member is. A channel that is
            // not one of the guild's voice channels is refused later.
            var destination =
                input.ChannelId.Value is { } channelId && ResolveVoiceChannelUnderLock(guild.Id, channelId).TryGetValue(out var voice)
                    ? voice
                    : null;
            var move =
                destination is not null ? Missing(Permissions.MoveUsers | Permissions.Connect, destination)
                : input.ChannelId.Value is null ? Missing(Permissions.MoveUsers, current)
                : Missing(Permissions.MoveUsers);
            if (move is not null)
            {
                return move;
            }
        }

        if (input.CommunicationDisabledUntil.IsSet || input.TimeoutDuration is not null)
        {
            if ((Missing(Permissions.ModerateUsers) ?? CheckMemberBelowBotUnderLock(caller, guild, member)) is { } timeout)
            {
                return timeout;
            }
        }

        // MANAGE_GUILD, or MANAGE_ROLES, or the three moderation permissions together (guild.mdx).
        if (
            input.Flags is not null
            && Missing(Permissions.ManageGuild) is not null
            && Missing(Permissions.ManageRoles) is not null
            && Missing(Permissions.ModerateUsers | Permissions.KickUsers | Permissions.BanUsers) is { } flags
        )
        {
            return flags;
        }

        return null;
    }

    /// <summary>Whether a timeout ending at <paramref name="until"/> is further from <paramref name="now"/> than Discord allows.</summary>
    /// <param name="until">The end of the timeout.</param>
    /// <param name="now">The present instant.</param>
    /// <returns><see langword="true"/> beyond <see cref="MaxMemberTimeoutDays"/> days.</returns>
    internal static bool IsTimeoutTooFar(DateTimeOffset until, DateTimeOffset now) => until > now.AddDays(MaxMemberTimeoutDays);

    /// <summary>
    /// Gives a role to a member (<c>PUT /guilds/{guild_id}/members/{user_id}/roles/{role_id}</c>): the guild, the role, then the member
    /// (observed, UR-019). <see cref="StateFailureKind.UnknownRole"/> answers a role of another guild or none, and <c>@everyone</c>, which
    /// these routes do not know. Idempotent: a member that already has the role changes nothing and publishes nothing. A guild the bot is
    /// not in answers <see cref="StateFailureKind.UnknownGuild"/> (observed, UR-019), where the removal, not observed, answers
    /// <see cref="StateFailureKind.MissingAccess"/>. The <see cref="StateCaller.Bot"/> caller needs <c>MANAGE_ROLES</c> and a role below its
    /// highest one, whether or not anything would change (<see cref="StateFailureKind.MissingPermissions"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <param name="roleId">The role ID.</param>
    /// <returns><see langword="true"/> when the member did not have the role, or the refusal.</returns>
    internal StateResult<bool> AddMemberRole(StateCaller caller, ulong guildId, ulong userId, ulong roleId) =>
        ChangeMemberRole(caller, guildId, userId, roleId, give: true);

    /// <summary>
    /// Takes a role away from a member (<c>DELETE /guilds/{guild_id}/members/{user_id}/roles/{role_id}</c>), with the checks and the
    /// idempotence of <see cref="AddMemberRole"/>.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <param name="roleId">The role ID.</param>
    /// <returns><see langword="true"/> when the member had the role, or the refusal.</returns>
    internal StateResult<bool> RemoveMemberRole(StateCaller caller, ulong guildId, ulong userId, ulong roleId) =>
        ChangeMemberRole(caller, guildId, userId, roleId, give: false);

    private StateResult<bool> ChangeMemberRole(StateCaller caller, ulong guildId, ulong userId, ulong roleId, bool give)
    {
        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(guildId);
            var profile = give ? GuildAccessProfile.Hidden : GuildAccessProfile.Denied;
            var found = ResolveRole(caller, guildId, roleId, profile, RoutePermissions.ManageRoles);
            if (!found.TryGetValue(out var role))
            {
                return found.Failure;
            }

            if (role.Id == guildId)
            {
                return new StateFailure(StateFailureKind.UnknownRole, roleId);
            }

            var resolved = ResolveMember(caller, guildId, userId, profile);
            if (!resolved.TryGetValue(out var member))
            {
                return resolved.Failure;
            }

            // A managed role is neither given nor taken away by the bot, whether or not the request would change anything.
            if (caller == StateCaller.Bot && role.Id == _guilds[guildId].BotRoleId)
            {
                return ManagedRoleFailure(role.Id);
            }

            // Judged like the managed role, whether or not the request would change anything.
            if (CheckRoleBelowBotUnderLock(caller, _guilds[guildId], role) is { } hierarchy)
            {
                return hierarchy;
            }

            var has = member.RoleIds.Contains(role.Id);
            if (has == give)
            {
                return false;
            }

            var entry = PrepareMemberRolesAuditUnderLock(
                _guilds[guildId],
                member.UserId,
                added: give ? [role.Id] : [],
                removed: give ? [] : [role.Id],
                instant: null
            );

            if (give)
            {
                member.RoleIds.Add(role.Id);
            }
            else
            {
                member.RoleIds.Remove(role.Id);
            }

            Publish(new MemberUpdated(NextChangeNumber(), member.ToSnapshot(), _users[member.UserId].ToSnapshot()));
            RecordAuditUnderLock(entry);
            return true;
        }
    }

    /// <summary>
    /// Removes a member from a guild (<c>DELETE /guilds/{guild_id}/members/{user_id}</c>, a kick). The user stays. The guild owner cannot
    /// be removed by any caller (<see cref="StateFailureKind.MissingPermissions"/>, the invariant of amendment 04D). The
    /// <see cref="StateCaller.Bot"/> caller needs <c>KICK_MEMBERS</c> and a member whose highest role is below its own (same failure), which
    /// the bot itself is not: it leaves a guild by <c>DELETE /users/@me/guilds/{guild_id}</c>. With <see cref="StateCaller.Fixture"/> the
    /// bot's membership goes like any other (amendment 04F).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> RemoveGuildMember(StateCaller caller, ulong guildId, ulong userId)
    {
        lock (_gate)
        {
            var resolved = ResolveMember(caller, guildId, userId, required: RoutePermissions.KickMember);
            if (!resolved.TryGetValue(out var member))
            {
                return resolved.Failure;
            }

            var guild = _guilds[guildId];
            if (CheckMemberBelowBotUnderLock(caller, guild, member) is { } hierarchy)
            {
                return hierarchy;
            }

            // The owner stays for every caller (invariant of ADR 0004, amendment 04D).
            if (userId == guild.OwnerId)
            {
                return new StateFailure(StateFailureKind.MissingPermissions, userId);
            }

            // Who removes themself leaves: that is no kick.
            var entry = IsAuditAuthor(userId) ? null : PrepareAuditUnderLock(guild, AuditLogAction.MemberKick, userId, instant: null);

            EndVoiceStateUnderLock(guildId, userId);
            var snapshot = member.ToSnapshot();
            var user = _users[userId].ToSnapshot();
            _members.Remove((guildId, userId));
            guild.MemberUserIds.Remove(userId);
            RemoveFromThreadsUnderLock(guild, userId);
            if (userId == _botId)
            {
                guild.ApplicationAuthorized = false; // the installation ends with the bot's membership (amendment 04L, § 1)
                RemoveBotRoleUnderLock(guild);
            }

            Publish(new MemberRemoved(NextChangeNumber(), snapshot, user));
            RecordAuditUnderLock(entry);
            return true;
        }
    }

    /// <summary>
    /// Resolves the guild for a caller (the bot must be in it) then one of its members: <see cref="StateFailureKind.UnknownUser"/> when the
    /// user does not exist, <see cref="StateFailureKind.UnknownMember"/> when they exist without being a member. <paramref name="profile"/>
    /// is what the operation answers without the bot, <paramref name="required"/> the permission of the guild it needs before the member is
    /// looked for. Call only under the lock.
    /// </summary>
    private StateResult<MemberEntity> ResolveMember(
        StateCaller caller,
        ulong guildId,
        ulong userId,
        GuildAccessProfile profile = GuildAccessProfile.Denied,
        RequiredPermissions required = default
    )
    {
        var access = ResolveOperationGuildUnderLock(caller, guildId, profile);
        if (!access.TryGetValue(out var guild))
        {
            return access.Failure;
        }

        if (CheckPermissionsUnderLock(caller, guild, channel: null, required) is { } refusal)
        {
            return refusal;
        }

        if (_members.TryGetValue((guild.Id, userId), out var member))
        {
            return member;
        }

        // A user the fake has never heard of is `10013`, as for GET /users/{user_id}; a known user who is not in the guild is `10007`
        // (both observed, UR-019).
        return new StateFailure(_users.ContainsKey(userId) ? StateFailureKind.UnknownMember : StateFailureKind.UnknownUser, userId);
    }

    private MemberDetails DetailsOf(MemberEntity member) => new(member.ToSnapshot(), _users[member.UserId].ToSnapshot());

    private MemberDetails DetailsOf(ulong guildId, ulong userId) => DetailsOf(_members[(guildId, userId)]);

    /// <summary>Whether the member owns the guild or is an administrator of it (<see cref="HasAdministratorUnderLock"/>): the members nobody can time out. Call only under the lock.</summary>
    private bool IsOwnerOrAdministrator(GuildEntity guild, MemberEntity member) =>
        member.UserId == guild.OwnerId || HasAdministratorUnderLock(guild, member.RoleIds);

    /// <summary>
    /// The one check of what a new membership starts with, shared by <see cref="CreateUserAndMember"/> and <see cref="AddMember"/>, before
    /// any allocation or write: the first role that is not of the guild (<see cref="StateFailureKind.UnknownRole"/>), then the bot's managed
    /// role (<see cref="StateFailureKind.ManagedRole"/>: nobody else gets it), then, with a timeout,
    /// an administrator (<see cref="StateFailureKind.MissingPermissions"/>). The result is the fixture to store: roles without duplicates
    /// nor <c>@everyone</c>, an empty nickname as none, and <c>joined_at</c> as the same instant in UTC. Call only under the lock.
    /// </summary>
    private StateResult<MemberFixture> CheckMemberFixtureUnderLock(GuildEntity guild, MemberFixture fixture)
    {
        var roleIds = new List<ulong>();
        foreach (var roleId in fixture.RoleIds ?? [])
        {
            if (!_roles.TryGetValue(roleId, out var role) || role.GuildId != guild.Id)
            {
                return new StateFailure(StateFailureKind.UnknownRole, roleId);
            }

            if (roleId != guild.Id && !roleIds.Contains(roleId))
            {
                roleIds.Add(roleId);
            }
        }

        if (guild.BotRoleId is { } botRoleId && roleIds.Contains(botRoleId))
        {
            return ManagedRoleFailure(botRoleId);
        }

        // The owner is a member from the creation of the guild on, so only the administrator permission can refuse a timeout here.
        // The user may not exist yet: the refusal names the guild.
        if (fixture.TimedOutFor is not null && HasAdministratorUnderLock(guild, roleIds))
        {
            return new StateFailure(StateFailureKind.MissingPermissions, guild.Id);
        }

        return fixture with
        {
            RoleIds = roleIds,
            Nick = string.IsNullOrEmpty(fixture.Nick) ? null : fixture.Nick,
            JoinedAt = fixture.JoinedAt?.ToUniversalTime(),
        };
    }

    /// <summary>Stores a membership from a fixture that <see cref="CheckMemberFixtureUnderLock"/> accepted; publishes nothing. Call only under the lock.</summary>
    private MemberEntity StoreMemberUnderLock(GuildEntity guild, ulong userId, MemberFixture membership, DateTimeOffset now)
    {
        var member = new MemberEntity(guild.Id, userId, membership.JoinedAt ?? now, NextOrdinal())
        {
            Nick = membership.Nick,
            CommunicationDisabledUntil = membership.TimedOutFor is { } duration ? now + duration : null,
        };
        member.RoleIds.AddRange(membership.RoleIds ?? []);
        _members.Add((guild.Id, userId), member);
        guild.MemberUserIds.Add(userId);
        return member;
    }
}
