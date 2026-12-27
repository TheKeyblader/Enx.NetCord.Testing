namespace Enx.NetCord.Testing.State;

/// <summary>
/// The <c>colors</c> object of a role request (<c>RoleColors</c>). <see cref="Primary"/> is <see langword="null"/> when the request did not
/// name it (the role keeps its primary color, or <c>0</c> for a new role); a secondary or tertiary color that is not named is cleared.
/// </summary>
/// <param name="Primary">The primary color, or <see langword="null"/> for unchanged.</param>
/// <param name="Secondary">The secondary color of a gradient, or <see langword="null"/> for none.</param>
/// <param name="Tertiary">The tertiary color of a holographic role, or <see langword="null"/> for none.</param>
internal sealed record RoleColorsValue(int? Primary, int? Secondary, int? Tertiary);

/// <summary>
/// A partial role update (<c>PATCH /guilds/{guild_id}/roles/{role_id}</c>). Every field of the route is optional and nullable: a
/// <see langword="null"/> scalar leaves the field as it is. <see cref="Colors"/> wins over the deprecated <see cref="Color"/>; <see cref="Icon"/>
/// and <see cref="UnicodeEmoji"/> are set, or cleared by a set <see cref="Change{T}"/> with a <see langword="null"/> value.
/// </summary>
internal sealed record UpdateRoleInput(
    ulong GuildId,
    ulong RoleId,
    string? Name = null,
    ulong? Permissions = null,
    int? Color = null,
    RoleColorsValue? Colors = null,
    bool? Hoist = null,
    bool? Mentionable = null,
    Change<string> Icon = default,
    Change<string> UnicodeEmoji = default
);

/// <summary>One entry of <c>PATCH /guilds/{guild_id}/roles</c>: a role and its new position (<see langword="null"/> for unchanged).</summary>
/// <param name="RoleId">The role.</param>
/// <param name="Position">The new position, or <see langword="null"/> for unchanged.</param>
internal sealed record RolePlacement(ulong RoleId, int? Position);
