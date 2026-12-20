using System.Collections.Immutable;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Argument checks and failure mapping shared by the seed builders.</summary>
internal static class SeedGuard
{
    /// <summary>Rejects an explicit zero ID before anything is allocated or written.</summary>
    /// <param name="id">The optional explicit ID.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    public static void ValidateId(ulong? id)
    {
        if (id == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(id), id, "An explicit snowflake must be nonzero.");
        }
    }

    /// <summary>Validates the arguments of a seeded message and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="content">The message content.</param>
    /// <param name="authorId">The author.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The message ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ArgumentException">The components are not a structure Discord accepts, contain <see langword="null"/> or cannot be written by NetCord, the author is not the bot, or <see cref="SeededMessageOptions.ComponentsV2"/> is set with a content or without components.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the author is unknown, the ID was already assigned, or the channel already has 250 pinned messages.</exception>
    public static ulong CreateMessage(FakeDiscord fake, ulong channelId, string content, ulong authorId, ulong? id, SeededMessageOptions? options)
    {
        ArgumentNullException.ThrowIfNull(content);
        ValidateId(id);
        var (components, flags) = SeedComponents.Read(fake, content, authorId, options);
        fake.ThrowIfDisposed();

        var input = new CreateMessageInput(channelId, authorId, content, id, Pinned: options?.Pinned ?? false, Flags: flags, Components: components);
        return Unwrap(fake.State.CreateMessage(StateCaller.Fixture, input)).Id;
    }

    /// <summary>Validates the arguments of a seeded reaction and adds it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message ID.</param>
    /// <param name="emoji">A unicode emoji or a custom one written <c>name:id</c>.</param>
    /// <param name="userId">The reacting user.</param>
    /// <param name="burst">Whether it is a super reaction.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The message or the user does not exist in this fake, or the message already has 20 other emojis.</exception>
    public static void AddReaction(FakeDiscord fake, ulong channelId, ulong messageId, string emoji, ulong userId, bool burst)
    {
        ArgumentNullException.ThrowIfNull(emoji);
        if (!ReactionEmoji.TryParse(emoji, out var parsed))
        {
            throw new ArgumentException($"'{emoji}' is neither a unicode emoji nor a custom emoji written name:id.", nameof(emoji));
        }

        fake.ThrowIfDisposed();
        Unwrap(fake.State.AddReaction(StateCaller.Fixture, channelId, messageId, parsed, userId, burst));
    }

    /// <summary>Bans a user through the state, as the fixture caller: the operation of <c>PUT /guilds/{guild_id}/bans/{user_id}</c>, with no message purge.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="ownerId">The stored owner of the guild.</param>
    /// <param name="userId">The user to ban.</param>
    /// <param name="reason">The reason, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist in this fake, or the user owns the guild.</exception>
    public static void BanUser(FakeDiscord fake, ulong guildId, ulong ownerId, ulong userId, string? reason)
    {
        fake.ThrowIfDisposed();
        if (userId == fake.ApplicationId)
        {
            throw new ArgumentException("The bot cannot be banned by the seed, which lifts no ban.", nameof(userId));
        }

        var result = fake.State.BanGuildUser(StateCaller.Fixture, new BanUserInput(guildId, userId, reason));

        // Today only IsProtectedMember (the bot or the stored owner) yields MissingPermissions here, and the bot was refused above.
        // The owner check keeps that assumption honest: any other cause falls through to the generic description of Unwrap.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.MissingPermissions && userId == ownerId)
        {
            throw new InvalidOperationException($"User {userId} owns guild {guildId} and cannot be banned: the owner stays a member.");
        }

        Unwrap(result);
    }

    /// <summary>Removes a member through the state, as the fixture caller: the operation of <c>DELETE /guilds/{guild_id}/members/{user_id}</c>, with no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="ownerId">The stored owner of the guild.</param>
    /// <param name="userId">The member to remove.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist in this fake, the user is not a member, or the user owns the guild.</exception>
    public static void RemoveMember(FakeDiscord fake, ulong guildId, ulong ownerId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.RemoveGuildMember(StateCaller.Fixture, guildId, userId);

        // Only the owner protection yields MissingPermissions for the fixture caller (the bot rule is the route's alone).
        // The owner check keeps that assumption honest: any other cause falls through to the generic description of Unwrap.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.MissingPermissions && userId == ownerId)
        {
            throw new InvalidOperationException($"User {userId} owns guild {guildId} and cannot be removed: the owner stays a member.");
        }

        Unwrap(result);
    }

    /// <summary>Makes a user pin a message through the state, as the fixture caller: the operation of <c>PUT /channels/{channel_id}/messages/pins/{message_id}</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message to pin.</param>
    /// <param name="userId">The user who pins.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel, the message or the user does not exist in this fake, the user is not a participant of a private channel, the message is a system message
    /// that cannot be pinned, or the channel already has 250 pinned messages.
    /// </exception>
    public static void PinMessage(FakeDiscord fake, ulong channelId, ulong messageId, ulong userId)
    {
        fake.ThrowIfDisposed();
        Unwrap(fake.State.PinMessage(StateCaller.Fixture, channelId, messageId, userId));
    }

    /// <summary>
    /// Sets the permission overwrites of a command in a guild through the state, as the fixture caller, replacing the previous ones: the operation behind
    /// <c>PUT …/commands/{command_id}/permissions</c>, which a bot cannot call, with no REST request.
    /// </summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="commandId">A command of the guild, a global command, or the application ID.</param>
    /// <param name="permissions">The overwrites; the sequence is read once and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="permissions"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">There are more than 100 overwrites, one is <see langword="null"/>, has an undefined type, or repeats the type and ID of another.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild, the command, or the role, user or channel of an overwrite does not exist. Nothing is written.</exception>
    public static void SetCommandPermissions(FakeDiscord fake, ulong guildId, ulong commandId, IEnumerable<ApplicationCommandGuildPermissionProperties> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);

        var entries = ImmutableArray.CreateBuilder<CommandPermissionEntry>();
        var seen = new HashSet<(ApplicationCommandGuildPermissionType Type, ulong Id)>();
        foreach (var permission in permissions)
        {
            if (permission is null)
            {
                throw new ArgumentException("The permission overwrites of a command cannot contain null.", nameof(permissions));
            }

            if (permission.Type is not (ApplicationCommandGuildPermissionType.Role or ApplicationCommandGuildPermissionType.User or ApplicationCommandGuildPermissionType.Channel))
            {
                throw new ArgumentException($"Permission overwrite {permission.Id} has the undefined type {(int)permission.Type}: use Role, User or Channel.", nameof(permissions));
            }

            if (!seen.Add((permission.Type, permission.Id)))
            {
                throw new ArgumentException($"Permission overwrite {permission.Type} {permission.Id} is given twice: a command has one overwrite per role, user or channel.", nameof(permissions));
            }

            if (entries.Count == FakeDiscordState.MaxCommandPermissions)
            {
                throw new ArgumentException($"A command has at most {FakeDiscordState.MaxCommandPermissions} permission overwrites.", nameof(permissions));
            }

            entries.Add(new CommandPermissionEntry(permission.Id, (int)permission.Type, permission.Permission));
        }

        fake.ThrowIfDisposed();
        var result = fake.State.SetCommandPermissions(StateCaller.Fixture, fake.ApplicationId, guildId, commandId, entries.ToImmutable());
        if (!result.TryGetValue(out _))
        {
            var failure = result.Failure;
            throw failure.Kind switch
            {
                StateFailureKind.UnknownApplicationCommand => new InvalidOperationException(
                    $"Command {commandId} is neither a command of guild {guildId}, nor a global command, nor the application ID ({fake.ApplicationId})."),
                StateFailureKind.UnknownRole => new InvalidOperationException(
                    $"Role {failure.ResourceId} is not a role of guild {guildId}: a role overwrite names one of its roles, or {guildId} for @everyone."),
                StateFailureKind.UnknownChannel => new InvalidOperationException(
                    $"Channel {failure.ResourceId} is not a channel of guild {guildId}: a channel overwrite names one of its channels, or {guildId - 1} for all channels."),
                _ => Describe(failure),
            };
        }
    }

    /// <summary>Returns the value of a successful state result, or throws the seed-style error for its failure.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="result">The result.</param>
    /// <returns>The detached value.</returns>
    /// <exception cref="InvalidOperationException">The reference is unknown in this fake, or the membership already exists.</exception>
    public static T Unwrap<T>(StateResult<T> result)
        => result.TryGetValue(out var value) ? value : throw Describe(result.Failure);

    private static InvalidOperationException Describe(StateFailure failure)
    {
        var message = failure.Kind switch
        {
            StateFailureKind.MemberAlreadyExists => $"User {failure.ResourceId} is already a member of the guild.",
            StateFailureKind.UserBanned => $"User {failure.ResourceId} is banned from the guild and cannot be added until the ban is lifted through REST.",
            StateFailureKind.UnknownUser => $"User {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownGuild => $"Guild {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownChannel => $"Channel {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownRole => $"Role {failure.ResourceId} does not exist in this guild of this fake.",
            StateFailureKind.UnknownMember => $"Member {failure.ResourceId} does not exist in this guild of this fake.",
            StateFailureKind.UnknownMessage => $"Message {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.InvalidChannelParent => $"Category {failure.ResourceId} does not exist in this guild of this fake (it may have been deleted).",
            StateFailureKind.ChannelParentNotCategory => $"Channel {failure.ResourceId} is not a category.",
            StateFailureKind.ChannelCannotHaveParent => $"A category cannot have a parent ({failure.ResourceId}).",
            StateFailureKind.ChannelParentFull => $"Category {failure.ResourceId} already holds 50 channels.",
            StateFailureKind.MaxGuildChannels => $"Guild {failure.ResourceId} already has 500 channels.",
            StateFailureKind.MissingAccess => $"The bot cannot access resource {failure.ResourceId}.",
            StateFailureKind.MaxPins => $"Channel {failure.ResourceId} already has 250 pinned messages.",
            StateFailureKind.CannotExecuteOnSystemMessage => $"Message {failure.ResourceId} is a system message: this action does not apply to it.",
            StateFailureKind.MaxGroupDms => "The bot already belongs to 10 group DMs.",
            StateFailureKind.NotChannelRecipient => $"The user is not a participant of private channel {failure.ResourceId}: only the bot and the recipients of a DM or group DM write or react in it.",
            _ => failure.ToString(),
        };
        return new InvalidOperationException(message);
    }
}
