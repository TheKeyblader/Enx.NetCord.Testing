using System.Globalization;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Roles;

/// <summary>Projects detached roles into the Discord <c>GuildRoleResponse</c>, for the role routes and for the <c>roles</c> of a guild.</summary>
internal static class RoleWire
{
    /// <summary>
    /// Projects a role. <c>tags</c> is written for a bot's managed role only (the integration and boost tags are not modeled); <c>flags</c> is
    /// always 0.
    /// </summary>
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
            Colors = ToColors(role.Color, role.SecondaryColor, role.TertiaryColor),
            Hoist = role.Hoist,
            Managed = role.Managed,
            Mentionable = role.Mentionable,
            Icon = role.IconHash,
            UnicodeEmoji = role.UnicodeEmoji,
            Flags = 0,
            Tags = role.BotId is { } botId ? new GuildRoleTagsResponse { BotId = botId.ToString(CultureInfo.InvariantCulture) } : null,
        };

    /// <summary>Projects the <c>colors</c> object of a role.</summary>
    public static GuildRoleColorsResponse ToColors(int primary, int? secondary, int? tertiary) =>
        new()
        {
            PrimaryColor = primary,
            SecondaryColor = secondary,
            TertiaryColor = tertiary,
        };
}
