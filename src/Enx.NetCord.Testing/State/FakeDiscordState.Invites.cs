using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The invite routes of M4-REST-03: list by channel and by guild, create, read by code, delete. An invite is keyed by its code and belongs to
// a guild channel. The permissions of the bot (ADR 0019, M4-REST-03C) are judged here and, for a route with a scope, by the pipeline too;
// reading an invite by its code takes none.
internal sealed partial class FakeDiscordState
{
    /// <summary>The lifetime of an invite that does not say, 24 hours (the documented default of <c>max_age</c>).</summary>
    internal const int DefaultInviteMaxAge = 86400;

    /// <summary>The longest lifetime of an invite the spec's <c>CreateGuildInviteRequest</c> allows, in seconds (60 days; the docs say 7 days, 604800).</summary>
    internal const int MaxInviteMaxAge = 5184000;

    /// <summary>The most uses an invite may be limited to.</summary>
    internal const int MaxInviteMaxUses = 100;

    private const string InviteCodeAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int InviteCodeLength = 8;

    /// <summary>What shows the metadata of the invites of a guild, and what deletes any of them (<c>guild.mdx</c>, <c>invite.mdx</c>).</summary>
    private static readonly RequiredPermissions ManageGuildInvites = RequiredPermissions.All(Permissions.ManageGuild);

    private readonly Dictionary<string, InviteEntity> _invites = new(StringComparer.Ordinal);

    /// <summary>
    /// Lists the live invites of a guild channel in creation order (<c>GET /channels/{channel_id}/invites</c>). Refusals, in order: the
    /// channel (<see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>),
    /// <see cref="RoutePermissions.ManageChannels"/> in it (<see cref="StateFailureKind.MissingPermissions"/>), a private channel
    /// (<see cref="StateFailureKind.CannotExecuteInDm"/>, "only usable for guild channels") and a category
    /// (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>, hypothesis).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">The channel ID.</param>
    /// <returns>The invites, or the refusal.</returns>
    internal StateResult<ImmutableArray<InviteDetails>> ListChannelInvites(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            var access = ResolveInvitableChannel(caller, channelId, RoutePermissions.ManageChannels);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            PurgeExpiredInvitesUnderLock(ReadClock());
            return _invites
                .Values.Where(invite => invite.ChannelId == channel.Id)
                .OrderBy(invite => invite.Ordinal)
                .Select(DetailsOf)
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Lists the live invites of a guild, in creation order (<c>GET /guilds/{guild_id}/invites</c>), the invites of every channel of the guild.
    /// The bot needs <see cref="RoutePermissions.ListGuildInvites"/> in the guild; without <c>MANAGE_GUILD</c> the metadata of every invite
    /// is hidden (<see cref="InviteDetails.MetadataHidden"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>
    /// The invites, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or
    /// <see cref="StateFailureKind.MissingPermissions"/>.
    /// </returns>
    internal StateResult<ImmutableArray<InviteDetails>> ListGuildInvites(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ListGuildInvites) is { } missing)
            {
                return missing;
            }

