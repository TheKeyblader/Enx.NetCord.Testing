using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The permission overwrites of the guild channels (ADR 0019, § 5): the two writes of one entry, the replacement of a whole list by a
// channel creation or update, what a channel is born with, the synchronisation of a category and the judgement of what the bot writes.
internal sealed partial class FakeDiscordState
{
    /// <summary>The maximum number of permission overwrites of a channel (<c>30060</c>).</summary>
    internal const int MaxChannelOverwrites = 1000;

    private const ulong ManageRolesPermission = (ulong)Permissions.ManageRoles;

    /// <summary>
    /// Writes one overwrite of a channel, replacing the one of the same target (<c>PUT /channels/{channel_id}/permissions/{overwrite_id}</c>
    /// and the seed). The <see cref="StateCaller.Bot"/> caller needs <c>MANAGE_ROLES</c> in the channel, then the right to grant what the
    /// entry adds. A category passes its new list on to the children that had the same one. An entry written back as it is publishes nothing.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">A guild channel.</param>
    /// <param name="input">The overwrite; without a kind, a role of the guild is a role and anything else a user.</param>
    /// <returns>
    /// Success, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/>, <see cref="StateFailureKind.CannotExecuteInDm"/>,
    /// <see cref="StateFailureKind.UnknownRole"/>, <see cref="StateFailureKind.UnknownUser"/> or
    /// <see cref="StateFailureKind.MaxChannelOverwrites"/>.
    /// </returns>
    internal StateResult<bool> SetChannelOverwrite(StateCaller caller, ulong channelId, PermissionOverwriteInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            using var view = TrackBotViewOfChannelUnderLock(channelId);
            var resolved = ResolveOverwrittenChannelUnderLock(caller, channelId);
            if (!resolved.TryGetValue(out var channel))
            {
                return resolved.Failure;
            }

            var guild = _guilds[channel.GuildId!.Value];
            var target = ResolveOverwriteTargetUnderLock(guild, input);
            if (!target.TryGetValue(out var overwrite))
            {
                return target.Failure;
            }

            var parent = channel.ParentId is { } parentId ? _channels[parentId] : null;
            if (CheckOverwriteGrantUnderLock(caller, guild, parent, channel.Overwrites, overwrite, channel.Id) is { } refusal)
            {
                return refusal;
            }

            var index = IndexOfTarget(channel.Overwrites, overwrite.TargetId);
            if (index < 0 && channel.Overwrites.Length >= MaxChannelOverwrites)
            {
                return new StateFailure(StateFailureKind.MaxChannelOverwrites, channel.Id);
            }

            var overwrites = index < 0 ? channel.Overwrites.Add(overwrite) : channel.Overwrites.SetItem(index, overwrite);
            if (index < 0 || channel.Overwrites[index] != overwrite)
            {
                var stored = index < 0 ? null : channel.Overwrites[index];
                var audit = PrepareOverwriteAuditUnderLock(guild, channel.Id, stored, overwrite);
                PublishOverwritesUnderLock(guild, channel, overwrites);
                RecordAuditUnderLock(audit);
            }

            return true;
        }
    }

    /// <summary>
    /// Removes one overwrite of a channel (<c>DELETE /channels/{channel_id}/permissions/{overwrite_id}</c> and the seed). The
    /// <see cref="StateCaller.Bot"/> caller needs <c>MANAGE_ROLES</c> in the channel; no permission bit is judged.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="channelId">A guild channel.</param>
    /// <param name="targetId">The role or user the overwrite applies to.</param>
    /// <returns>
    /// Success, <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/>, <see cref="StateFailureKind.CannotExecuteInDm"/> or
    /// <see cref="StateFailureKind.UnknownOverwrite"/>.
    /// </returns>
    internal StateResult<bool> DeleteChannelOverwrite(StateCaller caller, ulong channelId, ulong targetId)
    {
        lock (_gate)
        {
            using var view = TrackBotViewOfChannelUnderLock(channelId);
            var resolved = ResolveOverwrittenChannelUnderLock(caller, channelId);
            if (!resolved.TryGetValue(out var channel))
            {
                return resolved.Failure;
            }

            var index = IndexOfTarget(channel.Overwrites, targetId);
            if (index < 0)
            {
                return new StateFailure(StateFailureKind.UnknownOverwrite, targetId);
            }

            var guild = _guilds[channel.GuildId!.Value];
            var audit = PrepareOverwriteAuditUnderLock(guild, channel.Id, channel.Overwrites[index], after: null);
            PublishOverwritesUnderLock(guild, channel, channel.Overwrites.RemoveAt(index));
            RecordAuditUnderLock(audit);
            return true;
        }
    }

    // The access, the MANAGE_ROLES of the route in the channel, then the kind: a private channel has no overwrite, and a thread has those of
    // its parent only (ADR 0020, § 4).
    private StateResult<ChannelEntity> ResolveOverwrittenChannelUnderLock(StateCaller caller, ulong channelId)
    {
        var access = ResolveOperationChannelUnderLock(caller, channelId);
        if (!access.TryGetValue(out var channel))
        {
            return access.Failure;
        }

        if (channel.GuildId is null)
        {
            return new StateFailure(StateFailureKind.CannotExecuteInDm, channel.Id);
        }

        if (CheckChannelPermissionsUnderLock(caller, channel, RoutePermissions.ManageRoles) is { } refusal)
        {
            return refusal;
        }

        return channel.Thread is null ? channel : new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id);
    }

    /// <summary>
    /// Judges the target of an overwrite: a role of the guild, <c>@everyone</c> included, or a user of the fake, member or not. Without a
    /// kind, a role of the guild is a role. Call only under the lock.
    /// </summary>
    private StateResult<PermissionOverwriteValue> ResolveOverwriteTargetUnderLock(GuildEntity guild, PermissionOverwriteInput input)
    {
        var isRole = _roles.TryGetValue(input.TargetId, out var role) && role.GuildId == guild.Id;
        var kind = input.Kind ?? (isRole ? PermissionOverwriteKind.Role : PermissionOverwriteKind.Member);
        if (kind == PermissionOverwriteKind.Role && !isRole)
        {
            return new StateFailure(StateFailureKind.UnknownRole, input.TargetId);
        }

        if (kind == PermissionOverwriteKind.Member && !_users.ContainsKey(input.TargetId))
        {
            return new StateFailure(StateFailureKind.UnknownUser, input.TargetId);
        }

        return new PermissionOverwriteValue(input.TargetId, kind, input.Allow, input.Deny);
    }

    /// <summary>
    /// Reads the whole list a channel creation or update sends, in one pass, entry by entry: the target, then what the entry grants; the
    /// first refusal is returned (ADR 0019, § 5). Each entry is compared with the one <paramref name="stored"/> for its target, never with an
    /// earlier entry of the list; of a repeated target the last entry is the one written. Call only under the lock.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guild">The guild.</param>
    /// <param name="parent">The category the channel is in once written, or <see langword="null"/>.</param>
    /// <param name="stored">The list of the channel, or <see langword="null"/> when the channel does not exist yet.</param>
    /// <param name="inputs">The entries sent.</param>
    /// <param name="resourceId">The resource a refusal names.</param>
    private StateResult<ImmutableArray<PermissionOverwriteValue>> ReadOverwritesUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ChannelEntity? parent,
        ImmutableArray<PermissionOverwriteValue>? stored,
        EquatableArray<PermissionOverwriteInput> inputs,
        ulong resourceId
    )
    {
        var overwrites = new List<PermissionOverwriteValue>();
        foreach (var input in inputs)
        {
            var target = ResolveOverwriteTargetUnderLock(guild, input);
            if (!target.TryGetValue(out var overwrite))
            {
                return target.Failure;
            }

            if (CheckOverwriteGrantUnderLock(caller, guild, parent, stored, overwrite, resourceId) is { } refusal)
            {
                return refusal;
            }

            var index = overwrites.FindIndex(existing => existing.TargetId == overwrite.TargetId);
            if (index < 0)
            {
                overwrites.Add(overwrite);
            }
            else
            {
                overwrites[index] = overwrite;
            }
        }

        if (overwrites.Count > MaxChannelOverwrites)
        {
            return new StateFailure(StateFailureKind.MaxChannelOverwrites, resourceId);
        }

        return overwrites.ToImmutableArray();
    }

    /// <summary>
    /// "Grant only what you have" for one overwrite entry of the <see cref="StateCaller.Bot"/> caller (ADR 0019, § 5). Judged are the bits
    /// the entry allows or denies beyond the one stored for its target. An administrator or the owner may write any; so may a bot that one of
    /// the channel's stored overwrites (its own, that of one of its roles or of <c>@everyone</c>) allows <c>MANAGE_ROLES</c>. Otherwise the
    /// <c>MANAGE_ROLES</c> bit is refused, and the others must be held in the guild or in the parent category; the list of the channel itself
    /// is not part of that base. <paramref name="stored"/> is <see langword="null"/> at creation, where there is no such exception and the
    /// base is the guild alone. Call only under the lock.
    /// </summary>
    private StateFailure? CheckOverwriteGrantUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ChannelEntity? parent,
        ImmutableArray<PermissionOverwriteValue>? stored,
        PermissionOverwriteValue overwrite,
        ulong resourceId
    )
    {
        if (caller == StateCaller.Fixture)
        {
            return null;
        }

        var index = stored is { } list ? IndexOfTarget(list, overwrite.TargetId) : -1;
        var (oldAllow, oldDeny) = index < 0 ? (0UL, 0UL) : (stored!.Value[index].Allow, stored.Value[index].Deny);
        var granted = (overwrite.Allow & ~oldAllow) | (overwrite.Deny & ~oldDeny);
        if (granted == 0)
        {
            return null;
        }

        var bot = BotMemberUnderLock(guild);
        var inGuild = GuildPermissionsUnderLock(guild, bot);
        if ((inGuild & AdministratorPermission) != 0)
        {
            return null;
        }

        if (stored is { } current && current.Any(entry => (entry.Allow & ManageRolesPermission) != 0 && AppliesTo(entry, guild, bot)))
        {
            return null;
        }

        if ((granted & ManageRolesPermission) != 0)
        {
            return new StateFailure(StateFailureKind.MissingPermissions, resourceId);
        }

        // ADMINISTRATOR is not given by an overwrite: a category that allows it dispenses nobody.
        var held = parent is null ? inGuild : inGuild | (ChannelPermissionsUnderLock(guild, parent, bot) & ~AdministratorPermission);
        return CheckGrantedBits(caller, granted, held, resourceId);
    }

    // The entries of a whole list that replaces another: the overwrites added or modified, in the order of the new list, then those removed,
    // in the order of the old one (hypothesis, UR-244). Read before the list is written.
    private List<AuditDraft?> PrepareOverwriteListAuditUnderLock(
        GuildEntity guild,
        ulong channelId,
        ImmutableArray<PermissionOverwriteValue> stored,
        ImmutableArray<PermissionOverwriteValue> replacement
    )
    {
        var drafts = new List<AuditDraft?>();
        foreach (var overwrite in replacement)
        {
            var index = IndexOfTarget(stored, overwrite.TargetId);
            drafts.Add(PrepareOverwriteAuditUnderLock(guild, channelId, index < 0 ? null : stored[index], overwrite));
        }

        foreach (var removed in stored.Where(overwrite => IndexOfTarget(replacement, overwrite.TargetId) < 0))
        {
            drafts.Add(PrepareOverwriteAuditUnderLock(guild, channelId, removed, after: null));
        }

        return drafts;
    }

    /// <summary>
    /// The list a channel is born with when the creation sends none: a copy of its category's, or an empty one (ADR 0019, § 5). Call only
    /// under the lock.
    /// </summary>
    private ImmutableArray<PermissionOverwriteValue> InheritedOverwritesUnderLock(ulong? parentId) =>
        parentId is { } id ? _channels[id].Overwrites : [];

    /// <summary>
    /// The children of a category that are synchronised with it: those whose list equals its own, in creation order. Read before the list of
    /// the category is written. Empty for any other channel. Call only under the lock.
    /// </summary>
    private List<ChannelEntity> SyncedChildrenUnderLock(GuildEntity guild, ChannelEntity channel) =>
        channel.Kind == ChannelKind.GuildCategory
            ?
            [
                .. guild
                    .ChannelIds.Select(id => _channels[id])
                    .Where(child => child.ParentId == channel.Id && SameOverwrites(child.Overwrites, channel.Overwrites)),
            ]
            : [];

    // Writes the list of a channel, passes it on to its synchronised children, then publishes: the channel first, its children after.
    private void PublishOverwritesUnderLock(GuildEntity guild, ChannelEntity channel, ImmutableArray<PermissionOverwriteValue> overwrites)
    {
        var synced = SyncedChildrenUnderLock(guild, channel);
        channel.Overwrites = overwrites;
        Publish(new ChannelUpdated(NextChangeNumber(), channel.ToSnapshot()));
        PublishSyncedChildrenUnderLock(synced, overwrites);
    }

    // Gives the synchronised children the new list of their category and announces those whose list changes.
    private void PublishSyncedChildrenUnderLock(List<ChannelEntity> synced, ImmutableArray<PermissionOverwriteValue> overwrites)
    {
        foreach (var child in synced)
        {
            if (SameOverwrites(child.Overwrites, overwrites))
            {
                continue;
            }

            child.Overwrites = overwrites;
            Publish(new ChannelUpdated(NextChangeNumber(), child.ToSnapshot()));
        }
    }

    // A deleted role leaves every list of the guild, in the commit of its deletion; the overwrite of a member who leaves stays. Returns the
    // channels whose list changed, in creation order: the caller says whether they are announced.
    private List<ChannelEntity> RemoveRoleOverwritesUnderLock(GuildEntity guild, ulong roleId)
    {
        var changed = new List<ChannelEntity>();
        foreach (var channelId in guild.ChannelIds)
        {
            var channel = _channels[channelId];
            var index = IndexOfTarget(channel.Overwrites, roleId);
            if (index >= 0)
            {
                channel.Overwrites = channel.Overwrites.RemoveAt(index);
                changed.Add(channel);
            }
        }

        return changed;
    }

    private static int IndexOfTarget(ImmutableArray<PermissionOverwriteValue> overwrites, ulong targetId)
    {
        for (var index = 0; index < overwrites.Length; index++)
        {
            if (overwrites[index].TargetId == targetId)
            {
                return index;
            }
        }

        return -1;
    }

    // The same targets with the same bits, whatever the order.
    private static bool SameOverwrites(ImmutableArray<PermissionOverwriteValue> first, ImmutableArray<PermissionOverwriteValue> second) =>
        first.Length == second.Length && first.All(second.Contains);
}
