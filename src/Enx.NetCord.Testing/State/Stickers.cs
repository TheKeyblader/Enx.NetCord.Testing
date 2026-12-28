namespace Enx.NetCord.Testing.State;

// The guild stickers (ADR 0017): the entity, its detached value, the fact and the inputs. The operations are in
// FakeDiscordState.Stickers.cs.

/// <summary>The bounds of a guild sticker, shared by every writer of one (<c>sticker.mdx</c> and the spec).</summary>
internal static class StickerRules
{
    internal const int MinNameLength = 2;
    internal const int MaxNameLength = 30;
    internal const int MinDescriptionLength = 2;
    internal const int MaxDescriptionLength = 100;
    internal const int MinTagsLength = 1;
    internal const int MaxTagsLength = 200;

    /// <summary>The largest sticker file, in bytes: 512 KiB (<c>sticker.mdx</c>).</summary>
    internal const int MaxFileSize = 512 * 1024;

    // The values of Discord's sticker format types.
    internal const int Png = 1;
    internal const int APng = 2;
    internal const int Lottie = 3;
    internal const int Gif = 4;
}

/// <summary>A sticker of a guild. No image is kept: the object has no image field, the ID is the CDN key.</summary>
internal sealed class StickerEntity(ulong id, ulong guildId, ulong creatorId, long ordinal)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong CreatorId { get; } = creatorId;
    internal long Ordinal { get; } = ordinal;
    internal required string Name { get; set; }

    // Kept as received: an empty description stays empty, none stays null.
    internal string? Description { get; set; }
    internal required string Tags { get; set; }

    // One of the StickerRules formats.
    internal required int Format { get; init; }

    // False mimics a guild that lost Server Boosts.
    internal bool Available { get; init; } = true;

    internal StickerSnapshot ToSnapshot(UserSnapshot creator) =>
        new(Id, GuildId, Name, Description, Tags, Format, Available, creator, Ordinal);
}

/// <summary>A detached guild sticker. It carries its creator so that a fact is enough for a dispatch.</summary>
/// <param name="Id">The sticker ID.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description, <see langword="null"/> for none.</param>
/// <param name="Tags">The autocomplete tags.</param>
/// <param name="Format">The Discord format type: 1 PNG, 2 APNG, 3 Lottie, 4 GIF.</param>
/// <param name="Available">Whether it can be used.</param>
/// <param name="Creator">The user who uploaded it.</param>
/// <param name="Ordinal">The internal creation order.</param>
internal sealed record StickerSnapshot(
    ulong Id,
    ulong GuildId,
    string Name,
    string? Description,
    string Tags,
    int Format,
    bool Available,
    UserSnapshot Creator,
    long Ordinal
)
{
    /// <summary>Gets whether the reader may not see <see cref="Creator"/>: a read of the bot without the permission for it.</summary>
    internal bool CreatorHidden { get; init; }
}

/// <summary>
/// The stickers of a guild changed (the Gateway turns it into <c>GUILD_STICKERS_UPDATE</c>): every sticker of the guild after
/// the commit, by creation order.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Stickers">All its stickers after the commit.</param>
internal sealed record GuildStickersUpdated(long Number, ulong GuildId, EquatableArray<StickerSnapshot> Stickers) : StateChange(Number);

/// <summary>A new guild sticker.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="Name">The name, already judged by the writer.</param>
/// <param name="Description">The description, <see langword="null"/> for none.</param>
/// <param name="Tags">The autocomplete tags.</param>
/// <param name="Format">The Discord format type.</param>
/// <param name="Id">An explicit ID, or <see langword="null"/>.</param>
/// <param name="CreatorId">The uploader, or <see langword="null"/> for the guild owner.</param>
/// <param name="Available">Whether it can be used.</param>
internal sealed record CreateGuildStickerInput(
    ulong GuildId,
    string Name,
    string? Description,
    string Tags,
    int Format,
    ulong? Id = null,
    ulong? CreatorId = null,
    bool Available = true
);

/// <summary>A change of a guild sticker; what is not sent stays.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="StickerId">The sticker.</param>
/// <param name="Name">The new name, or <see langword="null"/> to keep it.</param>
/// <param name="Description">The new description (<see langword="null"/> removes it) when set.</param>
/// <param name="Tags">The new tags, or <see langword="null"/> to keep them.</param>
internal sealed record UpdateGuildStickerInput(
    ulong GuildId,
    ulong StickerId,
    string? Name = null,
    Change<string> Description = default,
    string? Tags = null
);
