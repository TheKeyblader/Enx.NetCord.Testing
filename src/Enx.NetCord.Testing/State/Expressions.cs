using System.Text.RegularExpressions;

namespace Enx.NetCord.Testing.State;

// The custom emojis (ADR 0017): the entity, its detached value, the facts and the inputs. The operations are in
// FakeDiscordState.Emojis.cs.

/// <summary>
/// The bounds of a custom emoji name, shared by every writer of one: the length is the spec's, the character set is a
/// hypothesis (UR-078).
/// </summary>
internal static partial class EmojiRules
{
    internal const int MinNameLength = 2;
    internal const int MaxNameLength = 32;

    /// <summary>The largest emoji image, in bytes once decoded: 256 KiB (<c>emoji.mdx</c>).</summary>
    internal const int MaxImageSize = 256 * 1024;

    /// <summary>Whether a character may be part of a custom emoji name (and of the <c>name</c> of <c>name:id</c>).</summary>
    internal static bool IsNameCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    /// <summary>
    /// A custom emoji written in a text, <c>&lt;:name:id&gt;</c> or <c>&lt;a:name:id&gt;</c> (<c>reference.mdx</c>, "Message Formatting"):
    /// the name has the characters of <see cref="IsNameCharacter"/> and the lengths above.
    /// </summary>
    [GeneratedRegex("<a?:(?<name>[A-Za-z0-9_]{2,32}):(?<id>[0-9]+)>", RegexOptions.CultureInvariant)]
    internal static partial Regex TextPattern();
}

/// <summary>
/// A custom emoji, owned by a guild or by the fake's application, exactly one of the two. Its ID is unique across both
/// owners, which is how a reaction finds it. No image is kept: the object has no image field, the ID is the CDN key.
/// </summary>
internal sealed class EmojiEntity(ulong id, string name, ulong creatorId, long ordinal)
{
    internal ulong Id { get; } = id;
    internal long Ordinal { get; } = ordinal;
    internal string Name { get; set; } = name;
    internal ulong CreatorId { get; } = creatorId;

    // The owner: exactly one of the two is set.
    internal ulong? GuildId { get; init; }
    internal ulong? ApplicationId { get; init; }

    // The roles allowed to use a guild emoji, without duplicates, in the order given; always empty for an application emoji.
    internal List<ulong> RoleIds { get; } = [];
    internal bool Animated { get; init; }

    // False mimics a guild that lost Server Boosts; always true for an application emoji.
    internal bool Available { get; init; } = true;

    internal EmojiSnapshot ToSnapshot(UserSnapshot creator) =>
        new(Id, Name, GuildId, ApplicationId, creator, EquatableArray<ulong>.From(RoleIds), Animated, Available, Ordinal);
}

/// <summary>A detached custom emoji. It carries its creator so that a fact is enough for a dispatch.</summary>
/// <param name="Id">The emoji ID.</param>
/// <param name="Name">The name.</param>
/// <param name="GuildId">The owning guild, or <see langword="null"/> for an application emoji.</param>
/// <param name="ApplicationId">The owning application, or <see langword="null"/> for a guild emoji.</param>
/// <param name="Creator">The user who uploaded it.</param>
/// <param name="RoleIds">The roles allowed to use it.</param>
/// <param name="Animated">Whether it is animated.</param>
/// <param name="Available">Whether it can be used.</param>
/// <param name="Ordinal">The internal creation order.</param>
internal sealed record EmojiSnapshot(
    ulong Id,
    string Name,
    ulong? GuildId,
    ulong? ApplicationId,
    UserSnapshot Creator,
    EquatableArray<ulong> RoleIds,
    bool Animated,
    bool Available,
    long Ordinal
)
{
    /// <summary>Gets whether the reader may not see <see cref="Creator"/>: a read of the bot without the permission for it.</summary>
    internal bool CreatorHidden { get; init; }
}

/// <summary>
/// The emojis of a guild changed (the Gateway turns it into <c>GUILD_EMOJIS_UPDATE</c>): every emoji of the guild after
/// the commit, by creation order, as Discord sends them.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Emojis">All its emojis after the commit.</param>
internal sealed record GuildEmojisUpdated(long Number, ulong GuildId, EquatableArray<EmojiSnapshot> Emojis) : StateChange(Number);

/// <summary>The emojis of the application changed. Discord has no Gateway event for it: the fact is internal.</summary>
/// <param name="Number">The change number.</param>
/// <param name="ApplicationId">The application.</param>
/// <param name="Emojis">All its emojis after the commit.</param>
internal sealed record ApplicationEmojisUpdated(long Number, ulong ApplicationId, EquatableArray<EmojiSnapshot> Emojis)
    : StateChange(Number);

/// <summary>A new guild emoji.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="Name">The name, already judged by the writer.</param>
/// <param name="Id">An explicit ID, or <see langword="null"/>.</param>
/// <param name="CreatorId">The uploader, or <see langword="null"/> for the guild owner.</param>
/// <param name="RoleIds">The roles allowed to use it, or <see langword="null"/> for none.</param>
/// <param name="Animated">Whether it is animated.</param>
/// <param name="Available">Whether it can be used.</param>
internal sealed record CreateGuildEmojiInput(
    ulong GuildId,
    string Name,
    ulong? Id = null,
    ulong? CreatorId = null,
    IReadOnlyList<ulong>? RoleIds = null,
    bool Animated = false,
    bool Available = true
);

/// <summary>A new application emoji.</summary>
/// <param name="ApplicationId">The application, which must be the bot's.</param>
/// <param name="Name">The name, already judged by the writer.</param>
/// <param name="Id">An explicit ID, or <see langword="null"/>.</param>
/// <param name="CreatorId">The uploader, or <see langword="null"/> for the bot.</param>
/// <param name="Animated">Whether it is animated.</param>
internal sealed record CreateApplicationEmojiInput(
    ulong ApplicationId,
    string Name,
    ulong? Id = null,
    ulong? CreatorId = null,
    bool Animated = false
);

/// <summary>A change of a guild emoji; what is not sent stays.</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="EmojiId">The emoji.</param>
/// <param name="Name">The new name, already judged by the writer, or <see langword="null"/> to keep it.</param>
/// <param name="RoleIds">The new allowed roles (<see langword="null"/> or empty for none) when set.</param>
internal sealed record UpdateGuildEmojiInput(
    ulong GuildId,
    ulong EmojiId,
    string? Name = null,
    Change<IReadOnlyList<ulong>> RoleIds = default
);

/// <summary>A change of an application emoji.</summary>
/// <param name="ApplicationId">The application of the route.</param>
/// <param name="EmojiId">The emoji.</param>
/// <param name="Name">The new name, already judged by the writer, or <see langword="null"/> to keep it.</param>
internal sealed record UpdateApplicationEmojiInput(ulong ApplicationId, ulong EmojiId, string? Name = null);
