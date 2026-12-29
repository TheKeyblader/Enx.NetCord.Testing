using NetCord;

namespace Enx.NetCord.Testing.State;

// M2-11B, M2-11C: whether the invoking user can use a command usable where it is invoked: its age restriction, what any command needs of them
// (USE_APPLICATION_COMMANDS, SEND_MESSAGES), then the permissions of
// application-commands.mdx (« Permissions »), in the order of the flowchart of change-log.mdx (2022-11-17, images/new-permissions-flowchart.svg).
// The member's permissions come from FakeDiscordState.Permissions.cs alone. Rules, messages and hypotheses: docs/technical/interactions.md
// ("Visibilité pour l'invocateur").
internal sealed partial class FakeDiscordState
{
    private const int RolePermissionEntry = 1;
    private const int UserPermissionEntry = 2;
    private const int ChannelPermissionEntry = 3;

    /// <summary>
    /// What a member needs to use any command of an application installed in the guild (M2-11C): <c>USE_APPLICATION_COMMANDS</c>
    /// (<c>permissions.mdx</c>) and <c>SEND_MESSAGES</c> (documented for user commands; for the others, the answer of a Discord maintainer in
    /// discord-api-docs discussion 5097, to confirm: UR-211).
    /// </summary>
    private const ulong InstalledCommandPermissions = (ulong)(Permissions.UseApplicationCommands | Permissions.SendMessages);

    /// <summary>
    /// Says why Discord does not show the invoking user a command that is usable in the place, and how to fix the test, or returns
    /// <see langword="null"/> when they see it. Outside a guild nothing hides a command: permissions are those of a guild, and an age-restricted
    /// command is usable in a DM (the user is assumed to be an adult who enabled them). Call only under the lock.
    /// </summary>
    /// <param name="command">The command, usable in the place.</param>
    /// <param name="channel">The channel the command is invoked in.</param>
    /// <param name="guild">The channel's guild, or <see langword="null"/> in a private channel.</param>
    /// <param name="member">The invoking member, or <see langword="null"/> in a private channel.</param>
    /// <param name="place">The context and the installations of the channel and the request.</param>
    private string? HiddenCommandMessageUnderLock(
        CommandEntity command,
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? member,
        InteractionPlace place
    )
    {
        if (guild is null || member is null)
        {
            return null;
        }

        var label = CommandLabel(command.Definition.Type, command.Definition.Name);

        // A thread takes the age restriction, the overwrites and the command permissions of its parent channel (threads.mdx;
        // application-commands.mdx, « Permissions »).
        var configured = OverwrittenChannelUnderLock(channel);
        if (command.Definition.Nsfw && !configured.Nsfw)
        {
            var unrestricted = channel.Thread is null
                ? $"channel {channel.Id}"
                : $"parent channel {configured.Id} of the thread {channel.Id}";

            // An administrator is not exempt (hypothesis): the restriction is about the channel, not about a permission.
            return $"The {label} is age-restricted (nsfw) and the {unrestricted} is not: Discord does not show it there. "
                + "Invoke it in an age-restricted channel (SeededChannelOptions.Nsfw), or register the command without nsfw.";
        }

        // "Members with the Administrator permission can use all commands"; the owner of the guild holds every permission. The
        // permission is of the guild: the bit an overwrite of the channel allows makes nobody an administrator.
        if (IsOwnerOrAdministrator(guild, member))
        {
            return null;
        }

        var permissions = EffectivePermissionsUnderLock(guild, channel, member) & ~AdministratorPermission;

        if (UninvocableCommandMessageUnderLock(command.Definition.Type, label, channel, guild, member, place) is { } uninvocable)
        {
            return uninvocable;
        }

        var hidden = $"The {label} is hidden from the user {member.UserId} in the channel {channel.Id} of the guild {guild.Id}: ";

        // The overwrites are those of an application installed in the guild (Server Settings > Integrations): an external one has none.
        var isInstalled = place.Owners.GuildInstall is not null;
        if (isInstalled)
        {
            var own = CommandPermissionEntriesUnderLock(guild.Id, command.Id);
            var shared = CommandPermissionEntriesUnderLock(guild.Id, _botId!.Value);
            var inThread = channel.Thread is not null;
            if (FindChannelEntry(own, guild, configured) is { } ownChannel)
            {
                if (!ownChannel.Permission)
                {
                    return hidden + DeniedMessage(ownChannel, guild, command.Id, isApplication: false, inThread);
                }
            }
            else if (FindChannelEntry(shared, guild, configured) is { Permission: false } sharedChannel)
            {
                return hidden + DeniedMessage(sharedChannel, guild, _botId.Value, isApplication: true, inThread);
            }

            if (FindMemberEntry(own, guild, member) is { } ownMember)
            {
                // The command's own overwrite decides alone: neither the application's nor default_member_permissions is read.
                return ownMember.Permission ? null : hidden + DeniedMessage(ownMember, guild, command.Id, isApplication: false);
            }

            if (FindMemberEntry(shared, guild, member) is { Permission: false } sharedMember)
            {
                return hidden + DeniedMessage(sharedMember, guild, _botId.Value, isApplication: true);
            }
        }

        if (command.Definition.DefaultMemberPermissions is not { } required || (required != 0 && (permissions & required) == required))
        {
            return null;
        }

        var allow = isInstalled
            ? $", or allow them, one of their roles or @everyone with guild.SetCommandPermissions({command.Id}, …)."
            : ". The application is not installed in the guild: no command permission of the guild applies to it.";
        if (required == 0)
        {
            return $"{hidden}its default_member_permissions is \"0\", which hides it from everyone but the administrators. Invoke it as one{allow}";
        }

        var lacked = LackedInChannel(channel, required & ~permissions);
        var (reason, remedy) = ExplainLackedPermissionsUnderLock(guild, channel, member, lacked);
        return $"{hidden}its default_member_permissions requires {(Permissions)required}, and the user lacks {(Permissions)lacked} there{reason}. "
            + remedy
            + allow;
    }

