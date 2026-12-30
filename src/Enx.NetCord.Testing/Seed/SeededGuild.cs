using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Identifies a seeded guild, creates and removes its child fixtures.</summary>
/// <remarks>
/// The handle keeps the fake and an ID, never mutable state. The owner ID is kept too: it never changes, since the fake
/// has no ownership transfer. A numeric reference passed to a method is resolved in this fake only: a number alone does
/// not prove where it came from.
/// </remarks>
public sealed class SeededGuild
{
    private readonly FakeDiscord _fake;

    internal SeededGuild(FakeDiscord fake, ulong id, ulong ownerId, ulong? botRoleId = null)
    {
        _fake = fake;
        Id = id;
        OwnerId = ownerId;
        BotRoleId = botRoleId;
    }

    /// <summary>Gets the guild ID.</summary>
    public ulong Id { get; }

    /// <summary>Gets the ID of the user who owns the guild: the one given to the seed, or the one it created.</summary>
    /// <remarks>The owner is a member of the guild. Remains readable after the fake has been disposed.</remarks>
    public ulong OwnerId { get; }

    /// <summary>Gets the ID of the managed role created for the bot with the guild, or <see langword="null"/> when none was created.</summary>
    /// <remarks>
    /// <c>guild.SetRolePermissions(guild.BotRoleId!.Value, …)</c> takes a permission from the bot during a test. The value is fixed
    /// when the guild is seeded: after the bot leaves it names a role that no longer exists. Remains readable after the fake has been
    /// disposed.
    /// </remarks>
    public ulong? BotRoleId { get; }

    /// <summary>Creates a category and returns its handle.</summary>
    /// <remarks>A category holds at most 50 channels and cannot hold another category. Only <see cref="SeededChannelOptions.Position"/> applies to it.</remarks>
    /// <param name="name">The category name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the category.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for a category (a topic, nsfw or a slowmode).</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededCategory Category(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Id, Create(ChannelKind.GuildCategory, name, id, options).Id);

    /// <summary>Creates a guild text channel outside any category and returns its handle.</summary>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededTextChannel TextChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildText, name, id, options).Id);

