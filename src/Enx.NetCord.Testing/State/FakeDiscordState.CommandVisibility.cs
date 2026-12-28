using NetCord;

namespace Enx.NetCord.Testing.State;

// M2-11B: whether the invoking user sees a command usable where it is invoked: its age restriction, then the permissions of
// application-commands.mdx (« Permissions »), in the order of the flowchart of change-log.mdx (2022-11-17, images/new-permissions-flowchart.svg).
// The member's permissions come from FakeDiscordState.Permissions.cs alone. Rules, messages and hypotheses: docs/technical/interactions.md
// ("Visibilité pour l'invocateur").
internal sealed partial class FakeDiscordState
{
    private const int RolePermissionEntry = 1;
    private const int UserPermissionEntry = 2;
    private const int ChannelPermissionEntry = 3;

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
        if (command.Definition.Nsfw && !channel.Nsfw)
        {
            // An administrator is not exempt (hypothesis): the restriction is about the channel, not about a permission.
            return $"The {label} is age-restricted (nsfw) and the channel {channel.Id} is not: Discord does not show it there. "
                + "Invoke it in an age-restricted channel (SeededChannelOptions.Nsfw), or register the command without nsfw.";
        }

        var permissions = EffectivePermissionsUnderLock(guild, channel, member);
        if ((permissions & AdministratorPermission) != 0)
        {
            // "Members with the Administrator permission can use all commands"; the owner of the guild holds every permission.
            return null;
        }

        var hidden = $"The {label} is hidden from the user {member.UserId} in the channel {channel.Id} of the guild {guild.Id}: ";

        // The overwrites are those of an application installed in the guild (Server Settings > Integrations): an external one has none.
        var isInstalled = place.Owners.GuildInstall is not null;
        if (isInstalled)
        {
            var own = CommandPermissionEntriesUnderLock(guild.Id, command.Id);
            var shared = CommandPermissionEntriesUnderLock(guild.Id, _botId!.Value);
            if (FindChannelEntry(own, guild, channel) is { } ownChannel)
            {
                if (!ownChannel.Permission)
                {
                    return hidden + DeniedMessage(ownChannel, guild, command.Id, isApplication: false);
                }
            }
            else if (FindChannelEntry(shared, guild, channel) is { Permission: false } sharedChannel)
            {
                return hidden + DeniedMessage(sharedChannel, guild, _botId.Value, isApplication: true);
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

        var lacked = required & ~permissions;
        var (reason, remedy) = ExplainLackedPermissionsUnderLock(guild, channel, member, lacked);
        return $"{hidden}its default_member_permissions requires {(Permissions)required}, and the user lacks {(Permissions)lacked} there{reason}. "
            + remedy
            + allow;
    }

    /// <summary>
    /// Says what takes permissions away from a member in a channel, when it is not only that no role grants them, and how to give them back: a
    /// timeout, or the permission whose absence implies the others' (<see cref="EffectivePermissionsUnderLock"/>). Call only under the lock.
    /// </summary>
    private (string Reason, string Remedy) ExplainLackedPermissionsUnderLock(
        GuildEntity guild,
        ChannelEntity channel,
        MemberEntity member,
        ulong lacked
    )
    {
        var granted = RolePermissionsUnderLock(guild, member.RoleIds);
        var missing = lacked & ~granted;
        var isTimedOut = member.CommunicationDisabledUntil is { } until && until > ReadClock() && (lacked & ~TimedOutPermissions) != 0;

        // A timeout hides what the roles give: the implicit permissions are then judged on the roles, for the fix to be complete.
        var held = isTimedOut ? granted : ChannelPermissionsUnderLock(guild, channel, member);
        var isVoice = ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Voice;
        ulong? implied =
            (held & ViewChannelPermission) == 0 && (lacked & ~ViewChannelPermission) != 0 ? ViewChannelPermission
            : isVoice && (held & ConnectPermission) == 0 && (lacked & ~(ViewChannelPermission | ConnectPermission)) != 0 ? ConnectPermission
            : (held & (ulong)Permissions.SendMessages) == 0 && (lacked & PermissionsImpliedBySendMessages) != 0
                ? (ulong)Permissions.SendMessages
            : null;

        List<string> reasons = [];
        List<string> remedies = [];
        if (isTimedOut)
        {
            reasons.Add("they are in timeout");
            remedies.Add($"end their timeout with guild.SetMemberTimeout({member.UserId}, null)");
        }

        if (implied is { } bit)
        {
            reasons.Add($"they do not have {(Permissions)bit}, without which Discord ignores it");
            missing |= bit;
        }

        if (missing != 0)
        {
            remedies.Add($"give them a role with {(Permissions)missing}");
        }

        var remedy = string.Join(" and ", remedies);
        return (
            reasons.Count == 0 ? string.Empty : $", because {string.Join(" and ", reasons)}",
            char.ToUpperInvariant(remedy[0]) + remedy[1..]
        );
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
    private static string DeniedMessage(CommandPermissionEntry entry, GuildEntity guild, ulong targetId, bool isApplication)
    {
        var (target, remedy) = entry switch
        {
            { Type: UserPermissionEntry } => ("this user", "invoke it as another member"),
            { Type: RolePermissionEntry } when entry.Id == guild.Id => (
                "@everyone",
                "allow the user or one of their roles there, or invoke it as an administrator"
            ),
            { Type: RolePermissionEntry } => ($"their role {entry.Id}", "allow the user or another of their roles there"),
            _ when entry.Id == guild.Id - 1 => ("all channels", "allow this channel there"),
            _ => ("this channel", "invoke it in another channel"),
        };
        var owner = isApplication ? "the application (every command without an overwrite of its own)" : "the command";
        return $"the permissions of {owner} deny {target}. Change them with guild.SetCommandPermissions({targetId}, …), or {remedy}.";
    }
}
