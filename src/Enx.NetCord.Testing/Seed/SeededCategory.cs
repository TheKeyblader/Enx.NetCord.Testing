using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded category and creates channels in it.</summary>
/// <remarks>
/// A category holds at most 50 channels and cannot hold another category. Each method throws
/// <see cref="InvalidOperationException"/> when the category has been deleted or is full, besides the exceptions of the same
/// method of <see cref="SeededGuild"/>.
/// </remarks>
public sealed class SeededCategory
{
    private readonly FakeDiscord _fake;
    private readonly ulong _guildId;

    internal SeededCategory(FakeDiscord fake, ulong guildId, ulong id)
    {
        _fake = fake;
        _guildId = guildId;
        Id = id;
    }

    /// <summary>Gets the category ID.</summary>
    public ulong Id { get; }

    /// <inheritdoc cref="SeededTextChannel.SetPermissionOverwrite"/>
    public void SetPermissionOverwrite(ulong targetId, Permissions allow = default, Permissions deny = default) =>
        SeedGuard.SetPermissionOverwrite(_fake, Id, targetId, allow, deny);

    /// <inheritdoc cref="SeededTextChannel.RemovePermissionOverwrite"/>
    public void RemovePermissionOverwrite(ulong targetId) => SeedGuard.RemovePermissionOverwrite(_fake, Id, targetId);

    /// <summary>Creates a guild text channel in this category and returns its handle.</summary>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededTextChannel TextChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildText, name, id, options).Id);

    /// <summary>Creates an announcement channel in this category and returns its handle.</summary>
    /// <remarks>
    /// The seed neither needs nor adds a feature: any guild accepts an announcement channel, although the bot creates one through REST
    /// only in a guild with <see cref="GuildFeatures.News"/>.
    /// </remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededTextChannel AnnouncementChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildAnnouncement, name, id, options).Id);

    /// <summary>Creates a voice channel in this category and returns its handle.</summary>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for a voice channel (a topic).</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededVoiceChannel VoiceChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildVoice, name, id, options).Id);

    /// <summary>Creates a stage channel in this category and returns its handle.</summary>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for a stage channel (a topic).</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededVoiceChannel StageChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildStageVoice, name, id, options).Id);

    /// <summary>Creates a forum channel in this category and returns its handle.</summary>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededForumChannel ForumChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildForum, name, id, options).Id);

    /// <summary>Creates a media channel (NetCord's <c>MediaForumGuildChannel</c>) in this category and returns its handle.</summary>
    /// <remarks>The seed is the only way to get one: the bot cannot create a media channel through REST, in any guild.</remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The category or the guild no longer exists, the category or the guild is full, or the ID was already assigned.</exception>
    public SeededForumChannel MediaChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildMedia, name, id, options).Id);

    private ChannelSnapshot Create(ChannelKind kind, string name, ulong? id, SeededChannelOptions? options) =>
        SeedChannels.Create(_fake, _guildId, Id, kind, name, id, options);
}
