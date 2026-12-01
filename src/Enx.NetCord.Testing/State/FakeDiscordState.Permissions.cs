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
    /// Computes the base permission bits of a member: the OR of <c>@everyone</c> and of their roles, with no implicit permission
    /// (owner, <c>ADMINISTRATOR</c>) and no channel overwrite. Call only under the lock.
    /// </summary>
    private ulong BasePermissionsUnderLock(GuildEntity guild, MemberEntity member)
        => member.RoleIds
            .Append(guild.Id)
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
