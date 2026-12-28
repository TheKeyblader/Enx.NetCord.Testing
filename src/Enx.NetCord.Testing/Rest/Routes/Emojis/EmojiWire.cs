using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Emojis;

/// <summary>Projects detached emojis into the wire DTO shared by the emoji routes and the guild object.</summary>
internal static class EmojiWire
{
    /// <summary>Projects an emoji.</summary>
    /// <param name="emoji">The emoji.</param>
    /// <param name="withUser">
    /// Whether to write <c>user</c>: the emoji routes do, the emojis a guild object carries do not. It is left out too when the state
    /// hides the creator from the bot (<see cref="EmojiSnapshot.CreatorHidden"/>).
    /// </param>
    /// <returns>The DTO.</returns>
    public static EmojiResponse ToEmoji(EmojiSnapshot emoji, bool withUser) =>
        new()
        {
            Id = emoji.Id.ToString(CultureInfo.InvariantCulture),
            Name = emoji.Name,
            Roles = [.. emoji.RoleIds.Select(id => id.ToString(CultureInfo.InvariantCulture))],
            RequireColons = true,
            Managed = false,
            Animated = emoji.Animated,
            Available = emoji.Available,
            User = withUser && !emoji.CreatorHidden ? UserWire.ToUser(emoji.Creator) : null,
        };
}
