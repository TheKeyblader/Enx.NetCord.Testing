using System.Globalization;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Roles;

/// <summary>Projects detached roles into the Discord <c>GuildRoleResponse</c>, for the role routes and for the <c>roles</c> of a guild.</summary>
internal static class RoleWire
{
    /// <summary>Projects a role. <c>tags</c> (bot, integration and boost roles) are not modeled and stay absent; <c>flags</c> is always 0.</summary>
    /// <param name="role">The role.</param>
    /// <returns>The DTO.</returns>
    public static GuildRoleResponse ToRole(RoleSnapshot role) =>
        new()
        {
            Id = role.Id.ToString(CultureInfo.InvariantCulture),
            Name = role.Name,
            Permissions = role.Permissions.ToString(CultureInfo.InvariantCulture),
            Position = role.Position,
            Color = role.Color,
            Colors = new GuildRoleColorsResponse
            {
                PrimaryColor = role.Color,
                SecondaryColor = role.SecondaryColor,
                TertiaryColor = role.TertiaryColor,
            },
            Hoist = role.Hoist,
            Managed = role.Managed,
            Mentionable = role.Mentionable,
            Icon = role.IconHash,
            UnicodeEmoji = role.UnicodeEmoji,
            Flags = 0,
        };
}
