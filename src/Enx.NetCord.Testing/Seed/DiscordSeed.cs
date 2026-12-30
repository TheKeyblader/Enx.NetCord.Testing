using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>Creates top-level fixtures in one fake.</summary>
/// <remarks>
/// A successful call is committed immediately, with the same notifications as any state mutation and without a
/// fictitious REST request; it proves nothing about the REST endpoints themselves. An explicit <c>id</c> must be nonzero
/// and never assigned in this fake (even after deletion); its encoded millisecond is the creation date of the entity.
/// </remarks>
public sealed class DiscordSeed
{
    private readonly FakeDiscord _fake;

    internal DiscordSeed(FakeDiscord fake)
    {
        _fake = fake;
    }

    /// <summary>Creates a guild, its everyone role, its owner and, by default, the bot's membership; returns the guild handle.</summary>
    /// <remarks>
    /// <para>
    /// Every guild has an owner who is one of its members. Without <paramref name="ownerId"/> the owner is a new ordinary user
    /// named <c>owner</c>, created for this guild in the same commit: it allocates one ID, after the guild's. The owner and the bot
    /// join at the fake's clock, and neither membership allocates an ID. Everything is committed with the guild, so no reader or
    /// Gateway subscriber ever sees the guild without its owner or its bot. The seed itself is not subject to access control:
    /// children of a guild without the bot are created freely.
    /// </para>
    /// <para>
    /// With the bot, the guild also gets the managed role Discord creates when a bot is invited with permissions, which only the bot
    /// has (<see cref="SeededGuild.BotRoleId"/>): it is named after the bot, grants <paramref name="botPermissions"/> and sits at
    /// the top of the guild, above the roles seeded afterwards unless <see cref="SeededRoleOptions.AboveBot"/> says otherwise. Its ID
    /// is allocated after the owner's, and it takes one of the 250 roles of the guild. Neither the bot nor the seed deletes it, gives
    /// it to another member or takes it from the bot, and it leaves with the bot. A bot added later by
    /// <see cref="SeededGuild.Member(ulong, SeededMemberOptions?)"/> has no managed role.
    /// </para>
    /// </remarks>
    /// <param name="name">The guild name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="withBot">
    /// <see langword="true"/> to make the fake's bot a member of the guild in the same commit;
    /// <see langword="false"/> to create a guild the bot cannot see until it is added with
    /// <see cref="SeededGuild.Member(ulong, SeededMemberOptions?)"/> (<see cref="FakeDiscord.ApplicationId"/>).
    /// <see cref="SeededGuild.InstallApplication"/> installs the application in such a guild without adding the bot.
    /// </param>
    /// <param name="ownerId">
    /// The ID of a user of this fake who owns the guild and joins it in the same commit, or
    /// <see langword="null"/> to create the owner. <see cref="FakeDiscord.ApplicationId"/> makes the bot the owner.
    /// </param>
    /// <param name="features">
    /// The features of the guild, as Discord writes them (<see cref="GuildFeatures"/>), or <see langword="null"/> for none. The
    /// sequence is read once; a name given twice counts once.
    /// </param>
    /// <param name="botPermissions">
    /// What the bot's own managed role grants; <see cref="Permissions.Administrator"/> by default. Zero describes a bot invited
    /// without permissions: no role is created and the bot only has what <c>@everyone</c> grants. Ignored when
    /// <paramref name="withBot"/> is <see langword="false"/>.
    /// </param>
    /// <returns>A handle on the guild.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="ownerId"/> is the bot and <paramref name="withBot"/> is <see langword="false"/>, or a feature name is
    /// <see langword="null"/>, empty or not made of <c>A-Z</c>, <c>0-9</c> and <c>_</c>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The owner does not exist in this fake, the ID was already assigned in this fake, or the generator violates its contract. Nothing is created.
    /// </exception>
    public SeededGuild Guild(
        string name,
        ulong? id = null,
        bool withBot = true,
        ulong? ownerId = null,
        IEnumerable<string>? features = null,
        Permissions botPermissions = Permissions.Administrator
    )
    {
        ArgumentNullException.ThrowIfNull(name);
        SeedGuard.ValidateId(id);
        var guildFeatures = SeedGuard.ReadFeatures(features ?? [], nameof(features));
        _fake.ThrowIfDisposed();
        if (ownerId == _fake.ApplicationId && !withBot)
        {
            throw new ArgumentException(
                "The bot cannot own a guild it does not join: pass withBot: true or another owner.",
                nameof(ownerId)
            );
        }

        var input = new CreateGuildInput(
            name,
            id,
            ownerId,
            WithBot: withBot,
            Features: guildFeatures,
            BotPermissions: (ulong)botPermissions
        );
        var creation = SeedGuard.Unwrap(_fake.State.CreateGuild(input));
        return new SeededGuild(_fake, creation.Guild.Id, creation.Guild.OwnerId, creation.BotRole?.Id);
    }