    /// <summary>
    /// Says why the invoking user can use no command of this type in the channel, whatever its definition, and how to fix the test, or returns
    /// <see langword="null"/> (M2-11C). Applies to an ad hoc command too. Where the application is installed, every command needs
    /// <c>USE_APPLICATION_COMMANDS</c> and <c>SEND_MESSAGES</c>; elsewhere, the commands of an application the user installed stay usable, with
    /// ephemeral responses (<see cref="ForcesEphemeralUnderLock"/>), except a user command, which always needs <c>SEND_MESSAGES</c>
    /// (<c>application-commands.mdx</c>, « User Commands »; for such an application, <c>application.mdx</c> diverges: to confirm, UR-211). The
    /// owner and the administrators hold both. A private thread the user does not see takes none of their commands, wherever the application is
    /// installed (<c>threads.mdx</c>, « Private Threads »: only its members and those who have <c>MANAGE_THREADS</c> view it). Call only under
    /// the lock.
    /// </summary>
    /// <param name="type">The command type (1, 2 or 3).</param>
    /// <param name="label">The command, as messages name it.</param>
    /// <param name="channel">The channel the command is invoked in.</param>
    /// <param name="guild">The channel's guild, or <see langword="null"/> in a private channel.</param>
    /// <param name="member">The invoking member, or <see langword="null"/> in a private channel.</param>
    /// <param name="place">The context and the installations of the channel and the request.</param>
    private string? UninvocableCommandMessageUnderLock(
        int type,
        string label,
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? member,
        InteractionPlace place
    )
    {
        if (guild is null || member is null)
        {
            return null;
        }

        var (required, rule) =
            place.Owners.GuildInstall is not null
                ? (
                    InstalledCommandPermissions,
                    "a command of an application installed in the guild needs UseApplicationCommands and SendMessages"
                )
            : type == CommandType.User ? ((ulong)Permissions.SendMessages, "a user command needs SendMessages")
            : (0UL, string.Empty);
        var lacked = required & ~EffectivePermissionsUnderLock(guild, channel, member);
        if (lacked == 0)
        {
            // Said last: a thread is not seen either without VIEW_CHANNEL in its parent, which the permissions above explain.
            return IsOutOfPrivateThreadUnderLock(guild, channel, member)
                ? $"The {label} cannot be invoked by the user {member.UserId} in the private thread {channel.Id} of the guild {guild.Id}: they are not "
                    + $"in it and lack ManageThreads in its parent channel {channel.ParentId}, so Discord does not show it to them. Add them with "
                    + $"thread.AddMember({member.UserId}), or give them a role with ManageThreads."
                : null;
        }

        var denied =
            type == CommandType.User && (lacked & (ulong)Permissions.SendMessages) != 0
                ? " (Discord answers them \"Permission Denied\")"
                : string.Empty;
        var named = LackedInChannel(channel, lacked);
        if (named != lacked)
        {
            rule += " (in a thread, SendMessagesInThreads stands for SendMessages)";
            lacked = named;
        }

        var (reason, remedy) = ExplainLackedPermissionsUnderLock(guild, channel, member, lacked);
        return $"The {label} cannot be invoked by the user {member.UserId} in the channel {channel.Id} of the guild {guild.Id}{denied}: {rule}, and "
            + $"the user lacks {(Permissions)lacked} there{reason}. {remedy}, or invoke it as an administrator.";
    }

