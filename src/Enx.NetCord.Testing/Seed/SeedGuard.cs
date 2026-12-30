using System.Collections.Immutable;
using System.Globalization;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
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

    /// <summary>Reads the feature names of a guild once, before anything reads the state.</summary>
    /// <param name="features">The names.</param>
    /// <param name="paramName">The name of the caller's parameter.</param>
    /// <returns>The names, in order; the state keeps each one once.</returns>
    /// <exception cref="ArgumentException">A name is <see langword="null"/>, empty or not made of <c>A-Z</c>, <c>0-9</c> and <c>_</c>.</exception>
    public static EquatableArray<string> ReadFeatures(IEnumerable<string> features, string paramName)
    {
        var names = features.ToImmutableArray();
        foreach (var name in names)
        {
            if (string.IsNullOrEmpty(name) || !name.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_'))
            {
                throw new ArgumentException(
                    $"'{name}' is not a guild feature name: Discord writes them in upper case, such as COMMUNITY.",
                    paramName
                );
            }
        }

        return new EquatableArray<string>(names);
    }

    /// <summary>Replaces the features of a guild through the state, as a fixture; no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="features">The complete set of features; read once and copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="features"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A name is <see langword="null"/>, empty or not made of <c>A-Z</c>, <c>0-9</c> and <c>_</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild does not exist in this fake.</exception>
    public static void SetFeatures(FakeDiscord fake, ulong guildId, IEnumerable<string> features)
    {
        ArgumentNullException.ThrowIfNull(features);
        var names = ReadFeatures(features, nameof(features));
        fake.ThrowIfDisposed();
        Unwrap(fake.State.SetGuildFeatures(guildId, names));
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
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> or <see cref="SeededMessageOptions.ReplyTo"/> is zero.</exception>
    /// <exception cref="ArgumentException">The components are not a structure Discord accepts, contain <see langword="null"/> or cannot be written by NetCord, they are set by an author who is not the bot, <see cref="SeededMessageOptions.ComponentsV2"/> is set with a content, without components, with stickers or with a poll, there are more than three stickers, or the poll is not one Discord accepts.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the author is unknown, the ID was already assigned, the channel already has 250 pinned messages, the replied-to message is not a message of the channel or is a system message, or a sticker is not one the author can send in this channel.</exception>
    public static ulong CreateMessage(
        FakeDiscord fake,
        ulong channelId,
        string content,
        ulong authorId,
        ulong? id,
        SeededMessageOptions? options
    )
    {
        ArgumentNullException.ThrowIfNull(content);
        ValidateId(id);
        var replyTo = options?.ReplyTo;
        if (replyTo == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), 0UL, "The message a reply targets has a nonzero ID.");
        }

        // Read once and copied, order and duplicates kept: the caller may change their collection afterwards.
        var stickers = options?.StickerIds?.ToArray() ?? [];
        if (stickers.Length > FakeDiscordState.MaxMessageStickers)
        {
            throw new ArgumentException($"A message has at most {FakeDiscordState.MaxMessageStickers} stickers.", nameof(options));
        }

        var (components, flags) = SeedComponents.Read(fake, content, authorId, options);
        if ((flags & MessageComponents.ComponentsV2Flag) != 0 && stickers.Length > 0)
        {
            throw new ArgumentException("A Components V2 message shows only its components: it cannot have stickers.", nameof(options));
        }

        var poll = SeedPolls.Read(options?.Poll);
        if ((flags & MessageComponents.ComponentsV2Flag) != 0 && poll is not null)
        {
            throw new ArgumentException("A Components V2 message shows only its components: it cannot have a poll.", nameof(options));
        }

        fake.ThrowIfDisposed();

        var input = new CreateMessageInput(
            channelId,
            authorId,
            content,
            id,
            Pinned: options?.Pinned ?? false,
            Flags: flags,
            Components: components,
            StickerIds: stickers.Length > 0 ? stickers : null,
            Poll: poll
        );
        if (replyTo is { } target)
        {
            // The channel is left out, so it is the message's own. A missing target always fails: a reply silently created
            // without its reference would hide a mistake of the test. Turning the ping off leaves every mention of the content.
            input = input with
            {
                Reference = new MessageReferenceInput(target, ChannelId: null, FailIfNotExists: true),
                AllowedMentions = options!.MentionRepliedUser
                    ? null
                    : new AllowedMentionsValue(
                        ParseUsers: true,
                        ParseRoles: true,
                        ParseEveryone: true,
                        Users: [],
                        Roles: [],
                        RepliedUser: false
                    ),
            };
        }

        var result = fake.State.CreateMessage(StateCaller.Fixture, input);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownMessageReference)
        {
            throw new InvalidOperationException(
                $"Message {replyTo} is not a message of channel {channelId}: a reply targets an existing message of the same channel, and never an ephemeral one."
            );
        }

        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.CannotReplyToSystemMessage)
        {
            throw new InvalidOperationException($"Message {replyTo} is a system message: Discord refuses a reply to it.");
        }

        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.InvalidStickerSent)
        {
            throw new InvalidOperationException(
                $"Sticker {result.Failure.ResourceId} cannot be sent in channel {channelId}: a message takes available stickers of this fake, and a message of the bot only those of the guild of its channel."
            );
        }

        return UnwrapInChannel(fake, result).Id;
    }

    /// <summary>Validates the arguments of a seeded role and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="name">The role name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings of the role, or <see langword="null"/> for none.</param>
    /// <returns>The role ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild does not exist, it already has 250 roles, or the ID was already assigned.</exception>
    public static ulong CreateRole(FakeDiscord fake, ulong guildId, string name, ulong? id, SeededRoleOptions? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        ValidateId(id);
        fake.ThrowIfDisposed();

        // NetCord's Color holds three bytes and any permission bit is kept, as the route does: no setting is refused.
        var input = new CreateRoleInput(
            guildId,
            name,
            id,
            Permissions: (ulong)(options?.Permissions ?? 0),
            Color: options?.Color.RawValue ?? 0,
            Hoist: options?.Hoist ?? false,
            Mentionable: options?.Mentionable ?? false,
            AboveBot: options?.AboveBot ?? false
        );
        return Unwrap(fake.State.CreateRole(StateCaller.Fixture, input)).Id;
    }

    /// <summary>Replaces the permissions of a role through the state, as the fixture caller: the operation of <c>PATCH /guilds/{guild_id}/roles/{role_id}</c>, with no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="roleId">The role; the guild ID names <c>@everyone</c>.</param>
    /// <param name="permissions">The permissions the role grants.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild does not exist, or the role is not a role of the guild.</exception>
    public static void SetRolePermissions(FakeDiscord fake, ulong guildId, ulong roleId, Permissions permissions)
    {
        fake.ThrowIfDisposed();
        Unwrap(fake.State.UpdateGuildRole(StateCaller.Fixture, new UpdateRoleInput(guildId, roleId, Permissions: (ulong)permissions)));
    }

    /// <summary>Sets whether a user accepts direct messages from the bot; no fact, no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="userId">The user, other than the bot.</param>
    /// <param name="accepts">Whether the bot can send direct messages to the user.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="ArgumentException">The user is the bot.</exception>
    /// <exception cref="InvalidOperationException">The user does not exist in this fake.</exception>
    public static void SetAcceptsDirectMessages(FakeDiscord fake, ulong userId, bool accepts)
    {
        fake.ThrowIfDisposed();
        if (userId == fake.ApplicationId)
        {
            throw new ArgumentException("The bot does not send direct messages to itself: pass another user.", nameof(userId));
        }

        Unwrap(fake.State.SetAcceptsDirectMessages(userId, accepts));
    }

    /// <summary>
    /// Replaces the permission overwrite of a target in a channel through the state, as the fixture caller: the operation of
    /// <c>PUT /channels/{channel_id}/permissions/{overwrite_id}</c>, with no REST request.
    /// </summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="targetId">A role of the guild of the channel or a user of this fake.</param>
    /// <param name="allow">The permissions granted.</param>
    /// <param name="deny">The permissions refused.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel no longer exists, the target is unknown, or the channel already has 1000 overwrites.</exception>
    public static void SetPermissionOverwrite(FakeDiscord fake, ulong channelId, ulong targetId, Permissions allow, Permissions deny)
    {
        fake.ThrowIfDisposed();
        var input = new PermissionOverwriteInput(targetId, Kind: null, (ulong)allow, (ulong)deny);
        var result = fake.State.SetChannelOverwrite(StateCaller.Fixture, channelId, input);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownUser)
        {
            throw new InvalidOperationException(
                $"{targetId} is neither a role of the guild of channel {channelId} nor a user of this fake: a permission overwrite applies to one of them."
            );
        }

        Unwrap(result);
    }

    /// <summary>Removes the permission overwrite of a target from a channel through the state, as the fixture caller; no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="targetId">The role or user of the overwrite.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel no longer exists, or it has no overwrite for the target.</exception>
    public static void RemovePermissionOverwrite(FakeDiscord fake, ulong channelId, ulong targetId)
    {
        fake.ThrowIfDisposed();
        Unwrap(fake.State.DeleteChannelOverwrite(StateCaller.Fixture, channelId, targetId));
    }

    /// <summary>Validates the arguments of a seeded guild emoji and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="name">The emoji name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The emoji ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name has a character that an emoji name cannot have.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or the name is out of bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild, a role or the uploader does not exist, or the ID was already assigned.</exception>
    public static ulong CreateGuildEmoji(FakeDiscord fake, ulong guildId, string name, ulong? id, SeededEmojiOptions? options)
    {
        ValidateEmojiName(name);
        ValidateId(id);
        var roles = options?.Roles?.ToArray();
        fake.ThrowIfDisposed();

        var input = new CreateGuildEmojiInput(
            guildId,
            name,
            id,
            options?.CreatorId,
            roles,
            options?.Animated ?? false,
            options?.Available ?? true
        );
        return Unwrap(fake.State.CreateGuildEmoji(StateCaller.Fixture, input)).Id;
    }

    /// <summary>Validates the arguments of a seeded application emoji and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="name">The emoji name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The emoji ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name has a character that an emoji name cannot have, or an option has no object for an application emoji.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or the name is out of bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The uploader does not exist, the name is taken, there are 2000 emojis, or the ID was already assigned.</exception>
    public static ulong CreateApplicationEmoji(FakeDiscord fake, string name, ulong? id, SeededEmojiOptions? options)
    {
        ValidateEmojiName(name);
        ValidateId(id);
        if (options?.Roles is { Count: > 0 })
        {
            throw new ArgumentException("An application emoji has no roles.", nameof(options));
        }

        if (options is { Available: false })
        {
            throw new ArgumentException("An application emoji is always available.", nameof(options));
        }

        fake.ThrowIfDisposed();

        var input = new CreateApplicationEmojiInput(fake.ApplicationId, name, id, options?.CreatorId, options?.Animated ?? false);
        return Unwrap(fake.State.CreateApplicationEmoji(StateCaller.Fixture, input)).Id;
    }

    /// <summary>Validates the arguments of a seeded guild sticker and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild.</param>
    /// <param name="name">The sticker name.</param>
    /// <param name="id">An explicit nonzero ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The sticker ID.</returns>
    /// <exception cref="ArgumentNullException">The name or the description is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or a value is out of bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the uploader does not exist, or the ID was already assigned.</exception>
    public static ulong CreateGuildSticker(FakeDiscord fake, ulong guildId, string name, ulong? id, SeededStickerOptions? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        options ??= new SeededStickerOptions();
        var description = options.Description;
        ArgumentNullException.ThrowIfNull(description, nameof(options));
        var tags = options.Tags ?? name;

        ValidateLength(name, StickerRules.MinNameLength, StickerRules.MaxNameLength, nameof(name), "A sticker name");
        if (description.Length > 0)
        {
            ValidateLength(
                description,
                StickerRules.MinDescriptionLength,
                StickerRules.MaxDescriptionLength,
                nameof(options),
                "A sticker description that is not empty"
            );
        }

        ValidateLength(tags, StickerRules.MinTagsLength, StickerRules.MaxTagsLength, nameof(options), "The tag list of a sticker");
        if (!Enum.IsDefined(options.Format))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Format, "This is not a sticker format.");
        }

        ValidateId(id);
        fake.ThrowIfDisposed();

        var input = new CreateGuildStickerInput(
            guildId,
            name,
            description,
            tags,
            (int)options.Format,
            id,
            options.CreatorId,
            options.Available
        );
        return Unwrap(fake.State.CreateGuildSticker(StateCaller.Fixture, input)).Id;
    }

    // Counted in code points, as the REST routes do.
    private static void ValidateLength(string value, int minLength, int maxLength, string parameterName, string what)
    {
        var length = value.EnumerateRunes().Count();
        if (length < minLength || length > maxLength)
        {
            throw new ArgumentOutOfRangeException(parameterName, length, $"{what} is between {minLength} and {maxLength} characters long.");
        }
    }

    private static void ValidateEmojiName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length is < EmojiRules.MinNameLength or > EmojiRules.MaxNameLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(name),
                name.Length,
                $"An emoji name is between {EmojiRules.MinNameLength} and {EmojiRules.MaxNameLength} characters long."
            );
        }

        if (!name.All(EmojiRules.IsNameCharacter))
        {
            throw new ArgumentException($"'{name}' is not an emoji name: only A-Z, a-z, 0-9 and _ are allowed.", nameof(name));
        }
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
    /// <exception cref="InvalidOperationException">
    /// The message or the user does not exist in this fake, the custom emoji of a new reaction does not exist in this fake, or the message already
    /// has 20 other emojis.
    /// </exception>
    public static void AddReaction(FakeDiscord fake, ulong channelId, ulong messageId, string emoji, ulong userId, bool burst)
    {
        var parsed = ReadEmoji(emoji);
        fake.ThrowIfDisposed();
        var result = fake.State.AddReaction(StateCaller.Fixture, channelId, messageId, parsed, userId, burst);

        // The fixture caller only meets this refusal for a custom emoji that does not exist: what was parsed is an emoji.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownEmoji)
        {
            throw new InvalidOperationException(
                $"Custom emoji {result.Failure.ResourceId} does not exist in this fake: seed it with SeededGuild.Emoji or DiscordSeed.ApplicationEmoji before reacting with it."
            );
        }

        UnwrapInChannel(fake, result);
    }

    /// <summary>Removes a user's reaction through the state, as the fixture caller: the operation of <c>DELETE …/reactions/{emoji_name}/{user_id}</c>, which must remove something.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message ID.</param>
    /// <param name="emoji">A unicode emoji or a custom one written <c>name:id</c>.</param>
    /// <param name="userId">The user whose reaction is removed.</param>
    /// <param name="burst">Whether it is the super reaction that is removed.</param>
    /// <exception cref="ArgumentNullException"><paramref name="emoji"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="emoji"/> is neither a unicode emoji nor <c>name:id</c>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the message does not exist in this fake, or the user has no such reaction on it.</exception>
    public static void RemoveReaction(FakeDiscord fake, ulong channelId, ulong messageId, string emoji, ulong userId, bool burst)
    {
        var parsed = ReadEmoji(emoji);
        fake.ThrowIfDisposed();

        // The route succeeds when there is nothing to remove; a gesture of a test must do something.
        if (!Unwrap(fake.State.RemoveReaction(StateCaller.Fixture, channelId, messageId, parsed, userId, burst)))
        {
            var kind = burst ? "super reaction" : "reaction";
            throw new InvalidOperationException($"User {userId} has no {kind} {emoji} on message {messageId}.");
        }
    }

    /// <summary>Makes a user start typing through the state, as the fixture caller: the operation of <c>POST /channels/{channel_id}/typing</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="userId">The user who types.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the user does not exist in this fake, or the user is not a participant of a private channel.</exception>
    public static void TriggerTyping(FakeDiscord fake, ulong channelId, ulong userId)
    {
        fake.ThrowIfDisposed();
        UnwrapInChannel(fake, fake.State.TriggerTyping(StateCaller.Fixture, channelId, userId));
    }

    /// <summary>Replaces the content of a message through the state, as the fixture caller: the operation of <c>PATCH /channels/{channel_id}/messages/{message_id}</c>, on behalf of its author.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message to edit.</param>
    /// <param name="content">The new content.</param>
    /// <exception cref="ArgumentNullException"><paramref name="content"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The channel or the message does not exist in this fake, the message has a poll, it would be left empty, or it is a Components V2 message
    /// given a content.
    /// </exception>
    public static void EditMessage(FakeDiscord fake, ulong channelId, ulong messageId, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        fake.ThrowIfDisposed();

        // The content alone: no embed, attachment, component nor flag is sent, and the mentions are rebuilt with the default permissions.
        var input = new EditMessageInput(channelId, messageId, ChangeContent: true, Content: content);
        var result = fake.State.EditMessage(StateCaller.Fixture, input);

        // With such an input, the only component refusal is a content given to a Components V2 message.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.InvalidMessageComponents)
        {
            throw new InvalidOperationException(
                $"Message {messageId} is a Components V2 message: it shows only its components and cannot be given a content."
            );
        }

        Unwrap(result);
    }

    /// <summary>Records the vote of a user through the state, as the fixture caller; no REST route votes.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message with the poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the vote, or the user already voted for this answer.</exception>
    public static void AddPollVote(FakeDiscord fake, ulong channelId, ulong messageId, int answerId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.AddPollVote(StateCaller.Fixture, channelId, messageId, answerId, userId);
        if (!UnwrapVote(fake, result, messageId, answerId, userId))
        {
            throw new InvalidOperationException($"User {userId} has already voted for answer {answerId} of message {messageId}.");
        }
    }

    /// <summary>Removes the vote of a user through the state, as the fixture caller; no REST route removes one.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message with the poll.</param>
    /// <param name="answerId">The answer, 1 for the first one.</param>
    /// <param name="userId">The voter.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The state refused the removal, or the user has no vote for this answer.</exception>
    public static void RemovePollVote(FakeDiscord fake, ulong channelId, ulong messageId, int answerId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.RemovePollVote(StateCaller.Fixture, channelId, messageId, answerId, userId);
        if (!UnwrapVote(fake, result, messageId, answerId, userId))
        {
            throw new InvalidOperationException($"User {userId} has no vote for answer {answerId} of message {messageId}.");
        }
    }

    /// <summary>Ends a poll through the state, as the fixture caller: the operation of <c>POST …/polls/{message_id}/expire</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message with the poll.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the message does not exist, the message has no poll, or the poll has ended.</exception>
    public static void EndPoll(FakeDiscord fake, ulong channelId, ulong messageId)
    {
        fake.ThrowIfDisposed();
        Unwrap(fake.State.EndPoll(StateCaller.Fixture, channelId, messageId));
    }

    // The two refusals of a vote whose description needs what the failure does not carry.
    private static bool UnwrapVote(FakeDiscord fake, StateResult<bool> result, ulong messageId, int answerId, ulong userId)
    {
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownPollAnswer)
        {
            throw new InvalidOperationException(
                $"The poll of message {messageId} has no answer {answerId}: its answers are 1 to {result.Failure.Limit}."
            );
        }

        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.PollSingleAnswer)
        {
            throw new InvalidOperationException(
                $"The poll of message {messageId} allows one answer per user: remove the vote of user {userId} for answer {result.Failure.Index} first."
            );
        }

        return UnwrapInChannel(fake, result);
    }

    /// <summary>Deletes a message through the state, as the fixture caller: the operation of <c>DELETE /channels/{channel_id}/messages/{message_id}</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="messageId">The message to delete.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> when the author deletes it.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the message does not exist in this fake, the message is a system message that cannot be deleted, or the moderator is not a member of the guild.</exception>
    public static void DeleteMessage(FakeDiscord fake, ulong channelId, ulong messageId, ulong? moderatorId = null, string? reason = null)
    {
        reason = ReadModeratorReason(moderatorId, reason);
        fake.ThrowIfDisposed();

        // A channel that no longer exists, or has no guild, is left to the operation and signed by nobody.
        using var origin = fake.State.FindChannel(channelId)?.GuildId is { } guildId
            ? ActAsModerator(fake, guildId, moderatorId, reason)
            : fake.State.ActAs(null);
        Unwrap(fake.State.DeleteMessage(StateCaller.Fixture, channelId, messageId));
    }

    /// <summary>Bans a user through the state, as the fixture caller: the operation of <c>PUT /guilds/{guild_id}/bans/{user_id}</c>, with no message purge.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="ownerId">The stored owner of the guild.</param>
    /// <param name="userId">The user to ban.</param>
    /// <param name="reason">The reason, or <see langword="null"/> for none.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot, or <paramref name="reason"/> is too long.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist in this fake, the user owns the guild, or the moderator is not a member.</exception>
    public static void BanUser(FakeDiscord fake, ulong guildId, ulong ownerId, ulong userId, string? reason, ulong? moderatorId)
    {
        reason = ReadAuditLogReason(reason);
        fake.ThrowIfDisposed();
        if (userId == fake.ApplicationId)
        {
            throw new ArgumentException("The bot cannot be banned by the seed, which lifts no ban.", nameof(userId));
        }

        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        var result = fake.State.BanGuildUser(StateCaller.Fixture, new BanUserInput(guildId, userId, reason));

        // The fixture caller is never judged: only the bot (refused above) and the stored owner yield MissingPermissions here.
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
    /// <param name="moderatorId">The member who kicks, or <see langword="null"/> when the member leaves.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist in this fake, the user or the moderator is not a member, or the user owns the guild.</exception>
    public static void RemoveMember(FakeDiscord fake, ulong guildId, ulong ownerId, ulong userId, ulong? moderatorId, string? reason)
    {
        reason = ReadModeratorReason(moderatorId, reason);
        fake.ThrowIfDisposed();
        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        var result = fake.State.RemoveGuildMember(StateCaller.Fixture, guildId, userId);

        // Only the owner protection yields MissingPermissions for the fixture caller, which no permission nor hierarchy judges.
        // The owner check keeps that assumption honest: any other cause falls through to the generic description of Unwrap.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.MissingPermissions && userId == ownerId)
        {
            throw new InvalidOperationException($"User {userId} owns guild {guildId} and cannot be removed: the owner stays a member.");
        }

        Unwrap(result);
    }

    // The reason of a gesture, checked before anything: the same bound and count as the X-Audit-Log-Reason header of a route.
    private static string? ReadAuditLogReason(string? reason)
    {
        var normalized = FakeDiscordState.NormalizeAuditLogReason(reason);
        var length = normalized?.EnumerateRunes().Count() ?? 0;
        return length <= FakeDiscordState.MaxAuditLogReasonLength
            ? normalized
            : throw new ArgumentException(
                $"The audit log reason is {length} characters long: the maximum is {FakeDiscordState.MaxAuditLogReasonLength}.",
                nameof(reason)
            );
    }

    // The reason of a gesture that only a moderator signs: the bound first, then a reason without anybody to sign it.
    private static string? ReadModeratorReason(ulong? moderatorId, string? reason)
    {
        reason = ReadAuditLogReason(reason);
        return reason is not null && moderatorId is null
            ? throw new ArgumentException("An audit log reason needs a moderator: pass moderatorId.", nameof(reason))
            : reason;
    }

    // The origin of a gesture: the moderator it names, who must be a member (neither their permissions nor the hierarchy are judged), or
    // nobody, so that the gesture writes no entry.
    private static FakeDiscordState.AuditOriginScope ActAsModerator(FakeDiscord fake, ulong guildId, ulong? moderatorId, string? reason)
    {
        if (moderatorId is not { } moderator)
        {
            return fake.State.ActAs(null);
        }

        return fake.State.FindMember(guildId, moderator) is not null
            ? fake.State.ActAs(new AuditOrigin(moderator, reason))
            : throw new InvalidOperationException($"User {moderator} is not a member of guild {guildId} and cannot act as a moderator.");
    }

    /// <summary>Validates the arguments of a seeded member, then creates the user and the membership through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="username">The username.</param>
    /// <param name="id">An explicit nonzero user ID, or <see langword="null"/> to allocate one.</param>
    /// <param name="options">The settings of the member, or <see langword="null"/> for none.</param>
    /// <returns>The user ID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="username"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A role of the options is <c>@everyone</c>, or their invite code is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="id"/> is zero, or the nickname or the timeout of the options is out of bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or a role does not exist, the member would be a timed out administrator, the invite is not live, or the ID was already assigned.</exception>
    public static ulong CreateUserAndMember(FakeDiscord fake, ulong guildId, string username, ulong? id, SeededMemberOptions? options)
    {
        ArgumentNullException.ThrowIfNull(username);
        ValidateId(id);
        var fixture = ReadMemberOptions(guildId, options);
        fake.ThrowIfDisposed();

        var result = fake.State.CreateUserAndMember(StateCaller.Fixture, guildId, new CreateUserInput(username, id), fixture);
        return UnwrapNewMember(result, guildId, fixture.InviteCode).UserId;
    }

    /// <summary>Validates the settings of a seeded member, then adds an existing user to the guild through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The user.</param>
    /// <param name="options">The settings of the member, or <see langword="null"/> for none.</param>
    /// <returns><paramref name="userId"/>.</returns>
    /// <exception cref="ArgumentException">A role of the options is <c>@everyone</c>, or their invite code is empty or given for the bot.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The nickname or the timeout of the options is out of bounds.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild, the user or a role does not exist, the user is already a member or banned, the member would be a timed out administrator, or the invite is not live.</exception>
    public static ulong AddMember(FakeDiscord fake, ulong guildId, ulong userId, SeededMemberOptions? options)
    {
        var fixture = ReadMemberOptions(guildId, options);
        if (fixture.InviteCode is not null && userId == fake.ApplicationId)
        {
            throw new ArgumentException("The bot does not join a guild through an invite: leave InviteCode null.", nameof(options));
        }

        fake.ThrowIfDisposed();

        var input = new AddMemberInput(
            guildId,
            userId,
            fixture.Nick,
            fixture.RoleIds,
            fixture.JoinedAt,
            fixture.TimedOutFor,
            fixture.InviteCode
        );
        return UnwrapNewMember(fake.State.AddMember(StateCaller.Fixture, input), guildId, fixture.InviteCode).UserId;
    }

    /// <summary>Validates the arguments of a seeded invite and creates it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The channel.</param>
    /// <param name="inviterId">The user who creates the invite.</param>
    /// <param name="options">The settings, or <see langword="null"/> for the defaults of the route.</param>
    /// <returns>The code of the invite.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The lifetime, the maximum uses or the uses are out of bounds.</exception>
    /// <exception cref="ArgumentException">The invite would be born used up.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the inviter does not exist, or the invite would already be expired.</exception>
    public static string CreateInvite(FakeDiscord fake, ulong channelId, ulong inviterId, SeededInviteOptions? options)
    {
        var maxAge = options?.MaxAge ?? TimeSpan.FromSeconds(FakeDiscordState.DefaultInviteMaxAge);
        if (
            maxAge < TimeSpan.Zero
            || maxAge.Ticks % TimeSpan.TicksPerSecond != 0
            || maxAge > TimeSpan.FromSeconds(FakeDiscordState.MaxInviteMaxAge)
        )
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                maxAge,
                $"An invite lasts a whole number of seconds, from 0 (it never expires) to {FakeDiscordState.MaxInviteMaxAge}."
            );
        }

        var maxUses = options?.MaxUses ?? 0;
        if (maxUses is < 0 or > FakeDiscordState.MaxInviteMaxUses)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                maxUses,
                $"An invite is limited to {FakeDiscordState.MaxInviteMaxUses} uses at most; 0 means unlimited."
            );
        }

        var uses = options?.Uses ?? 0;
        if (uses < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), uses, "An invite cannot have been used a negative number of times.");
        }

        if (maxUses > 0 && uses >= maxUses)
        {
            throw new ArgumentException(
                $"An invite used {uses} times out of {maxUses} no longer exists: seed fewer uses, then let a member join through it.",
                nameof(options)
            );
        }

        var input = new CreateInviteInput(
            channelId,
            inviterId,
            (int)maxAge.TotalSeconds,
            maxUses,
            options?.Temporary ?? false,
            Unique: true,
            Uses: uses,
            CreatedAt: options?.CreatedAt?.ToUniversalTime()
        );
        fake.ThrowIfDisposed();

        // The invite names its inviter, who signs its audit log entry.
        using var origin = fake.State.ActAs(new AuditOrigin(inviterId, Reason: null));
        var result = fake.State.CreateChannelInvite(StateCaller.Fixture, input);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.InviteAlreadyExpired)
        {
            throw new InvalidOperationException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"An invite created at {input.CreatedAt:O} that lasts {input.MaxAge} seconds is already expired at the clock of this fake."
                )
            );
        }

        return Unwrap(result).Invite.Code;
    }

    /// <summary>Deletes an invite of a guild through the state, as the fixture caller: the operation of <c>DELETE /invites/{code}</c>, with no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild the invite belongs to.</param>
    /// <param name="code">The invite code.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="code"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The code is not a live invite of the guild, or the moderator is not a member of the guild.</exception>
    public static void DeleteInvite(FakeDiscord fake, ulong guildId, string code, ulong? moderatorId, string? reason)
    {
        reason = ReadModeratorReason(moderatorId, reason);
        ArgumentNullException.ThrowIfNull(code);
        fake.ThrowIfDisposed();

        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        var result = fake.State.DeleteInvite(StateCaller.Fixture, code, guildId);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownInvite)
        {
            throw NotALiveInvite(code, guildId);
        }

        Unwrap(result);
    }

    private static InvalidOperationException NotALiveInvite(string code, ulong guildId) =>
        new(
            $"Invite '{code}' is not a live invite of guild {guildId}: it does not exist, belongs to another guild, has expired or was used up."
        );

    /// <summary>Replaces the roles of a member through the state, as the fixture caller: the operation of <c>PATCH /guilds/{guild_id}/members/{user_id}</c>, with no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The member.</param>
    /// <param name="roleIds">The complete list of roles; read once and copied.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="roleIds"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A role is <c>@everyone</c>, or <paramref name="reason"/> is too long or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild, the user or a role does not exist, or the user or the moderator is not a member.</exception>
    public static void SetMemberRoles(
        FakeDiscord fake,
        ulong guildId,
        ulong userId,
        IEnumerable<ulong> roleIds,
        ulong? moderatorId,
        string? reason
    )
    {
        reason = ReadModeratorReason(moderatorId, reason);
        ArgumentNullException.ThrowIfNull(roleIds);
        var roles = ReadMemberRoles(guildId, roleIds, nameof(roleIds));
        fake.ThrowIfDisposed();

        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        Unwrap(fake.State.UpdateGuildMember(StateCaller.Fixture, new UpdateMemberInput(guildId, userId, RoleIds: roles)));
    }

    /// <summary>Sets or removes the nickname of a member through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The member.</param>
    /// <param name="nickname">The nickname; <see langword="null"/> or empty removes it.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nickname"/> is too long.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist, or the user or the moderator is not a member.</exception>
    public static void SetMemberNickname(
        FakeDiscord fake,
        ulong guildId,
        ulong userId,
        string? nickname,
        ulong? moderatorId,
        string? reason
    )
    {
        reason = ReadModeratorReason(moderatorId, reason);
        var nick = ReadMemberNickname(nickname, nameof(nickname));
        fake.ThrowIfDisposed();

        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        Unwrap(fake.State.UpdateGuildMember(StateCaller.Fixture, new UpdateMemberInput(guildId, userId, Nick: Change<string>.To(nick))));
    }

    /// <summary>Times a member out, or lifts the timeout, through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="ownerId">The stored owner of the guild.</param>
    /// <param name="userId">The member.</param>
    /// <param name="duration">The duration from the clock's instant; <see langword="null"/> lifts the timeout.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="duration"/> is out of bounds.</exception>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist, the user or the moderator is not a member, or the member cannot be timed out.</exception>
    public static void SetMemberTimeout(
        FakeDiscord fake,
        ulong guildId,
        ulong ownerId,
        ulong userId,
        TimeSpan? duration,
        ulong? moderatorId,
        string? reason
    )
    {
        reason = ReadModeratorReason(moderatorId, reason);
        var timeout = ReadMemberTimeout(duration, nameof(duration));
        fake.ThrowIfDisposed();

        var input = timeout is null
            ? new UpdateMemberInput(guildId, userId, CommunicationDisabledUntil: Change<DateTimeOffset?>.To(null))
            : new UpdateMemberInput(guildId, userId, TimeoutDuration: timeout);
        using var origin = ActAsModerator(fake, guildId, moderatorId, reason);
        var result = fake.State.UpdateGuildMember(StateCaller.Fixture, input);

        // For the fixture caller, only the owner and the administrators yield MissingPermissions here.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.MissingPermissions)
        {
            throw new InvalidOperationException(
                userId == ownerId
                    ? $"User {userId} owns guild {guildId} and cannot be timed out."
                    : $"User {userId} has the ADMINISTRATOR permission in guild {guildId} and cannot be timed out."
            );
        }

        Unwrap(result);
    }

    /// <summary>
    /// Puts a member in a voice or stage channel through the state, as the fixture caller. The bot is only moved: its session and its self
    /// flags are its own, so it takes no options and must already be in voice.
    /// </summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The voice or stage channel.</param>
    /// <param name="userId">The member.</param>
    /// <param name="options">The self flags, or <see langword="null"/> for neither.</param>
    /// <exception cref="ArgumentException"><paramref name="userId"/> is the bot and <paramref name="options"/> is not <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the user does not exist, the user is not a member, or is the bot outside of voice.</exception>
    public static void JoinVoice(FakeDiscord fake, ulong channelId, ulong userId, SeededVoiceStateOptions? options)
    {
        var bot = userId == fake.ApplicationId;
        if (bot && options is not null)
        {
            throw new ArgumentException(
                "The self mute and deafen flags of the bot are its own: pass no options to move it.",
                nameof(options)
            );
        }

        fake.ThrowIfDisposed();
        VoiceSelfFlags? flags = bot ? null : new VoiceSelfFlags(options?.SelfMute ?? false, options?.SelfDeaf ?? false);
        var result = fake.State.JoinVoiceChannel(StateCaller.Fixture, channelId, userId, flags);

        // Only the move without flags, the bot's, needs a voice state.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UserNotConnectedToVoice)
        {
            throw new InvalidOperationException(
                "The bot joins a voice channel through its own Gateway client (opcode 4): the seed only moves or disconnects it once it is in voice."
            );
        }

        Unwrap(result);
    }

    /// <summary>Takes a member out of a voice or stage channel through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="channelId">The voice or stage channel.</param>
    /// <param name="userId">The member.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The channel or the user does not exist, or the user is not in this channel.</exception>
    public static void LeaveVoice(FakeDiscord fake, ulong channelId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.LeaveVoiceChannel(StateCaller.Fixture, channelId, userId);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UserNotConnectedToVoice)
        {
            throw new InvalidOperationException($"User {userId} is not in voice channel {channelId}.");
        }

        Unwrap(result);
    }

    /// <summary>Mutes or unmutes a member in voice through the state, as the fixture caller: the operation of <c>PATCH /guilds/{guild_id}/members/{user_id}</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The member.</param>
    /// <param name="mute">Whether the member is muted by the guild.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist, the user or the moderator is not a member, or the user is not in voice.</exception>
    public static void SetMemberMute(FakeDiscord fake, ulong guildId, ulong userId, bool mute, ulong? moderatorId, string? reason) =>
        SetMemberVoice(fake, new UpdateMemberInput(guildId, userId, Mute: mute), moderatorId, reason);

    /// <summary>Deafens or undeafens a member in voice through the state, as the fixture caller: the operation of <c>PATCH /guilds/{guild_id}/members/{user_id}</c>.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="userId">The member.</param>
    /// <param name="deaf">Whether the member is deafened by the guild.</param>
    /// <param name="moderatorId">The member who signs the audit log entry, or <see langword="null"/> to write none.</param>
    /// <param name="reason">The reason of the audit log entry, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is too long, or given without a moderator.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild or the user does not exist, the user or the moderator is not a member, or the user is not in voice.</exception>
    public static void SetMemberDeaf(FakeDiscord fake, ulong guildId, ulong userId, bool deaf, ulong? moderatorId, string? reason) =>
        SetMemberVoice(fake, new UpdateMemberInput(guildId, userId, Deaf: deaf), moderatorId, reason);

    private static void SetMemberVoice(FakeDiscord fake, UpdateMemberInput input, ulong? moderatorId, string? reason)
    {
        reason = ReadModeratorReason(moderatorId, reason);
        fake.ThrowIfDisposed();
        using var origin = ActAsModerator(fake, input.GuildId, moderatorId, reason);
        var result = fake.State.UpdateGuildMember(StateCaller.Fixture, input);
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UserNotConnectedToVoice)
        {
            throw new InvalidOperationException(
                $"User {input.UserId} is not in a voice channel of guild {input.GuildId}: a member is muted or deafened by the guild only while connected to voice."
            );
        }

        Unwrap(result);
    }

    /// <summary>Validates the arguments of a seeded presence, then sets it through the state, as the fixture caller.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="userId">The user.</param>
    /// <param name="status">The status.</param>
    /// <param name="options">The activities and clients, or <see langword="null"/>; each sequence is read once and copied.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="userId"/> is the bot, <paramref name="status"/> is invisible or undefined, an activity or a platform is invalid, or an
    /// offline presence has activities or platforms.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The user does not exist in this fake.</exception>
    public static void SetPresence(FakeDiscord fake, ulong userId, UserStatusType status, SeededPresenceOptions? options)
    {
        if (userId == fake.ApplicationId)
        {
            throw new ArgumentException(
                "The bot sets its own presence through the Gateway (IDENTIFY, opcode 3), not through the seed.",
                nameof(userId)
            );
        }

        if (status == UserStatusType.Invisible)
        {
            throw new ArgumentException("An invisible user is seen offline by everyone else: use UserStatusType.Offline.", nameof(status));
        }

        if (!Enum.IsDefined(status))
        {
            throw new ArgumentException($"The status {status} is not a status Discord defines.", nameof(status));
        }

        var activities = ReadActivities(options?.Activities);
        var platforms = ReadPlatforms(options?.Platforms);

        PresenceValue? presence = null;
        if (status == UserStatusType.Offline)
        {
            if (activities.Count > 0 || platforms.Count > 0)
            {
                throw new ArgumentException("An offline user has no activity and no active platform.", nameof(options));
            }
        }
        else
        {
            presence = new PresenceValue(
                status switch
                {
                    UserStatusType.Online => PresenceStatus.Online,
                    UserStatusType.Idle => PresenceStatus.Idle,
                    _ => PresenceStatus.DoNotDisturb,
                },
                EquatableArray<ActivityValue>.From(activities),
                platforms.Count == 0
                    ? EquatableArray<PresencePlatform>.From([PresencePlatform.Desktop])
                    : EquatableArray<PresencePlatform>.From(platforms)
            );
        }

        fake.ThrowIfDisposed();
        Unwrap(fake.State.SetPresence(StateCaller.Fixture, new SetPresenceInput(userId, presence)));
    }

    // The creation instant is the state's to assign.
    private static List<ActivityValue> ReadActivities(IEnumerable<SeededActivity>? activities)
    {
        var values = new List<ActivityValue>();
        foreach (var activity in activities ?? [])
        {
            if (activity is null || activity.Name.Length == 0 || !Enum.IsDefined(activity.Type))
            {
                throw new ArgumentException("An activity has a name and a type Discord defines.", "options");
            }

            values.Add(
                new ActivityValue(activity.Name, (int)activity.Type, activity.State, activity.Details, activity.Url, CreatedAt: default)
            );
        }

        return values;
    }

    // In the order of the enumeration, whatever the order given: two lists of the same platforms are the same presence.
    private static SortedSet<PresencePlatform> ReadPlatforms(IEnumerable<Platform>? platforms)
    {
        var values = new SortedSet<PresencePlatform>();
        foreach (var platform in platforms ?? [])
        {
            PresencePlatform? value = platform switch
            {
                Platform.Desktop => PresencePlatform.Desktop,
                Platform.Mobile => PresencePlatform.Mobile,
                Platform.Web => PresencePlatform.Web,
                _ => null,
            };
            if (value is not { } known || !values.Add(known))
            {
                throw new ArgumentException("A platform is desktop, mobile or web, listed once.", "options");
            }
        }

        return values;
    }

    /// <summary>Returns the new membership, or the seed-style error: a timeout at creation and a dead invite have their own messages.</summary>
    private static MemberSnapshot UnwrapNewMember(StateResult<MemberSnapshot> result, ulong guildId, string? inviteCode)
    {
        // Only a join through an invite can be refused for one.
        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.UnknownInvite)
        {
            throw NotALiveInvite(inviteCode!, guildId);
        }

        if (!result.TryGetValue(out _) && result.Failure.Kind == StateFailureKind.MissingPermissions)
        {
            throw new InvalidOperationException(
                "A member who has the ADMINISTRATOR permission cannot be timed out: drop TimedOutFor or the administrator role."
            );
        }

        return Unwrap(result);
    }

    // The one reading of the emoji of a reaction, added or removed, before anything reads the state.
    private static ReactionEmoji ReadEmoji(string emoji)
    {
        ArgumentNullException.ThrowIfNull(emoji);
        return ReactionEmoji.TryParse(emoji, out var parsed)
            ? parsed
            : throw new ArgumentException($"'{emoji}' is neither a unicode emoji nor a custom emoji written name:id.", nameof(emoji));
    }

    // The one reading of the values a seeded member or a gesture takes, before anything reads the state; the parameter name is
    // "options" for an option and the argument's name for a gesture.
    private static MemberFixture ReadMemberOptions(ulong guildId, SeededMemberOptions? options)
    {
        if (options is null)
        {
            return new MemberFixture();
        }

        var roles = options.RoleIds is null ? null : ReadMemberRoles(guildId, options.RoleIds, nameof(options));
        var nick = ReadMemberNickname(options.Nickname, nameof(options));
        var timeout = ReadMemberTimeout(options.TimedOutFor, nameof(options));
        var inviteCode = options.InviteCode;
        if (inviteCode is { Length: 0 })
        {
            throw new ArgumentException(
                "An invite code is not empty: leave InviteCode null for a member who joins without an invite.",
                nameof(options)
            );
        }

        return new MemberFixture(roles, nick, timeout, options.JoinedAt, inviteCode);
    }

    private static List<ulong> ReadMemberRoles(ulong guildId, IEnumerable<ulong> roleIds, string paramName)
    {
        var roles = new List<ulong>();
        var seen = new HashSet<ulong>();
        foreach (var roleId in roleIds)
        {
            if (roleId == guildId)
            {
                throw new ArgumentException(
                    $"Role {roleId} is @everyone, which every member has: it is never listed among a member's roles.",
                    paramName
                );
            }

            if (seen.Add(roleId))
            {
                roles.Add(roleId);
            }
        }

        return roles;
    }

    private static string? ReadMemberNickname(string? nickname, string paramName)
    {
        if (string.IsNullOrEmpty(nickname))
        {
            return null;
        }

        return nickname.EnumerateRunes().Count() <= FakeDiscordState.MaxMemberNickLength
            ? nickname
            : throw new ArgumentOutOfRangeException(
                paramName,
                nickname,
                $"A nickname is at most {FakeDiscordState.MaxMemberNickLength} characters long."
            );
    }

    private static TimeSpan? ReadMemberTimeout(TimeSpan? duration, string paramName)
    {
        if (duration is not { } value)
        {
            return null;
        }

        return value > TimeSpan.Zero && value <= TimeSpan.FromDays(FakeDiscordState.MaxMemberTimeoutDays)
            ? value
            : throw new ArgumentOutOfRangeException(
                paramName,
                value,
                $"A timeout lasts more than zero and at most {FakeDiscordState.MaxMemberTimeoutDays} days."
            );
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

        // The pin names its author, who signs its audit log entry.
        using var origin = fake.State.ActAs(new AuditOrigin(userId, Reason: null));
        UnwrapInChannel(fake, fake.State.PinMessage(StateCaller.Fixture, channelId, messageId, userId));
    }

    /// <summary>Installs the application in a guild without its bot user through the state, as the fixture caller; no REST request.</summary>
    /// <param name="fake">The fake.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The guild does not exist in this fake.</exception>
    public static void InstallApplication(FakeDiscord fake, ulong guildId)
    {
        fake.ThrowIfDisposed();
        Unwrap(fake.State.InstallApplication(StateCaller.Fixture, guildId));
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
    public static void SetCommandPermissions(
        FakeDiscord fake,
        ulong guildId,
        ulong commandId,
        IEnumerable<ApplicationCommandGuildPermissionProperties> permissions
    )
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

            if (
                permission.Type
                is not (
                    ApplicationCommandGuildPermissionType.Role
                    or ApplicationCommandGuildPermissionType.User
                    or ApplicationCommandGuildPermissionType.Channel
                )
            )
            {
                throw new ArgumentException(
                    $"Permission overwrite {permission.Id} has the undefined type {(int)permission.Type}: use Role, User or Channel.",
                    nameof(permissions)
                );
            }

            if (!seen.Add((permission.Type, permission.Id)))
            {
                throw new ArgumentException(
                    $"Permission overwrite {permission.Type} {permission.Id} is given twice: a command has one overwrite per role, user or channel.",
                    nameof(permissions)
                );
            }

            if (entries.Count == FakeDiscordState.MaxCommandPermissions)
            {
                throw new ArgumentException(
                    $"A command has at most {FakeDiscordState.MaxCommandPermissions} permission overwrites.",
                    nameof(permissions)
                );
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
                    $"Command {commandId} is neither a command of guild {guildId}, nor a global command, nor the application ID ({fake.ApplicationId})."
                ),
                StateFailureKind.UnknownRole => new InvalidOperationException(
                    $"Role {failure.ResourceId} is not a role of guild {guildId}: a role overwrite names one of its roles, or {guildId} for @everyone."
                ),
                StateFailureKind.UnknownChannel => new InvalidOperationException(
                    $"Channel {failure.ResourceId} is not a channel of guild {guildId}: a channel overwrite names one of its channels, or {guildId - 1} for all channels."
                ),
                StateFailureKind.CannotExecuteOnChannelType => new InvalidOperationException(
                    $"Channel {failure.ResourceId} is a thread: a channel overwrite of command permissions names a channel, and applies to its "
                        + $"threads. Name its parent channel {fake.State.FindChannel(failure.ResourceId)?.ParentId}."
                ),
                _ => Describe(failure),
            };
        }
    }

    /// <summary>Returns the value of a successful state result, or throws the seed-style error for its failure.</summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="result">The result.</param>
    /// <returns>The detached value.</returns>
    /// <exception cref="InvalidOperationException">The reference is unknown in this fake, or the membership already exists.</exception>
    public static T Unwrap<T>(StateResult<T> result) => result.TryGetValue(out var value) ? value : throw Describe(result.Failure);

    /// <summary>
    /// Unwraps the result of an operation a user performs in a channel: a refused participant of a private channel the bot is
    /// not part of gets its own message, any other failure the description of <see cref="Unwrap"/>.
    /// </summary>
    private static T UnwrapInChannel<T>(FakeDiscord fake, StateResult<T> result)
    {
        // The ResourceId of a NotChannelRecipient is the channel ID; a channel's BotAbsent never changes.
        if (
            !result.TryGetValue(out _)
            && result.Failure.Kind == StateFailureKind.NotChannelRecipient
            && fake.State.FindChannel(result.Failure.ResourceId) is { BotAbsent: true }
        )
        {
            throw new InvalidOperationException(
                $"The user is not a participant of private channel {result.Failure.ResourceId}: the bot is not part of this channel, only its participants write, react or pin in it."
            );
        }

        return Unwrap(result);
    }

    /// <summary>The seed-style error of a refusal of the state.</summary>
    /// <param name="failure">The refusal.</param>
    /// <returns>The exception to throw.</returns>
    public static InvalidOperationException Describe(StateFailure failure)
    {
        var message = failure.Kind switch
        {
            StateFailureKind.MemberAlreadyExists => $"User {failure.ResourceId} is already a member of the guild.",
            StateFailureKind.UserBanned =>
                $"User {failure.ResourceId} is banned from the guild and cannot be added until the ban is lifted through REST.",
            StateFailureKind.UnknownUser => $"User {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownGuild => $"Guild {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownChannel => $"Channel {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.UnknownRole => $"Role {failure.ResourceId} does not exist in this guild of this fake.",
            StateFailureKind.ManagedRole => $"Role {failure.ResourceId} is the managed role of the bot.",
            StateFailureKind.UnknownOverwrite => $"The channel has no permission overwrite for {failure.ResourceId}.",
            StateFailureKind.MaxChannelOverwrites =>
                $"Channel {failure.ResourceId} already has {FakeDiscordState.MaxChannelOverwrites} permission overwrites.",
            StateFailureKind.UnknownMember => $"Member {failure.ResourceId} does not exist in this guild of this fake.",
            StateFailureKind.UnknownMessage => $"Message {failure.ResourceId} does not exist in this fake.",
            StateFailureKind.NotAPollMessage => $"Message {failure.ResourceId} has no poll.",
            StateFailureKind.PollExpired => $"The poll of message {failure.ResourceId} has ended.",
            StateFailureKind.PollVoterIsBot => $"User {failure.ResourceId} is a bot: apps cannot vote on polls.",
            StateFailureKind.CannotEditPollMessage => $"Message {failure.ResourceId} has a poll: a poll message cannot be edited.",
            StateFailureKind.ThreadArchived =>
                $"Thread {failure.ResourceId} is archived: reopen it first, with a message or with SeededThread.Unarchive.",
            StateFailureKind.EmptyMessage =>
                $"Message {failure.ResourceId} would be left empty: a message keeps a content, an embed, an attachment, a component or a sticker.",
            StateFailureKind.InvalidChannelParent =>
                $"Category {failure.ResourceId} does not exist in this guild of this fake (it may have been deleted).",
            StateFailureKind.ChannelParentNotCategory => $"Channel {failure.ResourceId} is not a category.",
            StateFailureKind.ChannelCannotHaveParent => $"A category cannot have a parent ({failure.ResourceId}).",
            StateFailureKind.ChannelParentFull => $"Category {failure.ResourceId} already holds 50 channels.",
            StateFailureKind.MaxGuildChannels => $"Guild {failure.ResourceId} already has 500 channels.",
            StateFailureKind.MaxGuildRoles => $"Guild {failure.ResourceId} already has {FakeDiscordState.MaxRolesPerGuild} roles.",
            StateFailureKind.MissingAccess => $"The bot cannot access resource {failure.ResourceId}.",
            StateFailureKind.MaxPins => $"Channel {failure.ResourceId} already has 250 pinned messages.",
            StateFailureKind.CannotExecuteOnSystemMessage =>
                $"Message {failure.ResourceId} is a system message: this action does not apply to it.",
            StateFailureKind.MaxGroupDms => "The bot already belongs to 10 group DMs.",
            StateFailureKind.MaxApplicationEmojis => $"The application already has {FakeDiscordState.MaxEmojisPerApplication} emojis.",
            StateFailureKind.DuplicateEmojiName => "Another emoji of the application already has this name.",
            StateFailureKind.NotChannelRecipient =>
                $"The user is not a participant of private channel {failure.ResourceId}: only the bot and the recipients of a DM or group DM write or react in it.",
            _ => failure.ToString(),
        };
        return new InvalidOperationException(message);
    }
}
