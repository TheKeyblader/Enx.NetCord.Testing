using System.Globalization;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Stickers;

/// <summary>Projects detached stickers into the wire DTO shared by the sticker routes and the guild object.</summary>
internal static class StickerWire
{
    private const int GuildStickerType = 2;

    /// <summary>Projects a sticker.</summary>
    /// <param name="sticker">The sticker.</param>
    /// <param name="withUser">Whether to write <c>user</c>: the sticker routes do, the stickers a guild object carries do not.</param>
    /// <returns>The DTO.</returns>
    public static GuildStickerResponse ToSticker(StickerSnapshot sticker, bool withUser) =>
        new()
        {
            Id = sticker.Id.ToString(CultureInfo.InvariantCulture),
            Name = sticker.Name,
            Tags = sticker.Tags,
            Type = GuildStickerType,
            FormatType = sticker.Format,
            Description = sticker.Description,
            Available = sticker.Available,
            GuildId = sticker.GuildId.ToString(CultureInfo.InvariantCulture),
            User = withUser ? UserWire.ToUser(sticker.Creator) : null,
        };
}
