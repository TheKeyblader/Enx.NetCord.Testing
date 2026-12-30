using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The guild role routes of M1-REST-08: read, update, reposition, delete. Creating a role is CreateRole and listing them is
// ListGuildRoles (FakeDiscordState.cs: the seed uses them too). Positions are stored values, as for channels (ADR 0013, § 4):
// nothing is renumbered, and roles with the same position sort by ID like on Discord.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most roles a guild can have, <c>@everyone</c> included (<c>30005</c>).</summary>
    internal const int MaxRolesPerGuild = 250;

    /// <summary>
    /// The position of the bot's managed role, the top of a full guild (ADR 0019, § 3): the stack of seeded roles starts at 1 below it and
    /// does not count it.
    /// </summary>
    internal const int BotRolePosition = MaxRolesPerGuild - 1;

    // One above the highest position below the bot's rank, or, above the bot, above both that rank and every role.
    private int SeededRolePositionUnderLock(GuildEntity guild, bool aboveBot)
    {
        var positions = guild.RoleIds.Select(roleId => _roles[roleId].Position);
        return 1 + (aboveBot ? positions.Append(BotRolePosition).Max() : positions.Where(position => position < BotRolePosition).Max());
    }

    /// <summary>
    /// Stores the managed role of the bot, named after it, at <see cref="BotRolePosition"/> (ADR 0019, § 3); the guild remembers it. Call
    /// only under the lock, with an ID already resolved and recorded.
    /// </summary>
    private RoleEntity AddBotRoleUnderLock(GuildEntity guild, ulong roleId, ulong permissions)
    {
        var botId = _botId!.Value;
        var role = new RoleEntity(roleId, guild.Id, _users[botId].Username, NextOrdinal())
        {
            Permissions = permissions,
            Position = BotRolePosition,
            Managed = true,
            BotId = botId,
        };
        _roles.Add(roleId, role);
        guild.RoleIds.Add(roleId);
        guild.BotRoleId = roleId;
        return role;
    }

    /// <summary>
    /// Removes the managed role of the bot with its membership, with no fact of its own: the bot does not see the guild any more (ADR 0019,
    /// § 4). Call only under the lock.
    /// </summary>
    private void RemoveBotRoleUnderLock(GuildEntity guild)
    {
        if (guild.BotRoleId is { } roleId)
        {
            RemoveRoleUnderLock(guild, roleId);
            _ = RemoveRoleOverwritesUnderLock(guild, roleId);
        }
    }

    // Takes a role out of the guild: out of the role list and out of the emojis restricted to it. The members are the caller's business.
    private void RemoveRoleUnderLock(GuildEntity guild, ulong roleId)
    {
        guild.RoleIds.Remove(roleId);
        _roles.Remove(roleId);
        foreach (var emojiId in guild.EmojiIds)
        {
            _emojis[emojiId].RoleIds.Remove(roleId);
        }

        if (guild.BotRoleId == roleId)
        {
            guild.BotRoleId = null;
        }
    }

    /// <summary>
    /// The refusal of the <see cref="StateCaller.Bot"/> caller, or of the seed where the role would leave the bot, about the bot's managed
    /// role: it is neither deleted, given nor taken away (ADR 0019, § 4).
    /// </summary>
    private static StateFailure ManagedRoleFailure(ulong roleId) => new(StateFailureKind.ManagedRole, roleId);

    /// <summary>
    /// Reads one role of a guild (<c>GET /guilds/{guild_id}/roles/{role_id}</c>): the guild first, then the role, which must belong to it.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="roleId">The role ID.</param>
    /// <returns>The role, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingAccess"/> or <see cref="StateFailureKind.UnknownRole"/>.</returns>
    internal StateResult<RoleSnapshot> GetGuildRole(StateCaller caller, ulong guildId, ulong roleId)
    {
        lock (_gate)
        {
            var resolved = ResolveRole(caller, guildId, roleId);
            return resolved.TryGetValue(out var role) ? role.ToSnapshot() : resolved.Failure;
        }
    }

    /// <summary>
    /// Applies a partial update to a role (<c>PATCH /guilds/{guild_id}/roles/{role_id}</c>). A <see cref="RoleUpdated"/> is published only
    /// when a value actually changes. <c>@everyone</c> can be edited like any role. The <see cref="StateCaller.Bot"/> caller needs
    /// <c>MANAGE_ROLES</c>, a role below its highest one and, for the permissions it adds, to hold them
    /// (<see cref="StateFailureKind.MissingPermissions"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The update.</param>
    /// <returns>The role after the update, or the refusal of the guild, the permission or the role.</returns>
    internal StateResult<RoleSnapshot> UpdateGuildRole(StateCaller caller, UpdateRoleInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(input.GuildId);
            var resolved = ResolveRole(caller, input.GuildId, input.RoleId, required: RoutePermissions.ManageRoles);
            if (!resolved.TryGetValue(out var role))
            {
                return resolved.Failure;
            }

            var guild = _guilds[input.GuildId];
            if (CheckRoleBelowBotUnderLock(caller, guild, role) is { } hierarchy)
            {
                return hierarchy;
            }

            // Only the bits the request adds are judged: the role keeps those it already had, held by the bot or not.
            if (
                caller == StateCaller.Bot
                && input.Permissions is { } requested
                && CheckGrantedBits(
                    caller,
                    requested & ~role.Permissions,
                    GuildPermissionsUnderLock(guild, BotMemberUnderLock(guild)),
                    role.Id
                )
                    is { } grant
            )
            {
                return grant;
            }

            var before = role.ToSnapshot();
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.RoleUpdate, role.Id, instant: null);

            var changed = false;
            if (input.Name is { } name && !string.Equals(role.Name, name, StringComparison.Ordinal))
            {
                role.Name = name;
                changed = true;
            }

            if (input.Permissions is { } permissions && role.Permissions != permissions)
            {
                role.Permissions = permissions;
                changed = true;
            }

            if (input.Colors is { } colors)
            {
                var primary = colors.Primary ?? role.Color;
                if (role.Color != primary || role.SecondaryColor != colors.Secondary || role.TertiaryColor != colors.Tertiary)
                {
                    role.Color = primary;
                    role.SecondaryColor = colors.Secondary;
                    role.TertiaryColor = colors.Tertiary;
                    changed = true;
                }
            }
            else if (input.Color is { } color && role.Color != color)
            {
                role.Color = color;
                changed = true;
            }

            if (input.Hoist is { } hoist && role.Hoist != hoist)
            {
                role.Hoist = hoist;
                changed = true;
            }

            if (input.Mentionable is { } mentionable && role.Mentionable != mentionable)
            {
                role.Mentionable = mentionable;
                changed = true;
            }

            if (input.Icon.IsSet && !string.Equals(role.IconHash, input.Icon.Value, StringComparison.Ordinal))
            {
                role.IconHash = input.Icon.Value;
                changed = true;
            }

            if (input.UnicodeEmoji.IsSet && !string.Equals(role.UnicodeEmoji, input.UnicodeEmoji.Value, StringComparison.Ordinal))
            {
                role.UnicodeEmoji = input.UnicodeEmoji.Value;
                changed = true;
            }

            var snapshot = role.ToSnapshot();
            if (changed)
            {
                Publish(new RoleUpdated(NextChangeNumber(), snapshot));
            }

            RecordAuditUnderLock(audit, AuditChanges.Role(before, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Applies the batch of <c>PATCH /guilds/{guild_id}/roles</c>: the whole batch is checked before the first write, then applied in the order
    /// of the array in one commit. The batch is judged entry by entry: each role must exist in this guild
    /// (<see cref="StateFailureKind.UnknownRole"/>), and, for the <see cref="StateCaller.Bot"/> caller, the role and the position it goes to
    /// must be below the bot's highest role (<see cref="StateFailureKind.RolePositionForbidden"/>); the first refusal is returned. An entry
    /// that moves <c>@everyone</c> is accepted and ignored: it stays at 0 (observed, UR-024; Discord then renumbers the other roles, seen once
    /// and not modeled). One <see cref="RoleUpdated"/> is published per role whose position really differs after the batch, by order of first
    /// appearance in the array; a role named twice gets one, with the last position.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="placements">The entries, in order.</param>
    /// <returns>All the roles of the guild, in creation order, or the refusal.</returns>
    internal StateResult<ImmutableArray<RoleSnapshot>> UpdateRolePositions(
        StateCaller caller,
        ulong guildId,
        IReadOnlyList<RolePlacement> placements
    )
    {
        ArgumentNullException.ThrowIfNull(placements);
        var entries = placements.ToArray(); // copy: the caller's list may change under us

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageRoles) is { } refusal)
            {
                return refusal;
            }

            foreach (var entry in entries)
            {
                if (entry.RoleId == guild.Id)
                {
                    continue; // ignored before any check (observed, UR-024)
                }

                if (!_roles.TryGetValue(entry.RoleId, out var role) || role.GuildId != guild.Id)
                {
                    return new StateFailure(StateFailureKind.UnknownRole, entry.RoleId);
                }

                if (
                    CheckRoleBelowBotUnderLock(caller, guild, role) is not null
                    || (entry.Position is { } arrival && CheckRoleBelowBotUnderLock(caller, guild, role, arrival) is not null)
                )
                {
                    return new StateFailure(StateFailureKind.RolePositionForbidden, role.Id);
                }
            }

            // What the audit log counts is known before the first write, as its entry is prepared before it: the roles whose last position
            // in the batch differs.
            var moved = entries
                .Where(entry => entry.RoleId != guild.Id && entry.Position is not null)
                .GroupBy(entry => entry.RoleId)
                .Count(role => role.Last().Position != _roles[role.Key].Position);
            var audit =
                moved == 0
                    ? null
                    : PrepareAuditUnderLock(guild, AuditLogAction.RolePositionUpdate, targetId: null, instant: null, new(Count: moved));

            var before = new Dictionary<ulong, int>();
            var order = new List<ulong>();
            foreach (var entry in entries)
            {
                var role = _roles[entry.RoleId];
                if (before.TryAdd(role.Id, role.Position))
                {
                    order.Add(role.Id);
                }

                if (entry.Position is { } position && role.Id != guild.Id)
                {
                    role.Position = position;
                }
            }

            foreach (var roleId in order)
            {
                var role = _roles[roleId];
                if (before[roleId] != role.Position)
                {
                    Publish(new RoleUpdated(NextChangeNumber(), role.ToSnapshot()));
                }
            }

            RecordAuditUnderLock(audit);
            return guild.RoleIds.Select(id => _roles[id].ToSnapshot()).ToImmutableArray();
        }
    }

    /// <summary>
    /// Deletes a role (<c>DELETE /guilds/{guild_id}/roles/{role_id}</c>). The guild's <c>@everyone</c> role cannot be deleted
    /// (<see cref="StateFailureKind.InvalidRole"/>), nor the bot's managed role by the <see cref="StateCaller.Bot"/> caller
    /// (<see cref="StateFailureKind.ManagedRole"/>). The members that had the role lose it in the same commit; one
    /// <see cref="MemberUpdated"/> is published for each of them, then a <see cref="ChannelUpdated"/> for each channel that loses an
    /// overwrite of the role, in creation order, then <see cref="RoleDeleted"/> (members before the role: observed, UR-024; the place of
    /// the channels: hypothesis). The emojis
    /// restricted to the role lose it too, without a <see cref="GuildEmojisUpdated"/> (hypothesis, UR-081). The
    /// <see cref="StateCaller.Bot"/> caller needs <c>MANAGE_ROLES</c> and a role below its highest one
    /// (<see cref="StateFailureKind.MissingPermissions"/>).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="roleId">The role ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> DeleteGuildRole(StateCaller caller, ulong guildId, ulong roleId)
    {
        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(guildId);
            var resolved = ResolveRole(caller, guildId, roleId, required: RoutePermissions.ManageRoles);
            if (!resolved.TryGetValue(out var role))
            {
                return resolved.Failure;
            }

            var guild = _guilds[guildId];
            if (caller == StateCaller.Bot && role.Id == guild.BotRoleId)
            {
                return ManagedRoleFailure(role.Id);
            }

            if (CheckRoleBelowBotUnderLock(caller, guild, role) is { } hierarchy)
            {
                return hierarchy;
            }

            if (role.Id == guildId)
            {
                return new StateFailure(StateFailureKind.InvalidRole, role.Id);
            }

            var snapshot = role.ToSnapshot();
            // One entry for the role: what it takes with it (memberships, overwrites, emoji restrictions) has none.
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.RoleDelete, role.Id, instant: null);
            RemoveRoleUnderLock(guild, role.Id);

            foreach (var userId in guild.MemberUserIds)
            {
                var member = _members[(guildId, userId)];
                if (member.RoleIds.Remove(role.Id))
                {
                    Publish(new MemberUpdated(NextChangeNumber(), member.ToSnapshot(), _users[userId].ToSnapshot()));
                }
            }

            foreach (var channel in RemoveRoleOverwritesUnderLock(guild, role.Id))
            {
                Publish(new ChannelUpdated(NextChangeNumber(), channel.ToSnapshot()));
            }

            Publish(new RoleDeleted(NextChangeNumber(), snapshot));
            RecordAuditUnderLock(audit, AuditChanges.Role(snapshot, null));
            return true;
        }
    }

    /// <summary>
    /// Resolves the guild for a caller (the bot must be in it) then one of its roles; <paramref name="profile"/> is what the operation
    /// answers without the bot, <paramref name="required"/> the permission of the guild it needs before the role is looked for. Call only
    /// under the lock.
    /// </summary>
    private StateResult<RoleEntity> ResolveRole(
        StateCaller caller,
        ulong guildId,
        ulong roleId,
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

        return _roles.TryGetValue(roleId, out var role) && role.GuildId == guild.Id
            ? role
            : new StateFailure(StateFailureKind.UnknownRole, roleId);
    }
}