    /// <summary>Creates a user and returns the user ID.</summary>
    /// <param name="username">The username.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <returns>The user ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="username"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The ID was already assigned in this fake, or the generator violates its contract.</exception>
    public ulong User(string username, ulong? id = null)
    {
        ArgumentNullException.ThrowIfNull(username);
        SeedGuard.ValidateId(id);
        _fake.ThrowIfDisposed();

        return _fake.State.CreateUser(new CreateUserInput(username, id)).Id;
    }

    /// <summary>Creates an emoji owned by the bot's application, which holds 2000 at most, and returns its ID.</summary>
    /// <remarks>
    /// The uploader is the bot unless <see cref="SeededEmojiOptions.CreatorId"/> says otherwise. Discord has no Gateway event for an
    /// application emoji. The bot can react with it in any channel; through the seed, any user can too, although Discord reserves it to the
    /// application. Nothing is recorded in the journal.
    /// </remarks>
    /// <param name="name">The name: 2 to 32 characters among <c>A-Z a-z 0-9 _</c>, not used by another application emoji.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults; an application emoji has no roles and is always available.</param>
    /// <returns>The emoji ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> has a character that an emoji name cannot have, or <paramref name="options"/> gives roles or sets
    /// <see cref="SeededEmojiOptions.Available"/> to <see langword="false"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or <paramref name="name"/> is not 2 to 32 characters long.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The uploader does not exist, another application emoji has this name, there are already 2000, or the ID was already assigned in this fake.
    /// </exception>
    public ulong ApplicationEmoji(string name, ulong? id = null, SeededEmojiOptions? options = null) =>
        SeedGuard.CreateApplicationEmoji(_fake, name, id, options);

    /// <summary>Sets the presence of a user other than the bot, replacing the previous one; a user is offline until this is called.</summary>
    /// <remarks>
    /// <para>
    /// The presence is whole: its status, its activities and the clients the user is active on. It belongs to the user, not to a membership:
    /// every guild of the user sees the same one, and joining or leaving a guild does not change it. Nothing expires. A presence equal to the
    /// current one changes nothing.
    /// </para>
    /// <para>
    /// The Gateway sends the change as <c>PRESENCE_UPDATE</c>, once per guild shared with the bot, only to a session with the privileged
    /// <c>GUILD_PRESENCES</c> intent, which NetCord does not request by default. The current presences are also in <c>GUILD_CREATE</c>, which
    /// without that intent carries only those of the members in voice, and, for a session with the intent that asks for them, in
    /// <c>GUILD_MEMBERS_CHUNK</c>.
    /// </para>
    /// <para>
    /// The members who are not offline are counted in <c>approximate_presence_count</c>. The fixture is not a REST request and does not enter
    /// the journal. The bot sets its own presence through the Gateway, which the fake does not model.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake, other than the bot; a member of a guild or not.</param>
    /// <param name="status">
    /// <see cref="UserStatusType.Online"/>, <see cref="UserStatusType.Idle"/>, <see cref="UserStatusType.DoNotDisturb"/> or
    /// <see cref="UserStatusType.Offline"/>.
    /// </param>
    /// <param name="options">The activities and clients, or <see langword="null"/> for no activity, on the desktop client.</param>
    /// <exception cref="ArgumentException">
    /// The user is the bot, the status is <see cref="UserStatusType.Invisible"/> or undefined, an activity or a platform is invalid, or an offline
    /// presence has activities or platforms.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The user does not exist in this fake.</exception>
    public void SetPresence(ulong userId, UserStatusType status, SeededPresenceOptions? options = null) =>
        SeedGuard.SetPresence(_fake, userId, status, options);

