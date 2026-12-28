namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded custom emoji.</summary>
/// <remarks>
/// An application emoji has no roles and is always available: <see cref="Roles"/> (unless empty) and <see cref="Available"/> set to
/// <see langword="false"/> are refused by <see cref="DiscordSeed.ApplicationEmoji"/>.
/// </remarks>
public sealed class SeededEmojiOptions
{
    /// <summary>Gets whether the emoji is animated.</summary>
    public bool Animated { get; init; }

    /// <summary>Gets the roles allowed to use the emoji, or <see langword="null"/> for none. Guild emojis only.</summary>
    /// <remarks>
    /// Each ID must be a role of the guild; the list is read once and copied. The bot cannot start a reaction with an emoji restricted
    /// to roles it does not have, whatever its permissions.
    /// </remarks>
    public IReadOnlyList<ulong>? Roles { get; init; }

    /// <summary>Gets the user who uploaded the emoji, or <see langword="null"/> for the guild owner (the bot for an application emoji).</summary>
    /// <remarks>Any user of the fake, member of the guild or not.</remarks>
    public ulong? CreatorId { get; init; }

    /// <summary>Gets whether the emoji can be used; <see langword="false"/> mimics a guild that lost Server Boosts. Guild emojis only.</summary>
    /// <remarks>The bot cannot start a reaction with an emoji that is not available.</remarks>
    public bool Available { get; init; } = true;
}
