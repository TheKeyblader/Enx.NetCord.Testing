using Enx.NetCord.Testing.Rest.Routes.Emojis;
using Enx.NetCord.Testing.Rest.Routes.Stickers;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The dispatches of the custom emojis and stickers of a guild (<c>gateway-events.mdx</c>, « Guild Emojis Update » and « Guild Stickers
/// Update »), under <c>GUILD_EXPRESSIONS</c>: <c>guild_id</c> and the <b>whole</b> list after the change, in creation order, empty once the last
/// one is deleted. The elements are those of the guild object, without <c>user</c> (hypothesis, UR-081). The emojis of the application have
/// no event, and a deleted role that leaves the <c>roles</c> of an emoji sends none (ADR 0017, § 3; hypothesis, UR-081).
/// </summary>
internal static class ExpressionDispatches
{
    /// <summary>The event of a guild whose emojis changed.</summary>
    public const string GuildEmojisUpdate = "GUILD_EMOJIS_UPDATE";

    /// <summary>The event of a guild whose stickers changed.</summary>
    public const string GuildStickersUpdate = "GUILD_STICKERS_UPDATE";

    /// <summary>Translates a created, changed or deleted guild emoji.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch EmojisUpdateOf(GuildEmojisUpdated updated)
    {
        var payload = new GuildEmojisUpdatePayload
        {
            GuildId = DispatchJson.Id(updated.GuildId),
            Emojis = [.. updated.Emojis.Select(emoji => EmojiWire.ToEmoji(emoji, withUser: false))],
        };
        return new(
            GuildEmojisUpdate,
            updated.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildEmojisUpdatePayload)
        );
    }

    /// <summary>Translates a created, changed or deleted sticker.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch StickersUpdateOf(GuildStickersUpdated updated)
    {
        var payload = new GuildStickersUpdatePayload
        {
            GuildId = DispatchJson.Id(updated.GuildId),
            Stickers = [.. updated.Stickers.Select(sticker => StickerWire.ToSticker(sticker, withUser: false))],
        };
        return new(
            GuildStickersUpdate,
            updated.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.GuildStickersUpdatePayload)
        );
    }
}
