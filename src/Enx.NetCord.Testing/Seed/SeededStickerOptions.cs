using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded guild sticker.</summary>
public sealed class SeededStickerOptions
{
    /// <summary>Gets the description: empty, or 2 to 100 characters.</summary>
    public string Description { get; init; } = "";

    /// <summary>Gets the suggestion tags (1 to 200 characters), or <see langword="null"/> to use the sticker name.</summary>
    public string? Tags { get; init; }

    /// <summary>Gets the image format.</summary>
    /// <remarks>Lottie is accepted by the seed, although the bot cannot upload it.</remarks>
    public StickerFormat Format { get; init; } = StickerFormat.Png;

    /// <summary>Gets the user who uploaded the sticker, or <see langword="null"/> for the guild owner.</summary>
    /// <remarks>Any user of the fake, member of the guild or not.</remarks>
    public ulong? CreatorId { get; init; }

    /// <summary>Gets whether the sticker can be used; <see langword="false"/> mimics a guild that lost Server Boosts.</summary>
    public bool Available { get; init; } = true;
}