            var hidden = CheckPermissionsUnderLock(caller, guild, channel: null, ManageGuildInvites) is not null;
            PurgeExpiredInvitesUnderLock(ReadClock());
            return _invites
                .Values.Where(invite => invite.GuildId == guild.Id)
                .OrderBy(invite => invite.Ordinal)
                .Select(invite => DetailsOf(invite) with { MetadataHidden = hidden })
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Creates an invite for a guild channel (<c>POST /channels/{channel_id}/invites</c>, and the seed), or returns a similar one. Refusals,
    /// in order: the channel, <see cref="RoutePermissions.CreateInvite"/> in it and its type as <see cref="ListChannelInvites"/>, an inviter
    /// who does not exist (<see cref="StateFailureKind.UnknownUser"/>, only reachable by the seed), a target on a channel
    /// that is not a voice or stage channel (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>, hypothesis), a target user who does
    /// not exist (<see cref="StateFailureKind.UnknownUser"/>), then, with <see cref="CreateInviteInput.RoleIds"/>,
    /// <see cref="RoutePermissions.ManageRoles"/> in the guild and every role below the bot's highest one
    /// (<see cref="StateFailureKind.MissingPermissions"/>), then an invite whose <see cref="CreateInviteInput.CreatedAt"/> makes it already
    /// expired (<see cref="StateFailureKind.InviteAlreadyExpired"/>, seed only). Unless <see cref="CreateInviteInput.Unique"/> is set, a live
    /// invite of the same channel, inviter, settings and roles that is still usable is returned as it is and nothing is published (hypothesis:
    /// Discord's "similar invite"). A new invite gets a code derived from an ID of the snowflake generator, so it is deterministic for a
    /// given generator, and publishes an <see cref="InviteCreated"/>. The clock is read once. A new invite that somebody signs writes an
    /// <see cref="AuditLogAction.InviteCreate"/> entry without target; a reused one writes nothing.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The invite.</param>
    /// <returns>The invite, or the refusal.</returns>
    internal StateResult<InviteDetails> CreateChannelInvite(StateCaller caller, CreateInviteInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var access = ResolveInvitableChannel(caller, input.ChannelId, RoutePermissions.CreateInvite);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (!_users.ContainsKey(input.InviterId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, input.InviterId);
            }

            if (input.TargetType is not null && ChannelTraits.Of(channel.Kind).Family != ChannelFamily.Voice)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id);
            }

            if (input.TargetUserId is { } targetUserId && !_users.ContainsKey(targetUserId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, targetUserId);
            }

            var guild = _guilds[channel.GuildId!.Value];
            if (CheckInviteRolesUnderLock(caller, guild, input.RoleIds) is { } refused)
            {
                return refused;
            }

            var now = ReadClock();
            PurgeExpiredInvitesUnderLock(now);

            var createdAt = input.CreatedAt?.ToUniversalTime() ?? now;
            if (InviteEntity.ExpiryOf(createdAt, input.MaxAge) is { } expiresAt && now >= expiresAt)
            {
                return new StateFailure(StateFailureKind.InviteAlreadyExpired, channel.Id);
            }

            var roleIds = GrantableRolesUnderLock(guild, input.RoleIds);
            if (!input.Unique)
            {
                var similar = _invites
                    .Values.Where(invite => IsSimilarInvite(invite, channel.Id, input))
                    .Where(invite => GrantableRolesUnderLock(guild, invite.RoleIds).ToHashSet().SetEquals(roleIds))
                    .OrderBy(invite => invite.Ordinal)
                    .FirstOrDefault();
                if (similar is not null)
                {
                    return DetailsOf(similar);
                }
            }

            var code = NextInviteCode(now);
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.InviteCreate, targetId: null, now);
            var invite = new InviteEntity(
                code,
                channel.GuildId!.Value,
                channel.Id,
                input.InviterId,
                input.MaxAge,
                input.MaxUses,
                input.Temporary,
                createdAt,
                NextOrdinal()
            )
            {
                Uses = input.Uses,
                TargetType = input.TargetType,
                TargetUserId = input.TargetUserId,
                TargetApplicationId = input.TargetApplicationId,
                RoleIds = roleIds,
            };
            _invites.Add(code, invite);
            Publish(new InviteCreated(NextChangeNumber(), invite.ToSnapshot(), InviterOf(invite)));
            RecordAuditUnderLock(audit, AuditChanges.Invite(before: null, invite.ToSnapshot()));
            return DetailsOf(invite);
        }
    }

    /// <summary>
    /// Reads an invite by its code (<c>GET /invites/{code}</c>). Any caller, anonymous ones too, may read any live invite, so there is no
    /// access control here: <paramref name="caller"/> only has to be a valid caller. An expired invite is unknown.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="code">The invite code.</param>
    /// <returns>The invite, or <see cref="StateFailureKind.UnknownInvite"/>.</returns>
    internal StateResult<InviteDetails> GetInvite(StateCaller caller, string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        ValidateInviteCaller(caller);

        lock (_gate)
        {
            PurgeExpiredInvitesUnderLock(ReadClock());
            return _invites.TryGetValue(code, out var invite) ? DetailsOf(invite) : new StateFailure(StateFailureKind.UnknownInvite, 0);
        }
    }

    /// <summary>
    /// Deletes an invite (<c>DELETE /invites/{code}</c>). Refusals, in order: an unknown or expired code
    /// (<see cref="StateFailureKind.UnknownInvite"/>), the guild of the invite (<see cref="StateFailureKind.MissingAccess"/> when the bot
    /// is not a member: hypothesis), then the permission of the bot: <c>MANAGE_CHANNELS</c> in the channel of the invite or
    /// <c>MANAGE_GUILD</c> in the guild (<see cref="StateFailureKind.MissingPermissions"/>). Publishes an <see cref="InviteDeleted"/>, and
    /// writes an <see cref="AuditLogAction.InviteDelete"/> entry without target when somebody signs.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="code">The invite code.</param>
    /// <param name="expectedGuildId">
    /// The guild the seed names, whose invites alone it deletes (an invite of another one is unknown), or <see langword="null"/> from REST,
    /// where the code alone decides.
    /// </param>
    /// <returns>The invite as it was, or the refusal.</returns>
    internal StateResult<InviteDetails> DeleteInvite(StateCaller caller, string code, ulong? expectedGuildId = null)
    {
        ArgumentNullException.ThrowIfNull(code);

        lock (_gate)
        {
            var now = ReadClock();
            PurgeExpiredInvitesUnderLock(now);
            if (!_invites.TryGetValue(code, out var invite) || (expectedGuildId is { } expected && invite.GuildId != expected))
            {
                ValidateInviteCaller(caller);
                return new StateFailure(StateFailureKind.UnknownInvite, 0);
            }

            var access = ResolveOperationGuildUnderLock(caller, invite.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (
                CheckPermissionsUnderLock(caller, guild, _channels[invite.ChannelId], RoutePermissions.ManageChannels) is { } missing
                && CheckPermissionsUnderLock(caller, guild, channel: null, ManageGuildInvites) is not null
            )
            {
                return missing;
            }

            var details = DetailsOf(invite);
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.InviteDelete, targetId: null, now);
            _invites.Remove(code);
            Publish(new InviteDeleted(NextChangeNumber(), invite.ToSnapshot()));
            RecordAuditUnderLock(audit, AuditChanges.Invite(details.Invite, after: null));
            return details;
        }
    }

    /// <summary>Looks an invite up without any access control or expiry: for tests and inspection, never for a handler of <c>Rest/</c>.</summary>
    internal InviteSnapshot? FindInvite(string code)
    {
        lock (_gate)
        {
            return _invites.TryGetValue(code, out var invite) ? invite.ToSnapshot() : null;
        }
    }

    // Resolves a channel for an invite operation: access, the permission of the route, then the type (a private channel has no invites,
    // 50003, and neither has a category, 50024, hypothesis, or a thread, 50024, ADR 0020).
    private StateResult<ChannelEntity> ResolveInvitableChannel(StateCaller caller, ulong channelId, RequiredPermissions required)
    {
        var access = ResolveOperationChannelUnderLock(caller, channelId);
        if (!access.TryGetValue(out var channel))
        {
            return access.Failure;
        }

        if (CheckChannelPermissionsUnderLock(caller, channel, required) is { } missing)
        {
            return missing;
        }

        return ChannelTraits.Of(channel.Kind).Family switch
        {
            ChannelFamily.Private => new StateFailure(StateFailureKind.CannotExecuteInDm, channel.Id),
            ChannelFamily.Category or ChannelFamily.Thread => new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id),
            _ => channel,
        };
    }

    // The invite a new member joins through, checked after every other refusal of the membership and before any write or allocation: it
    // must be live and of the guild (amendment 04H of ADR 0004), and the roles it gives are added to those of the membership, after them
    // and without duplicates. A role with ADMINISTRATOR received this way refuses a timeout like any other. Without a code there is nothing
    // to do. Call only under the lock.
    private StateFailure? CheckJoinInviteUnderLock(
        GuildEntity guild,
        ref MemberFixture membership,
        DateTimeOffset now,
        out InviteEntity? invite
    )
    {
        invite = null;
        if (membership.InviteCode is not { } code)
        {
            return null;
        }

        PurgeExpiredInvitesUnderLock(now);
        if (!_invites.TryGetValue(code, out var found) || found.GuildId != guild.Id)
        {
            return new StateFailure(StateFailureKind.UnknownInvite, 0);
        }

        var roleIds = (membership.RoleIds ?? []).Union(GrantableRolesUnderLock(guild, found.RoleIds)).ToList();
        if (membership.TimedOutFor is not null && HasAdministratorUnderLock(guild, roleIds))
        {
            return new StateFailure(StateFailureKind.MissingPermissions, guild.Id);
        }

        membership = membership with { RoleIds = roleIds };
        invite = found;
        return null;
    }

    // Which IDs of a `role_ids` list an invite can give now: the roles of the guild, once each, in the order of the list. @everyone, which
    // every member has, a managed role, which nobody else gets, an unknown ID and a role deleted since are left out. Call only under the lock.
    private ImmutableArray<ulong> GrantableRolesUnderLock(GuildEntity guild, ImmutableArray<ulong> roleIds) =>
        roleIds.IsDefaultOrEmpty
            ? []
            :
            [
                .. roleIds
                    .Distinct()
                    .Where(id => id != guild.Id && _roles.TryGetValue(id, out var role) && role.GuildId == guild.Id && !role.Managed),
            ];

    /// <summary>
    /// Counts one more use of the invite a new member joins through, if any. The use that reaches a nonzero maximum deletes the invite and
    /// publishes an <see cref="InviteDeleted"/>, before the <see cref="MemberAdded"/> (both hypotheses, UR-230). Call only under the lock, in
    /// the commit of the membership, with an invite that <see cref="CheckJoinInviteUnderLock"/> accepted.
    /// </summary>
    /// <param name="invite">The invite, or <see langword="null"/> for a member who joins without one.</param>
    private void UseInviteUnderLock(InviteEntity? invite)
    {
        if (invite is null)
        {
            return;
        }

        // The seed may start an unlimited invite at any count: it stops at the last one instead of wrapping around.
        if (invite.Uses < int.MaxValue)
        {
            invite.Uses++;
        }

        if (invite.MaxUses > 0 && invite.Uses >= invite.MaxUses)
        {
            _invites.Remove(invite.Code);
            Publish(new InviteDeleted(NextChangeNumber(), invite.ToSnapshot()));
        }
    }

    // `role_ids` of an invite: the roles need MANAGE_ROLES, and the bot cannot give a role that is not below its highest one (channel.mdx,
    // "Create Channel Invite"). An ID that is no role of the guild, @everyone included, is ignored, as the whole list is once accepted.
    private StateFailure? CheckInviteRolesUnderLock(StateCaller caller, GuildEntity guild, ImmutableArray<ulong> roleIds)
    {
        if (roleIds.IsDefaultOrEmpty)
        {
            return null;
        }

        if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageRoles) is { } missing)
        {
            return missing;
        }

        foreach (var roleId in roleIds)
        {
            if (
                roleId != guild.Id
                && _roles.TryGetValue(roleId, out var role)
                && role.GuildId == guild.Id
                && CheckRoleBelowBotUnderLock(caller, guild, role) is { } above
            )
            {
                return above;
            }
        }

        return null;
    }

    private static void ValidateInviteCaller(StateCaller caller)
    {
        if (caller is not (StateCaller.Fixture or StateCaller.Bot))
        {
            throw new ArgumentOutOfRangeException(nameof(caller), caller, "The state caller must be Fixture or Bot.");
        }
    }

    // A live invite the new request may reuse: same channel, inviter and settings, still usable. Expired invites are already purged.
    private static bool IsSimilarInvite(InviteEntity invite, ulong channelId, CreateInviteInput input) =>
        invite.ChannelId == channelId
        && invite.InviterId == input.InviterId
        && invite.MaxAge == input.MaxAge
        && invite.MaxUses == input.MaxUses
        && invite.Temporary == input.Temporary
        && invite.TargetType == input.TargetType
        && invite.TargetUserId == input.TargetUserId
        && invite.TargetApplicationId == input.TargetApplicationId
        && (invite.MaxUses == 0 || invite.Uses < invite.MaxUses);

    // Forgets the invites whose lifetime is over, without a fact: the docs announce a deleted invite, not an expired one, and the fake has no
    // timer to tell it on time (hypothesis, UR-088). Call only under the lock.
    private void PurgeExpiredInvitesUnderLock(DateTimeOffset now)
    {
        List<string>? expired = null;
        foreach (var (code, invite) in _invites)
        {
            if (invite.IsExpiredAt(now))
            {
                (expired ??= []).Add(code);
            }
        }

        if (expired is not null)
        {
            foreach (var code in expired)
            {
                _invites.Remove(code);
            }
        }
    }

    /// <summary>
    /// Deletes the invites of a guild channel that is about to leave the state, in creation order, with one <see cref="InviteDeleted"/> each; those
    /// already expired are forgotten without a fact, like everywhere else. The clock is read only when the channel has an invite. Call only under
    /// the lock, before <see cref="RemoveChannelUnderLock"/> and the <see cref="ChannelDeleted"/>: an invite never outlives its channel, and the docs
    /// send the event to the bots with a permission on the channel, which therefore still exists (hypothesis, UR-088).
    /// </summary>
    /// <param name="channelId">The channel.</param>
    private void DeleteInvitesOfChannelUnderLock(ulong channelId)
    {
        if (!_invites.Values.Any(invite => invite.ChannelId == channelId))
        {
            return;
        }

        PurgeExpiredInvitesUnderLock(ReadClock());
        foreach (var invite in _invites.Values.Where(invite => invite.ChannelId == channelId).OrderBy(invite => invite.Ordinal).ToArray())
        {
            _invites.Remove(invite.Code);
            Publish(new InviteDeleted(NextChangeNumber(), invite.ToSnapshot()));
        }
    }

    // The invite code: eight characters of base 62 derived from an ID of the snowflake generator, so a deterministic generator gives a
    // deterministic code and the default generator never repeats one. A collision with a live code draws another ID. Call only under the lock.
    private string NextInviteCode(DateTimeOffset now)
    {
        while (true)
        {
            var seed = ResolveNewId(null, now);
            _assigned.Add(seed);
            var code = EncodeInviteCode(seed);
            if (!_invites.ContainsKey(code))
            {
                return code;
            }
        }
    }

    private static string EncodeInviteCode(ulong seed)
    {
        // SplitMix64 finalizer: spreads the bits of a snowflake, whose low bits are a small counter, over the whole word.
        var value = seed + 0x9E3779B97F4A7C15UL;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        value ^= value >> 31;

        Span<char> chars = stackalloc char[InviteCodeLength];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = InviteCodeAlphabet[(int)(value % (ulong)InviteCodeAlphabet.Length)];
            value /= (ulong)InviteCodeAlphabet.Length;
        }

        return new string(chars);
    }

    private UserSnapshot? InviterOf(InviteEntity invite) =>
        invite.InviterId is { } inviterId && _users.TryGetValue(inviterId, out var user) ? user.ToSnapshot() : null;

    private InviteDetails DetailsOf(InviteEntity invite)
    {
        var guild = _guilds[invite.GuildId];
        return new InviteDetails(
            invite.ToSnapshot(),
            SnapshotOf(guild),
            _channels[invite.ChannelId].ToSnapshot(),
            InviterOf(invite),
            invite.TargetUserId is { } targetId && _users.TryGetValue(targetId, out var target) ? target.ToSnapshot() : null,
            guild.MemberUserIds.Count,
            PresenceCountUnderLock(guild)
        )
        {
            Roles = [.. GrantableRolesUnderLock(guild, invite.RoleIds).Select(id => _roles[id].ToSnapshot())],
        };
    }
}
