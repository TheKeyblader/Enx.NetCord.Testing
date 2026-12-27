using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord <c>GuildStickerResponse</c>. <c>user</c> is written by the sticker routes only, never in the stickers a guild object
/// carries (hypothesis, UR-081); there is no image field, the ID is the CDN key.
/// </summary>
internal sealed class GuildStickerResponse
{
    /// <summary>Gets the sticker ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the autocomplete tags.</summary>
    [JsonPropertyName("tags")]
    public required string Tags { get; init; }

    /// <summary>Gets the sticker type; always 2 (guild sticker).</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the format type: 1 PNG, 2 APNG, 3 Lottie, 4 GIF.</summary>
    [JsonPropertyName("format_type")]
    public required int FormatType { get; init; }

    /// <summary>Gets the description, <see langword="null"/> for none.</summary>
    [JsonPropertyName("description")]
    public required string? Description { get; init; }

    /// <summary>Gets whether the sticker can be used.</summary>
    [JsonPropertyName("available")]
    public required bool Available { get; init; }

    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the user who uploaded the sticker; absent from the stickers of a guild object.</summary>
    [JsonPropertyName("user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? User { get; init; }
}

/// <summary>The Discord <c>StickerPackCollectionResponse</c>; the fake has no sticker pack.</summary>
internal sealed class StickerPackCollectionResponse
{
    /// <summary>Gets the packs, always empty.</summary>
    [JsonPropertyName("sticker_packs")]
    public required List<StickerPackPlaceholder> StickerPacks { get; init; }
}

/// <summary>An element of <see cref="StickerPackCollectionResponse.StickerPacks"/>; no pack is modeled, so this shape never appears.</summary>
internal sealed class StickerPackPlaceholder
{
    /// <summary>Gets the pack ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }
}