    /// <summary>
    /// Names what a member lacks by the permission to grant: in a thread, <c>SEND_MESSAGES_IN_THREADS</c> stands for <c>SEND_MESSAGES</c>
    /// (<see cref="EffectivePermissionsUnderLock"/>).
    /// </summary>
    private static ulong LackedInChannel(ChannelEntity channel, ulong lacked) =>
        channel.Thread is not null && (lacked & (ulong)Permissions.SendMessages) != 0
            ? (lacked & ~(ulong)Permissions.SendMessages) | (ulong)Permissions.SendMessagesInThreads
            : lacked;

    /// <summary>
    /// Says what takes permissions away from a member in a channel, when it is not only that no role grants them, and how to give them back: a
    /// timeout, the permissions whose absence implies the others' (<see cref="EffectivePermissionsUnderLock"/>), the overwrites of the channel,
    /// those of its parent for a thread. <paramref name="lacked"/> is named as in the channel (<see cref="LackedInChannel"/>). Following the
    /// whole remedy is enough. Call only under the lock.
    /// </summary>
    private (string Reason, string Remedy) ExplainLackedPermissionsUnderLock(
        GuildEntity guild,
        ChannelEntity channel,
        MemberEntity member,
        ulong lacked
    )
    {
        var isTimedOut = member.CommunicationDisabledUntil is { } until && until > ReadClock() && (lacked & ~TimedOutPermissions) != 0;

        // What the member would hold in the channel once their timeout ends, for the fix to be complete. The copy never joins the state.
        var freed = new MemberEntity(member.GuildId, member.UserId, member.JoinedAt, member.Ordinal);
        freed.RoleIds.AddRange(member.RoleIds);
        // ADMINISTRATOR is of the guild: what an overwrite says of it counts for nothing.
        var held = ChannelPermissionsUnderLock(guild, channel, freed) & ~AdministratorPermission;
        var implied = (lacked & ~ViewChannelPermission) != 0 ? ViewChannelPermission : 0;
        if (ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Voice && (lacked & ~(ViewChannelPermission | ConnectPermission)) != 0)
        {
            implied |= ConnectPermission;
        }

        if ((lacked & PermissionsImpliedBySendMessages) != 0)
        {
            implied |= LackedInChannel(channel, (ulong)Permissions.SendMessages);
        }

        implied &= ~held;

        List<string> reasons = [];
        List<string> remedies = [];
        if (isTimedOut)
        {
            reasons.Add("they are in timeout");
            remedies.Add($"end their timeout with guild.SetMemberTimeout({member.UserId}, null)");
        }

        if (implied != 0)
        {
            reasons.Add($"they do not have {(Permissions)implied}, without which Discord ignores {(ulong.IsPow2(lacked) ? "it" : "them")}");
        }

        // The levels of ChannelPermissionsUnderLock: @everyone, the roles together, the member. What a level allows, no lower one takes back.
        var wanted = (lacked | implied) & ~held;
        var overwritten = OverwrittenChannelUnderLock(channel);
        var place = channel.Thread is null ? $"channel {channel.Id}" : $"parent channel {overwritten.Id}";
        var overwrites = overwritten.Overwrites.Where(overwrite => AppliesTo(overwrite, guild, member)).ToList();
        ulong everyoneAllow = 0;
        ulong roleAllow = 0;
        foreach (var overwrite in overwrites.Where(overwrite => overwrite.Kind == PermissionOverwriteKind.Role))
        {
            if (overwrite.TargetId == guild.Id)
            {
                everyoneAllow = overwrite.Allow;
            }
            else
            {
                roleAllow |= overwrite.Allow;
            }
        }

        // A role only helps for what neither a role nor an overwrite under a denial already grants.
        var granted = RolePermissionsUnderLock(guild, member.RoleIds) | ((everyoneAllow | roleAllow) & ~AdministratorPermission);
        if ((wanted & ~granted) is not 0 and var missing)
        {
            remedies.Add($"give them a role with {(Permissions)missing}");
        }

        foreach (var overwrite in overwrites)
        {
            // A denial counts unless its own level, or a higher one, allows the permission again.
            var allowedAgain = overwrite.Kind == PermissionOverwriteKind.Member ? overwrite.Allow : overwrite.Allow | roleAllow;
            if ((wanted & overwrite.Deny & ~allowedAgain & ~AdministratorPermission) is not 0 and var denied)
            {
                var target =
                    overwrite.Kind == PermissionOverwriteKind.Member ? "their own overwrite"
                    : overwrite.TargetId == guild.Id ? "the overwrite of @everyone"
                    : $"the overwrite of their role {overwrite.TargetId}";
                reasons.Add($"{target} in the {place} denies {(Permissions)denied}");
                remedies.Add($"call {LiftingCall(overwrite, denied)} on the {place}");
            }
        }

        // Every way a permission is lacked has its remedy above; should one be missing, the message still says what to give.
        if (remedies.Count == 0)
        {
            remedies.Add($"give them {(Permissions)lacked} in the {place}");
        }

        var remedy = string.Join(" and ", remedies);
        return (
            reasons.Count == 0 ? string.Empty : $", because {string.Join(" and ", reasons)}",
            char.ToUpperInvariant(remedy[0]) + remedy[1..]
        );
    }

