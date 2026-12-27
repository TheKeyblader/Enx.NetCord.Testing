namespace Enx.NetCord.Testing.State;

// The single place where the state computes permissions (ADR 0007, § 2: "la fonction de calcul des permissions de l'état, unique").
// Channel overwrites join here with M4-REST-05.
internal sealed partial class FakeDiscordState
{
    /// <summary>Every permission Discord defines (bits 0 to 52, bit 47 unused): what an owner or an administrator holds.</summary>
    internal const ulong AllPermissions = ((1UL << 53) - 1) & ~(1UL << 47);

    /// <summary>
    /// The <c>app_permissions</c> of an interaction in a DM with the bot: <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE |
    /// USE_EXTERNAL_EMOJIS</c> (<c>receiving-and-responding.mdx</c>, interaction structure, note ***).
    /// </summary>
    internal const ulong BotDmPermissions = (1UL << 14) | (1UL << 15) | (1UL << 17) | (1UL << 18);

    /// <summary>
    /// The permissions of an interaction in a private channel other than the DM with the bot (a group DM, a DM between two users):
    /// <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE</c> (<c>receiving-and-responding.mdx</c>, interaction structure, note ***).
    /// </summary>
    internal const ulong PrivateChannelPermissions = (1UL << 14) | (1UL << 15) | (1UL << 17);

    /// <summary>
    /// The permissions a response uses in a guild: <c>EMBED_LINKS | ATTACH_FILES | MENTION_EVERYONE | USE_EXTERNAL_EMOJIS</c>. They limit the
    /// <c>app_permissions</c> that do not come from the bot user: the invoking user's when only their installation authorizes the interaction
    /// (ADR 0007, amendment 07D, § 2; hypothesis, UR-125), those of <c>@everyone</c> where the application is installed without its bot user
    /// (ADR 0004, amendment 04L, § 3).
    /// </summary>
    internal const ulong ResponsePermissions = (1UL << 14) | (1UL << 15) | (1UL << 17) | (1UL << 18);

    /// <summary>
    /// Computes the permissions an interaction carries. <c>User</c>: the invoking user's. <c>App</c>, the root <c>app_permissions</c>, follows the
    /// installations written in the interaction (ADR 0007, amendment 07D, § 2; ADR 0004, amendment 04L, § 3): in a guild, with a guild
    /// installation, the bot user's when it is a member, otherwise <see cref="InstalledApplicationPermissionsUnderLock"/>; with the user
    /// installation alone, the invoking user's, limited to <see cref="ResponsePermissions"/>. <c>ChannelApp</c>, the <c>app_permissions</c> of a
    /// partial channel: the bot user's permissions in the guild, <see langword="null"/> when it is not a member (<c>change-log.mdx</c>,
    /// 2026-07-16) and outside a guild; it never depends on the installations. In a private channel the first two are fixed: the DM
    /// with the bot has its own value (<see cref="IsBotDm"/>). Call only under the lock.
    /// </summary>
    private (ulong User, ulong App, ulong? ChannelApp) InvocationPermissionsUnderLock(
        ChannelEntity channel,
        GuildEntity? guild,
        MemberEntity? member,
        InteractionOwners owners,
        ulong botId
    )
    {
        if (guild is null || member is null)
        {
            var bits = IsBotDm(channel) ? BotDmPermissions : PrivateChannelPermissions;
            return (bits, bits, null);
        }

        var user = PermissionsUnderLock(guild, member);
        ulong? bot = _members.TryGetValue((guild.Id, botId), out var botMember) ? PermissionsUnderLock(guild, botMember) : null;
        var app = owners.GuildInstall is null ? user & ResponsePermissions : bot ?? InstalledApplicationPermissionsUnderLock(guild);
        return (user, app, bot);
    }

    /// <summary>
    /// Computes the permissions of an application installed in a guild without its bot user: those of <c>@everyone</c> (every one for an
    /// administrator), limited to what a response uses (<c>change-log.mdx</c>, 2022-06-29; ADR 0004, amendment 04L, § 3). The owner of the guild
    /// plays no part. Call only under the lock.
    /// </summary>
    private ulong InstalledApplicationPermissionsUnderLock(GuildEntity guild)
    {
        var everyone = _roles[guild.Id].Permissions;
        return ((everyone & AdministratorPermission) != 0 ? AllPermissions : everyone) & ResponsePermissions;
    }

    /// <summary>
    /// Computes the base permission bits of a member: the OR of <c>@everyone</c> and of their roles, with no implicit permission
    /// (owner, <c>ADMINISTRATOR</c>) and no channel overwrite. Call only under the lock.
    /// </summary>
    private ulong BasePermissionsUnderLock(GuildEntity guild, MemberEntity member) =>
        member
            .RoleIds.Append(guild.Id)
            .Aggregate(0UL, (bits, roleId) => _roles.TryGetValue(roleId, out var role) ? bits | role.Permissions : bits);

    /// <summary>
    /// Computes the permission bits a member holds in a guild, as an interaction reports them: every permission for the stored owner or
    /// an administrator, otherwise <see cref="BasePermissionsUnderLock"/>. Channel overwrites wait for M4-REST-05. Call only under the lock.
    /// </summary>
    private ulong PermissionsUnderLock(GuildEntity guild, MemberEntity member)
    {
        if (guild.OwnerId == member.UserId)
        {
            return AllPermissions;
        }

        var bits = BasePermissionsUnderLock(guild, member);
        return (bits & AdministratorPermission) != 0 ? AllPermissions : bits;
    }
}