    /// <summary>Sets whether a user accepts direct messages from the bot; every user does until this is called.</summary>
    /// <remarks>
    /// <para>
    /// The DM channel still opens and stays readable: only the messages the bot sends in it are refused, with 403 and code 50007, and nothing is
    /// written. The bot still edits and deletes its earlier messages there, reacts, pins and types. Answers to an interaction the user started
    /// there are not refused, and neither are a group DM or a guild channel. The refusal follows the value of the moment: accepting again
    /// opens the same channel to the bot. Messages seeded in the channel are not judged.
    /// </para>
    /// <para>
    /// The setting belongs to the user, a member of a guild or not. No Gateway event, no REST request recorded.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake, other than the bot.</param>
    /// <param name="accepts">Whether the bot can send direct messages to the user.</param>
    /// <exception cref="ArgumentException">The user is the bot.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The user does not exist in this fake.</exception>
    public void SetAcceptsDirectMessages(ulong userId, bool accepts) => SeedGuard.SetAcceptsDirectMessages(_fake, userId, accepts);

    /// <summary>Opens the DM channel between the bot and a user, or finds the one already open; returns its handle.</summary>
    /// <remarks>
    /// It goes through the state operation of <c>POST /users/@me/channels</c>, so a user never has two DM channels with the bot: a second
    /// call returns a handle on the same channel. The fixture is not a REST request and does not enter the journal.
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake, other than the bot.</param>
    /// <param name="id">An explicit nonzero ID for a new channel, or <see langword="null"/> to allocate one.</param>
    /// <returns>A handle on the DM channel.</returns>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot, which has no DM with itself.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The user does not exist in this fake, the ID was already assigned, or <paramref name="id"/> differs from the ID of the DM already open with the user.
    /// </exception>
    public SeededDMChannel DMChannel(ulong userId, ulong? id = null)
    {
        SeedGuard.ValidateId(id);
        _fake.ThrowIfDisposed();
        if (userId == _fake.ApplicationId)
        {
            throw new ArgumentException("The bot has no DM channel with itself.", nameof(userId));
        }

        var (channel, created) = SeedGuard.Unwrap(_fake.State.GetOrCreateDmChannel(new CreateDmChannelInput(userId, id)));
        if (!created && id is { } requested && requested != channel.Id)
        {
            throw new InvalidOperationException(
                $"The DM channel with user {userId} is already open as {channel.Id}; the explicit ID {requested} cannot apply to it."
            );
        }

        return new SeededDMChannel(_fake, channel.Id);
    }

    /// <summary>Opens the DM channel between two users, which the bot is not part of, or finds the one already open.</summary>
    /// <remarks>
    /// <para>
    /// The bot neither reads this channel through REST (403 <c>50001</c>) nor receives its events: it only receives the interactions a user
    /// who installed the application invokes there (<c>WithUserInstall()</c>), and answers them through their token. Through the returned
    /// handle, only the two users write, react and pin.
    /// </para>
    /// <para>
    /// Two users have one DM channel, in either order: a second call returns a handle on the same channel. It is distinct from the bot's
    /// DM with each of them (<see cref="DMChannel"/>). The fixture is not a REST request and does not enter the journal.
    /// </para>
    /// </remarks>
    /// <param name="userId">The ID of a user of this fake, other than the bot.</param>
    /// <param name="otherUserId">The ID of another user of this fake, other than the bot.</param>
    /// <param name="id">An explicit nonzero ID for a new channel, or <see langword="null"/> to allocate one.</param>
    /// <returns>A handle on the DM channel.</returns>
    /// <exception cref="ArgumentException">Both IDs name the same user, or one of them names the bot.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// A user does not exist in this fake, the ID was already assigned, or <paramref name="id"/> differs from the ID of the DM already open between the two users.
    /// </exception>
    public SeededDMChannel DMChannelBetween(ulong userId, ulong otherUserId, ulong? id = null)
    {
        SeedGuard.ValidateId(id);
        _fake.ThrowIfDisposed();
        if (userId == otherUserId)
        {
            throw new ArgumentException("A DM is between two different users.", nameof(otherUserId));
        }

        if (userId == _fake.ApplicationId || otherUserId == _fake.ApplicationId)
        {
            throw new ArgumentException(
                "The bot is not part of a DM between two users: use DMChannel(userId) for the DM between the bot and a user.",
                userId == _fake.ApplicationId ? nameof(userId) : nameof(otherUserId)
            );
        }

        var (channel, created) = SeedGuard.Unwrap(
            _fake.State.GetOrCreateUserDmChannel(new CreateUserDmChannelInput(userId, otherUserId, id))
        );
        if (!created && id is { } requested && requested != channel.Id)
        {
            throw new InvalidOperationException(
                $"The DM channel between users {userId} and {otherUserId} is already open as {channel.Id}; the explicit ID {requested} cannot apply to it."
            );
        }

        return new SeededDMChannel(_fake, channel.Id);
    }