    /// <summary>
    /// The call on the handle of a channel that makes an overwrite stop denying permissions and keeps the rest of it: the whole overwrite is
    /// replaced, or removed when nothing is left.
    /// </summary>
    private static string LiftingCall(PermissionOverwriteValue overwrite, ulong denied)
    {
        var deny = overwrite.Deny & ~denied;
        if ((overwrite.Allow | deny) == 0)
        {
            return $"RemovePermissionOverwrite({overwrite.TargetId})";
        }

        var allowed = overwrite.Allow == 0 ? string.Empty : $", allow: {PermissionsExpression(overwrite.Allow)}";
        var refused = deny == 0 ? string.Empty : $", deny: {PermissionsExpression(deny)}";
        return $"SetPermissionOverwrite({overwrite.TargetId}{allowed}{refused})";
    }

    /// <summary>Writes permissions as C#: their names, or the number when one has no name.</summary>
    private static string PermissionsExpression(ulong bits)
    {
        var names = ((Permissions)bits).ToString();
        return char.IsAsciiDigit(names[0])
            ? $"(Permissions){bits}"
            : string.Join(" | ", names.Split(", ").Select(name => $"{nameof(Permissions)}.{name}"));
    }

    private EquatableArray<CommandPermissionEntry> CommandPermissionEntriesUnderLock(ulong guildId, ulong commandId) =>
        _commandPermissions.TryGetValue((guildId, commandId), out var stored) ? stored.Permissions : default;

    /// <summary>The overwrite that decides for a channel: its own, otherwise the one of all channels (the guild ID minus one).</summary>
    private static CommandPermissionEntry? FindChannelEntry(
        EquatableArray<CommandPermissionEntry> entries,
        GuildEntity guild,
        ChannelEntity channel
    ) => FindEntry(entries, ChannelPermissionEntry, channel.Id) ?? FindEntry(entries, ChannelPermissionEntry, guild.Id - 1);

    /// <summary>
    /// The overwrite that decides for a member: their own, otherwise one of their roles' (one that allows is enough), otherwise the one of
    /// <c>@everyone</c> (the guild ID).
    /// </summary>
    private static CommandPermissionEntry? FindMemberEntry(
        EquatableArray<CommandPermissionEntry> entries,
        GuildEntity guild,
        MemberEntity member
    )
    {
        if (FindEntry(entries, UserPermissionEntry, member.UserId) is { } user)
        {
            return user;
        }

        CommandPermissionEntry? denied = null;
        foreach (var entry in entries.Items)
        {
            if (entry.Type == RolePermissionEntry && member.RoleIds.Contains(entry.Id))
            {
                if (entry.Permission)
                {
                    return entry;
                }

                denied ??= entry;
            }
        }

        return denied ?? FindEntry(entries, RolePermissionEntry, guild.Id);
    }

    private static CommandPermissionEntry? FindEntry(EquatableArray<CommandPermissionEntry> entries, int type, ulong id)
    {
        foreach (var entry in entries.Items)
        {
            if (entry.Type == type && entry.Id == id)
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>The end of the message of an overwrite that denies: which one, of what, and the call that changes it.</summary>
    private static string DeniedMessage(
        CommandPermissionEntry entry,
        GuildEntity guild,
        ulong targetId,
        bool isApplication,
        bool inThread = false
    )
    {
        var (target, remedy) = entry switch
        {
            { Type: UserPermissionEntry } => ("this user", "invoke it as another member"),
            { Type: RolePermissionEntry } when entry.Id == guild.Id => (
                "@everyone",
                "allow the user or one of their roles there, or invoke it as an administrator"
            ),
            { Type: RolePermissionEntry } => ($"their role {entry.Id}", "allow the user or another of their roles there"),
            _ when entry.Id == guild.Id - 1 => ("all channels", inThread ? "allow its parent channel there" : "allow this channel there"),
            { Type: ChannelPermissionEntry } when inThread => ("the parent channel of the thread", "invoke it elsewhere"),
            _ => ("this channel", "invoke it in another channel"),
        };
        var owner = isApplication ? "the application (every command without an overwrite of its own)" : "the command";
        return $"the permissions of {owner} deny {target}. Change them with guild.SetCommandPermissions({targetId}, …), or {remedy}.";
    }
}