    /// <summary>Creates an announcement channel outside any category and returns its handle.</summary>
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
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededTextChannel AnnouncementChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildAnnouncement, name, id, options).Id);

    /// <summary>Creates a voice channel outside any category and returns its handle.</summary>
    /// <remarks>A voice channel has no topic: a non-null <see cref="SeededChannelOptions.Topic"/> throws <see cref="ArgumentException"/>.</remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for a voice channel.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededVoiceChannel VoiceChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildVoice, name, id, options).Id);

    /// <summary>Creates a stage channel outside any category and returns its handle.</summary>
    /// <remarks>
    /// The seed neither needs nor adds a feature: any guild accepts a stage channel, although the bot creates one through REST only in a
    /// guild with <see cref="GuildFeatures.Community"/>.
    /// </remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ArgumentException">An option has no object for a stage channel.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededVoiceChannel StageChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildStageVoice, name, id, options).Id);

    /// <summary>Creates a forum channel outside any category and returns its handle.</summary>
    /// <remarks>A forum topic (its guidelines) is at most 4096 characters long.</remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededForumChannel ForumChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildForum, name, id, options).Id);

    /// <summary>Creates a media channel (NetCord's <c>MediaForumGuildChannel</c>) outside any category and returns its handle.</summary>
    /// <remarks>
    /// The seed is the only way to get one: the bot cannot create a media channel through REST, in any guild. It takes the options of a
    /// forum, its topic (the guidelines) being at most 4096 characters long.
    /// </remarks>
    /// <param name="name">The channel name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A handle on the channel.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, <paramref name="name"/> is not 1-100 characters long, or an option is out of Discord's bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 500 channels, or the ID was already assigned in this fake.</exception>
    public SeededForumChannel MediaChannel(string name, ulong? id = null, SeededChannelOptions? options = null) =>
        new(_fake, Create(ChannelKind.GuildMedia, name, id, options).Id);

    private ChannelSnapshot Create(ChannelKind kind, string name, ulong? id, SeededChannelOptions? options) =>
        SeedChannels.Create(_fake, Id, null, kind, name, id, options);

    /// <summary>Creates a guild role and returns the role ID.</summary>
    /// <remarks>
    /// Seeded roles stack below the rank of the bot's managed role, position 249: each one takes the highest position under that rank plus one,
    /// so the last one seeded is the highest of them and the bot's role stays above. <see cref="SeededRoleOptions.AboveBot"/> places a role
    /// above it instead. A role created by the bot through <c>POST /guilds/{guild_id}/roles</c> takes position 1, as on Discord. A guild has at
    /// most 250 roles, <c>@everyone</c> and the bot's managed role included.
    /// The role is born with the settings of <paramref name="options"/>; without them it grants no permission (the route of the bot copies those of
    /// <c>@everyone</c> instead). No REST request is recorded.
    /// </remarks>
    /// <param name="name">The role name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings of the role, or <see langword="null"/> for none.</param>
    /// <returns>The role ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, it already has 250 roles, or the ID was already assigned in this fake.</exception>
    public ulong Role(string name, ulong? id = null, SeededRoleOptions? options = null) =>
        SeedGuard.CreateRole(_fake, Id, name, id, options);

    /// <summary>Replaces the permissions of a role of this guild, as an administrator would; <see cref="Id"/> names <c>@everyone</c>.</summary>
    /// <remarks>
    /// Any role of the guild, in a guild the bot belongs to or not. No permission nor role hierarchy is checked, and any bit is kept as given.
    /// The state publishes the same change as <c>PATCH /guilds/{guild_id}/roles/{role_id}</c>, which the Gateway sends as
    /// <c>GUILD_ROLE_UPDATE</c>, only if the permissions change; no REST request is recorded and no ID is allocated. They count at once in the
    /// computed permissions of the members. A member who is timed out and whose role becomes <c>ADMINISTRATOR</c> stays timed out.
    /// </remarks>
    /// <param name="roleId">The ID of a role of the guild, or <see cref="Id"/> for <c>@everyone</c>.</param>
    /// <param name="permissions">The complete set of permissions the role grants.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists, or the role is not a role of this guild. Nothing is written.</exception>
    public void SetRolePermissions(ulong roleId, Permissions permissions) => SeedGuard.SetRolePermissions(_fake, Id, roleId, permissions);

    /// <summary>Replaces the features of the guild, as an administrator or Discord would; an empty list removes them all.</summary>
    /// <remarks>
    /// Existing channels stay. The state publishes a guild update, which the Gateway sends as <c>GUILD_UPDATE</c>, only if the set
    /// changes (the order does not count); no REST request is recorded and no ID is allocated. It works on a guild without the bot,
    /// where nothing is dispatched.
    /// </remarks>
    /// <param name="features">
    /// The complete set of features, as Discord writes them (<see cref="GuildFeatures"/>); a name given twice counts once. Read and
    /// copied at the call.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="features"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A name is <see langword="null"/>, empty or not made of <c>A-Z</c>, <c>0-9</c> and <c>_</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists. Nothing is written.</exception>
    public void SetFeatures(IEnumerable<string> features) => SeedGuard.SetFeatures(_fake, Id, features);

    /// <summary>Creates a custom emoji of this guild, as a member other than the bot would, and returns its ID.</summary>
    /// <remarks>
    /// The uploader is the guild owner unless <see cref="SeededEmojiOptions.CreatorId"/> says otherwise. The seed is not limited by the
    /// emoji slots of an unboosted guild. It publishes what a REST creation publishes and records no REST request. A new reaction with the
    /// emoji is written <c>name:id</c>, and any name is accepted there: the reaction takes this one.
    /// </remarks>
    /// <param name="name">The name: 2 to 32 characters among <c>A-Z a-z 0-9 _</c>.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The emoji ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="name"/> has a character that an emoji name cannot have.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or <paramref name="name"/> is not 2 to 32 characters long.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild no longer exists, a role or the uploader does not exist, or the ID was already assigned in this fake.
    /// </exception>
    public ulong Emoji(string name, ulong? id = null, SeededEmojiOptions? options = null) =>
        SeedGuard.CreateGuildEmoji(_fake, Id, name, id, options);

    /// <summary>Creates a sticker of this guild, as a member other than the bot would, and returns its ID.</summary>
    /// <remarks>
    /// The uploader is the guild owner unless <see cref="SeededStickerOptions.CreatorId"/> says otherwise. The seed is not limited by the
    /// sticker slots of an unboosted guild, and may create a Lottie sticker. It publishes what a REST creation publishes and records no
    /// REST request.
    /// </remarks>
    /// <param name="name">The name: 2 to 30 characters.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The sticker ID.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> or <see cref="SeededStickerOptions.Description"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="id"/> is zero, the name is not 2 to 30 characters long, the description is neither empty nor 2 to 100 characters
    /// long, the tags are not 1 to 200 characters long, or the format is not a sticker format.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild no longer exists, the uploader does not exist, or the ID was already assigned in this fake.
    /// </exception>
    public ulong Sticker(string name, ulong? id = null, SeededStickerOptions? options = null) =>
        SeedGuard.CreateGuildSticker(_fake, Id, name, id, options);

    /// <summary>Creates a user and guild membership together and returns the user ID.</summary>
    /// <remarks>
    /// The member is born with the settings of <paramref name="options"/>. No REST request is recorded.
    /// </remarks>
    /// <param name="username">The username.</param>
    /// <param name="id">An explicit nonzero user ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings of the member, or <see langword="null"/> for none.</param>
    /// <returns>The user ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="username"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <see cref="SeededMemberOptions.RoleIds"/> lists <see cref="Id"/> (<c>@everyone</c>), or
    /// <see cref="SeededMemberOptions.InviteCode"/> is empty.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="id"/> is zero, the nickname is longer than 32 characters, or the timeout is not more than zero and at most 28 days.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild no longer exists, a role is not a role of the guild or is the managed role of the bot (<see cref="BotRoleId"/>), a timed
    /// out member would have the <c>ADMINISTRATOR</c> permission, the invite code is not a live invite of the guild, or the ID was already
    /// assigned in this fake. Nothing is created.
    /// </exception>
    public ulong Member(string username, ulong? id = null, SeededMemberOptions? options = null) =>
        SeedGuard.CreateUserAndMember(_fake, Id, username, id, options);

    /// <summary>Adds an existing user to the guild and returns the same user ID.</summary>
    /// <remarks>
    /// The fake's bot is a user of the fake: <c>guild.Member(discord.ApplicationId)</c> makes it join a guild created with
    /// <c>withBot: false</c>. On a guild created with the bot this throws, as for any member already present: change that
    /// membership with <see cref="SetMemberRoles"/>, <see cref="SetMemberNickname"/> or <see cref="SetMemberTimeout"/>.
    /// The member is born with the settings of <paramref name="options"/>. No REST request is recorded.
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake.</param>
    /// <param name="options">The settings of the member, or <see langword="null"/> for none.</param>
    /// <returns><paramref name="userId"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <see cref="SeededMemberOptions.RoleIds"/> lists <see cref="Id"/> (<c>@everyone</c>), or
    /// <see cref="SeededMemberOptions.InviteCode"/> is empty or given for the bot.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">The nickname is longer than 32 characters, or the timeout is not more than zero and at most 28 days.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist in this fake, the user is already a member or is banned, a role is not a role of the
    /// guild or is the managed role of the bot (<see cref="BotRoleId"/>), a timed out member would have the <c>ADMINISTRATOR</c>
    /// permission, or the invite code is not a live invite of the guild. Nothing is written.
    /// </exception>
    public ulong Member(ulong userId, SeededMemberOptions? options = null) => SeedGuard.AddMember(_fake, Id, userId, options);

    /// <summary>Replaces the roles of a member; an empty list removes them all. What a moderator other than the bot does.</summary>
    /// <remarks>
    /// Any member, the bot and the owner included, in a guild the bot belongs to or not. No permission nor role hierarchy is
    /// checked. The state publishes the same change as <c>PATCH /guilds/{guild_id}/members/{user_id}</c>, which the Gateway sends as
    /// <c>GUILD_MEMBER_UPDATE</c>, only if the set of roles changes; no REST request is recorded and no ID is allocated unless a
    /// moderator is named: the audit log entry takes one. With one, one <c>MEMBER_ROLE_UPDATE</c> entry lists the roles added and removed.
    /// The roles of the bot count at once in its computed permissions. The bot always keeps its managed role (<see cref="BotRoleId"/>),
    /// whatever the list: an empty list leaves it that role and what it grants, <c>ADMINISTRATOR</c> by default. To give the bot fewer
    /// permissions, seed the guild with the <c>botPermissions</c> of <c>DiscordSeed.Guild</c>, or call <see cref="SetRolePermissions"/>
    /// on <see cref="BotRoleId"/>.
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <param name="roleIds">The complete list of the roles of the member, other than <c>@everyone</c>; duplicates count once. Read and copied at the call.</param>
    /// <param name="moderatorId">The member who acts, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="roleIds"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="roleIds"/> lists <see cref="Id"/> (<c>@everyone</c>), <paramref name="reason"/> is longer than 512 characters, or is
    /// given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild, the user or a role does not exist, the user or the moderator is not a member, or the list gives the managed role of the
    /// bot to another member. Nothing is written.
    /// </exception>
    public void SetMemberRoles(ulong userId, IEnumerable<ulong> roleIds, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.SetMemberRoles(_fake, Id, userId, roleIds, moderatorId, reason);

    /// <summary>Sets the guild nickname of a member; <see langword="null"/> or empty removes it. What a moderator other than the bot does.</summary>
    /// <remarks>
    /// Any member, the bot and the owner included, in a guild the bot belongs to or not. No permission nor role hierarchy is
    /// checked. The Gateway sends <c>GUILD_MEMBER_UPDATE</c> only if the nickname changes; no REST request is recorded and no ID is
    /// allocated unless a moderator is named: the audit log entry takes one. With one, a <c>MEMBER_UPDATE</c> entry carries the old and the
    /// new value of <c>nick</c>.
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <param name="nickname">The nickname, at most 32 characters, or <see langword="null"/> or empty to remove it.</param>
    /// <param name="moderatorId">The member who acts, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nickname"/> is longer than 32 characters.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist, or the user or the moderator is not a member. Nothing is written.
    /// </exception>
    public void SetMemberNickname(ulong userId, string? nickname, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.SetMemberNickname(_fake, Id, userId, nickname, moderatorId, reason);

    /// <summary>Times a member out for a duration counted from the fake's clock; <see langword="null"/> lifts the timeout. What a moderator other than the bot does.</summary>
    /// <remarks>
    /// Any member can be timed out, except the guild owner and a member who has the <c>ADMINISTRATOR</c> permission; lifting a timeout is
    /// allowed on anyone. The bot has that permission by default: timing it out takes a guild seeded with <c>botPermissions</c> without it
    /// (see <c>DiscordSeed.Guild</c>). Nothing expires: once the instant is passed it is still returned, and
    /// means "no longer timed out", as with Discord; advance the clock to get a passed timeout. The Gateway sends
    /// <c>GUILD_MEMBER_UPDATE</c> only if the instant changes; no REST request is recorded and no ID is allocated unless a moderator is
    /// named: the audit log entry takes one. With one, a <c>MEMBER_UPDATE</c> entry carries the old and the new value of
    /// <c>communication_disabled_until</c>.
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <param name="duration">How long, more than zero and at most 28 days, or <see langword="null"/> to lift the timeout.</param>
    /// <param name="moderatorId">The member who acts, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is not more than zero and at most 28 days.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist, the user or the moderator is not a member, or the member cannot be timed out. Nothing is
    /// written.
    /// </exception>
    public void SetMemberTimeout(ulong userId, TimeSpan? duration, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.SetMemberTimeout(_fake, Id, OwnerId, userId, duration, moderatorId, reason);

    /// <summary>Mutes or unmutes a member for the whole guild, as a moderator other than the bot would.</summary>
    /// <remarks>
    /// The member must be in a voice channel of the guild (see <see cref="SeededVoiceChannel.Join"/>), as for
    /// <c>PATCH /guilds/{guild_id}/members/{user_id}</c>; the bot can be muted too. The value stays on the membership once they leave and
    /// comes back with their next voice state. The Gateway sends <c>GUILD_MEMBER_UPDATE</c> then <c>VOICE_STATE_UPDATE</c>, only if the
    /// value changes; no permission nor role hierarchy is checked and no REST request is recorded. With a moderator, a
    /// <c>MEMBER_UPDATE</c> audit log entry, which takes an ID, carries the old and the new value of <c>mute</c>.
    /// </remarks>
    /// <param name="userId">The ID of a member in voice.</param>
    /// <param name="mute">Whether the member is muted by the guild.</param>
    /// <param name="moderatorId">The member who acts, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist, the user or the moderator is not a member, or the user is not in a voice channel of the guild.
    /// Nothing is written.
    /// </exception>
    public void SetMemberMute(ulong userId, bool mute, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.SetMemberMute(_fake, Id, userId, mute, moderatorId, reason);

    /// <summary>Deafens or undeafens a member for the whole guild, as a moderator other than the bot would.</summary>
    /// <remarks>
    /// The member must be in a voice channel of the guild (see <see cref="SeededVoiceChannel.Join"/>), as for
    /// <c>PATCH /guilds/{guild_id}/members/{user_id}</c>; the bot can be deafened too. The value stays on the membership once they leave and
    /// comes back with their next voice state. The Gateway sends <c>GUILD_MEMBER_UPDATE</c> then <c>VOICE_STATE_UPDATE</c>, only if the
    /// value changes; no permission nor role hierarchy is checked and no REST request is recorded. With a moderator, a
    /// <c>MEMBER_UPDATE</c> audit log entry, which takes an ID, carries the old and the new value of <c>deaf</c>.
    /// </remarks>
    /// <param name="userId">The ID of a member in voice.</param>
    /// <param name="deaf">Whether the member is deafened by the guild.</param>
    /// <param name="moderatorId">The member who acts, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist, the user or the moderator is not a member, or the user is not in a voice channel of the guild.
    /// Nothing is written.
    /// </exception>
    public void SetMemberDeaf(ulong userId, bool deaf, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.SetMemberDeaf(_fake, Id, userId, deaf, moderatorId, reason);

    /// <summary>Bans a user from the guild, as a moderator other than the bot would, and returns the same user ID.</summary>
    /// <remarks>
    /// <para>
    /// The user need not be a member; a member is removed from the guild in the same commit. No message is deleted.
    /// Banning a banned user replaces the reason, as the route does. The state publishes the same changes as
    /// <c>PUT /guilds/{guild_id}/bans/{user_id}</c>, with no REST request. A banned user cannot be added with
    /// <see cref="Member(ulong, SeededMemberOptions?)"/> until the ban is lifted through REST.
    /// </para>
    /// <para>
    /// Without a moderator no audit log entry is written, although Discord always writes one for a ban: name one to test code that reads
    /// the audit log. With one, a new ban writes a <c>MEMBER_BAN_ADD</c> entry, which takes an ID; banning a banned user writes none. No
    /// permission nor role hierarchy of the moderator is checked.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake, other than the bot and the guild owner.</param>
    /// <param name="reason">
    /// The reason of the ban, at most 512 characters, or <see langword="null"/> for none, as is a blank one; also the reason of the audit log
    /// entry.
    /// </param>
    /// <param name="moderatorId">The member who bans, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <returns><paramref name="userId"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot, or <paramref name="reason"/> is longer than 512 characters.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist in this fake, the user owns the guild, or the moderator is not a member of the guild. Nothing is
    /// written.
    /// </exception>
    public ulong Ban(ulong userId, string? reason = null, ulong? moderatorId = null)
    {
        SeedGuard.BanUser(_fake, Id, OwnerId, userId, reason, moderatorId);
        return userId;
    }

    /// <summary>Removes a member from the guild and returns the same user ID: a kick when a moderator is named, a departure otherwise.</summary>
    /// <remarks>
    /// <para>
    /// Without a moderator the member leaves by themself and no audit log entry is written, as on Discord: a kick needs a moderator. With
    /// one other than the member, a <c>MEMBER_KICK</c> entry names them, which takes an ID; no permission nor role hierarchy of the
    /// moderator is checked.
    /// </para>
    /// <para>
    /// The membership goes with its roles, nickname and timeout; the user, their messages and reactions stay, and no ban is
    /// created. A member in voice leaves the channel first. The state publishes the same change as
    /// <c>DELETE /guilds/{guild_id}/members/{user_id}</c>, with no REST request. The fake's bot can be removed too:
    /// <c>guild.RemoveMember(discord.ApplicationId)</c> makes the guild invisible to it until
    /// <see cref="Member(ulong, SeededMemberOptions?)"/> adds it back, and ends the installation of the application in the
    /// guild (see <see cref="InstallApplication"/>). The guild owner cannot be removed.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a member of the guild, other than its owner.</param>
    /// <param name="moderatorId">The member who kicks, the bot included, or <see langword="null"/> when the member leaves.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <returns><paramref name="userId"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist in this fake, the user is not a member of the guild, the user owns the guild, or the moderator is
    /// not a member of the guild. Nothing is removed.
    /// </exception>
    public ulong RemoveMember(ulong userId, ulong? moderatorId = null, string? reason = null)
    {
        SeedGuard.RemoveMember(_fake, Id, OwnerId, userId, moderatorId, reason);
        return userId;
    }

    /// <summary>
    /// Deletes a live invite of this guild, as a moderator would; the Gateway sends <c>INVITE_DELETE</c>. With a moderator, an
    /// INVITE_DELETE audit log entry names them.
    /// </summary>
    /// <remarks>
    /// The operation of <c>DELETE /invites/{code}</c>, with no REST request. No permission is checked; it works in a guild without the bot,
    /// where nothing is dispatched. A code is unique in a fake and case-sensitive. Without a moderator no audit log entry is written, and no
    /// ID is allocated.
    /// </remarks>
    /// <param name="code">The code of an invite to a channel of this guild.</param>
    /// <param name="moderatorId">The member who deletes, the bot included, or <see langword="null"/> to write no audit log entry.</param>
    /// <param name="reason">
    /// The reason of the audit log entry, at most 512 characters, or <see langword="null"/> for none, as is a blank one; needs
    /// <paramref name="moderatorId"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="reason"/> is longer than 512 characters, or is given without <paramref name="moderatorId"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The code is not a live invite of this guild: it does not exist, belongs to another guild, has expired or was used up; or the moderator
    /// is not a member of the guild. Nothing is written.
    /// </exception>
    public void DeleteInvite(string code, ulong? moderatorId = null, string? reason = null) =>
        SeedGuard.DeleteInvite(_fake, Id, code, moderatorId, reason);

    /// <summary>Creates an external scheduled event: it happens at a place that is not a channel, and has an end.</summary>
    /// <remarks>
    /// <para>
    /// Once the clock passes its start, then its end, the next request or seed gesture starts it, then completes it. A start already in the
    /// past counts, even with the default frozen clock: <see cref="StartScheduledEvent"/> then throws, the event being active.
    /// </para>
    /// <para>No permission is checked and no REST request is recorded; a guild without the bot accepts the call.</para>
    /// </remarks>
    /// <param name="name">The name, 1 to 100 characters.</param>
    /// <param name="creatorId">The ID of a member of the guild.</param>
    /// <param name="location">The place, 1 to 100 characters.</param>
    /// <param name="start">The scheduled start; it may be in the past.</param>
    /// <param name="end">The scheduled end, after <paramref name="start"/>.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="description">The description, 1 to 1000 characters, or <see langword="null"/> for none.</param>
    /// <returns>The event ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> or <paramref name="location"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A length is out of bounds, or <paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="end"/> is not after <paramref name="start"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the user does not exist, the user is not a member of the guild, the guild already has 100 scheduled or active events, or
    /// the ID was already assigned. Nothing is written.
    /// </exception>
    public ulong ScheduledEvent(
        string name,
        ulong creatorId,
        string location,
        DateTimeOffset start,
        DateTimeOffset end,
        ulong? id = null,
        string? description = null
    ) => SeedScheduledEvents.CreateExternal(_fake, Id, name, creatorId, location, start, end, id, description);

    /// <summary>Makes a member of the guild mark their interest in a scheduled event, whoever created it. A bot cannot subscribe.</summary>
    /// <remarks>Like the five other gestures on a scheduled event, it takes the ID of any event of the guild: one the seed created, or one the bot created through REST.</remarks>
    /// <param name="eventId">The ID of a scheduled or active event of this guild.</param>
    /// <param name="userId">The ID of a member of the guild.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild, the event or the user does not exist, the event is completed or canceled, the user is not a member of the guild, is a bot
    /// or is already subscribed. Nothing is written.
    /// </exception>
    public void SubscribeToScheduledEvent(ulong eventId, ulong userId) => SeedScheduledEvents.Subscribe(_fake, Id, eventId, userId);

    /// <summary>Removes the interest of a member: the counterpart of <see cref="SubscribeToScheduledEvent"/>.</summary>
    /// <param name="eventId">The ID of a scheduled or active event of this guild.</param>
    /// <param name="userId">The ID of a subscribed user, who may have left the guild since.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild, the event or the user does not exist, the event is completed or canceled, or the user is not subscribed. Nothing is
    /// written.
    /// </exception>
    public void UnsubscribeFromScheduledEvent(ulong eventId, ulong userId) => SeedScheduledEvents.Unsubscribe(_fake, Id, eventId, userId);

    /// <summary>Starts a scheduled event now, as its host would. Starting a stage event opens the stage of its channel.</summary>
    /// <remarks>
    /// <para>The fake never starts a stage or voice event by itself; an external event also starts when the clock passes its start.</para>
    /// <para>
    /// The stage of a stage event takes the name of the event as its topic. The two then end together: completing or deleting the event
    /// closes the stage, and closing the stage completes the event. A voice event opens nothing.
    /// </para>
    /// </remarks>
    /// <param name="eventId">The ID of an event of this guild that has not started.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the event does not exist, the event is not scheduled (it is active, completed or canceled), or it is a stage event
    /// whose channel already has an open stage. Nothing is written.
    /// </exception>
    public void StartScheduledEvent(ulong eventId) =>
        SeedScheduledEvents.ChangeStatus(_fake, Id, eventId, GuildScheduledEventStatus.Active);

    /// <summary>Completes an active scheduled event, as its host would or as Discord does once its channel has emptied.</summary>
    /// <remarks>Completing a stage event closes its stage.</remarks>
    /// <param name="eventId">The ID of an active event of this guild.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the event does not exist, or the event is not active. Nothing is written.</exception>
    public void EndScheduledEvent(ulong eventId) =>
        SeedScheduledEvents.ChangeStatus(_fake, Id, eventId, GuildScheduledEventStatus.Completed);

    /// <summary>Cancels an event that has not started, as a moderator would or as Discord does hours after a missed start.</summary>
    /// <param name="eventId">The ID of an event of this guild that has not started.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the event does not exist, or the event is not scheduled. Nothing is written.</exception>
    public void CancelScheduledEvent(ulong eventId) =>
        SeedScheduledEvents.ChangeStatus(_fake, Id, eventId, GuildScheduledEventStatus.Canceled);

    /// <summary>Deletes a scheduled event, whatever its status, as a moderator would.</summary>
    /// <remarks>Deleting an active stage event closes its stage.</remarks>
    /// <param name="eventId">The ID of an event of this guild.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the event does not exist. Nothing is written.</exception>
    public void DeleteScheduledEvent(ulong eventId) => SeedScheduledEvents.Delete(_fake, Id, eventId);

    /// <summary>Creates an auto moderation rule, written with NetCord's own type and checked like the body of the route.</summary>
    /// <remarks>
    /// No content is ever matched against a rule: a test says when one triggers, with
    /// <see cref="SeededTextChannel.TriggerAutoModeration"/>. A rule is disabled unless <paramref name="rule"/> says otherwise.
    /// </remarks>
    /// <param name="rule">The rule.</param>
    /// <param name="creatorId">The member who created the rule, or <see langword="null"/> for the guild owner.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <returns>The rule ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rule"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException">The rule is one the route would refuse, or contains <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The guild or the creator does not exist, the creator is not a member, an alert channel is not a channel of the guild that holds
    /// messages, the guild already has as many rules of the trigger type as it may, or the ID was already assigned. Nothing is written.
    /// </exception>
    public ulong AutoModerationRule(AutoModerationRuleProperties rule, ulong? creatorId = null, ulong? id = null) =>
        SeedAutoModeration.CreateRule(_fake, Id, rule, creatorId, id);

    /// <summary>
    /// Installs the application in this guild without its bot user, as an administrator who authorizes it with the
    /// <c>applications.commands</c> scope alone: guild commands can be registered and interactions are received there.
    /// </summary>
    /// <remarks>
    /// The bot stays out of the guild and sees it neither through REST nor through the Gateway. Does nothing when the application is
    /// already installed, as it always is where the bot is a member. The installation ends when the bot leaves. No REST request is
    /// recorded, no ID is allocated and nothing is dispatched.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild no longer exists. Nothing is written.</exception>
    public void InstallApplication() => SeedGuard.InstallApplication(_fake, Id);

    /// <summary>Sets the permission overwrites of a command in this guild, as an administrator would, replacing the previous ones.</summary>
    /// <remarks>
    /// They decide who can invoke the command, and in which channels: an interaction request for a command they hide from the invoking
    /// user is refused (see <see cref="FakeDiscordInteractions.SlashCommand"/>). The owner and the administrators can always invoke it.
    /// An empty list removes them. A role overwrite whose ID is <see cref="Id"/> targets <c>@everyone</c>; a channel
    /// overwrite whose ID is <c>Id - 1</c> targets all channels. The overwrites of a channel apply to its threads, which take none of their
    /// own. The bot cannot do this through REST (403 <c>20001</c>).
    /// The list is copied at the call and reads return it in the given order. No REST request is recorded and no ID is allocated;
    /// a change publishes the fact the Gateway sends as <c>APPLICATION_COMMAND_PERMISSIONS_UPDATE</c>, an identical list publishes nothing.
    /// A guild created without the bot accepts the call: the bot cannot read these permissions (<c>50001</c>) until the application is
    /// installed in the guild.
    /// </remarks>
    /// <param name="commandId">A command of this guild, a global command, or the application ID (default of every command).</param>
    /// <param name="permissions">The overwrites, at most 100: a role of the guild, a user of the fake or a channel of the guild each; a type and an ID appear once.</param>
    /// <exception cref="ArgumentNullException"><paramref name="permissions"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">More than 100 overwrites, a null or duplicate one, or an undefined type.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild, the command, or the role, user or channel of an overwrite does not exist, or a channel overwrite names a thread. Nothing is written.</exception>
    public void SetCommandPermissions(ulong commandId, IEnumerable<ApplicationCommandGuildPermissionProperties> permissions) =>
        SeedGuard.SetCommandPermissions(_fake, Id, commandId, permissions);
}