    /// <summary>Creates a group DM and returns its handle. With the bot, the bot owns it; without it, its first recipient does.</summary>
    /// <remarks>
    /// <para>
    /// With the bot, the bot is the owner and a participant of the group, which the bot's application manages; it is not one of the
    /// <c>recipients</c> the channel reports.
    /// </para>
    /// <para>
    /// Without it (<paramref name="withBot"/> <see langword="false"/>), the group has no application and is not managed, it does not count
    /// against the bot's ten group DMs, and the bot sees it as it sees the channel of <see cref="DMChannelBetween"/>: every channel route
    /// answers 403 <c>50001</c>, none of its events is dispatched, and only its participants write, react and pin through the handle.
    /// </para>
    /// <para>The state publishes a channel creation, with no REST request.</para>
    /// </remarks>
    /// <param name="recipients">Distinct users of this fake, other than the bot: one to nine with the bot, one to ten without it.</param>
    /// <param name="name">The group name (1 to 100 Unicode code points), or <see langword="null"/> for an unnamed group.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="withBot">False for a group of users the bot is not part of.</param>
    /// <returns>A handle on the group DM.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="recipients"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="recipients"/> is empty, lists more than nine users (ten without the bot), repeats one, or lists the bot.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or <paramref name="name"/> is empty or longer than 100 code points.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// A recipient does not exist in this fake, the ID was already assigned, or the bot already belongs to ten group DMs (with the bot only).
    /// </exception>
    public SeededDMChannel GroupDMChannel(IEnumerable<ulong> recipients, string? name = null, ulong? id = null, bool withBot = true)
    {
        ArgumentNullException.ThrowIfNull(recipients);
        SeedGuard.ValidateId(id);
        _fake.ThrowIfDisposed();

        // The public arguments are checked here, under their own names; the state checks the same invariants again for any caller.
        var list = recipients.ToList();
        if (list.Count == 0 || list.Count > (withBot ? FakeDiscordState.MaxGroupDmRecipients : FakeDiscordState.MaxGroupDmParticipants))
        {
            throw new ArgumentException(
                withBot
                    ? $"A group DM has between 1 and {FakeDiscordState.MaxGroupDmRecipients} recipients besides the bot."
                    : $"A group DM without the bot has between 1 and {FakeDiscordState.MaxGroupDmParticipants} participants.",
                nameof(recipients)
            );
        }

        if (list.Distinct().Count() != list.Count)
        {
            throw new ArgumentException("A group DM cannot list a recipient twice.", nameof(recipients));
        }

        if (list.Contains(_fake.ApplicationId))
        {
            throw new ArgumentException(
                withBot
                    ? "The bot is a participant of every group DM, not one of its recipients."
                    : "The bot is not part of this group DM: it cannot be one of its recipients.",
                nameof(recipients)
            );
        }

        if (name is not null)
        {
            var length = name.EnumerateRunes().Count();
            if (length is < 1 or > FakeDiscordState.MaxChannelNameLength)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(name),
                    length,
                    $"A group DM name is between 1 and {FakeDiscordState.MaxChannelNameLength} characters long."
                );
            }
        }

        var channel = SeedGuard.Unwrap(_fake.State.CreateGroupDmChannel(new CreateGroupDmChannelInput([.. list], name, id, withBot)));
        return new SeededDMChannel(_fake, channel.Id);
    }
}
