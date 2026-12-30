using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// The custom emojis (ADR 0017), of a guild and of the application: the operations the REST routes and the seed share. Every
// effective mutation publishes one fact with the whole list after the commit.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most emojis the application can own, for every caller.</summary>
    internal const int MaxEmojisPerApplication = 2000;

    /// <summary>The static emoji slots of an unboosted guild, for the bot only (the seed may describe a boosted guild).</summary>
    internal const int MaxStaticEmojisPerGuild = 50;

    /// <summary>The animated emoji slots of an unboosted guild, counted apart, for the bot only.</summary>
    internal const int MaxAnimatedEmojisPerGuild = 50;

    // The permissions of the expressions, emojis and stickers alike (emoji.mdx, sticker.mdx): either of the two changes an expression the
    // bot created and shows the creator in a list; MANAGE_GUILD_EXPRESSIONS alone changes somebody else's.
    private static readonly RequiredPermissions EitherExpressionPermission = RequiredPermissions.Any(
        Permissions.CreateGuildExpressions | Permissions.ManageGuildExpressions
    );
    private static readonly RequiredPermissions ManageExpressions = RequiredPermissions.All(Permissions.ManageGuildExpressions);

    // Every custom emoji of the fake by ID, whoever owns it: how a reaction finds one. The owners keep the creation order.
    private readonly Dictionary<ulong, EmojiEntity> _emojis = [];

    /// <summary>
    /// Creates an emoji of a guild. Every refusal comes before the first write: the guild and its access (profile
    /// <see cref="GuildAccessProfile.Denied"/>), <see cref="RoutePermissions.CreateExpression"/> for the bot, the creator, the roles,
    /// then, for <see cref="StateCaller.Bot"/> only, the
    /// <see cref="MaxStaticEmojisPerGuild"/> static or <see cref="MaxAnimatedEmojisPerGuild"/> animated slots. A role that is not one of
    /// the guild is ignored for the bot, as observed (UR-078), and refused for the seed.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="input">The emoji.</param>
    /// <returns>The emoji, or the refusal.</returns>
    internal StateResult<EmojiSnapshot> CreateGuildEmoji(StateCaller caller, CreateGuildEmojiInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));
        var requestedRoles = input.RoleIds?.Distinct().ToArray() ?? []; // copy: the caller's list may change under us

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.CreateExpression) is { } missing)
            {
                return missing;
            }

            var creatorId = input.CreatorId ?? guild.OwnerId;
            if (!_users.ContainsKey(creatorId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, creatorId);
            }

            var roles = ResolveEmojiRolesUnderLock(caller, guild, requestedRoles);
            if (!roles.TryGetValue(out var roleIds))
            {
                return roles.Failure;
            }

            if (caller == StateCaller.Bot)
            {
                var limit = input.Animated ? MaxAnimatedEmojisPerGuild : MaxStaticEmojisPerGuild;
                if (guild.EmojiIds.Count(existing => _emojis[existing].Animated == input.Animated) >= limit)
                {
                    var kind = input.Animated ? StateFailureKind.MaxGuildAnimatedEmojis : StateFailureKind.MaxGuildEmojis;
                    return new StateFailure(kind, guild.Id, Limit: limit);
                }
            }

            var now = ReadClock();
            var id = ResolveNewId(input.Id, now);
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.EmojiCreate, id, now);
            _assigned.Add(id);
            var emoji = new EmojiEntity(id, input.Name, creatorId, NextOrdinal())
            {
                GuildId = guild.Id,
                Animated = input.Animated,
                Available = input.Available,
            };
            emoji.RoleIds.AddRange(roleIds);
            _emojis.Add(id, emoji);
            guild.EmojiIds.Add(id);

            PublishGuildEmojisUnderLock(guild);
            var created = SnapshotOfUnderLock(emoji);
            RecordAuditUnderLock(audit, AuditChanges.Emoji(before: null, created));
            return created;
        }
    }

    /// <summary>
    /// Lists the emojis of a guild by creation order (<c>GET /guilds/{guild_id}/emojis</c>). Without
    /// <c>CREATE_GUILD_EXPRESSIONS</c> nor <c>MANAGE_GUILD_EXPRESSIONS</c> the bot sees them without their creator.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>The emojis, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ImmutableArray<EmojiSnapshot>> ListGuildEmojis(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var hidden = CheckPermissionsUnderLock(caller, guild, channel: null, EitherExpressionPermission) is not null;
            return EmojisOfUnderLock(guild).Select(emoji => emoji with { CreatorHidden = hidden }).ToImmutableArray();
        }
    }

    /// <summary>
    /// Gets one emoji of a guild (<c>GET /guilds/{guild_id}/emojis/{emoji_id}</c>). The bot sees its creator with
    /// <c>MANAGE_GUILD_EXPRESSIONS</c>, or with <c>CREATE_GUILD_EXPRESSIONS</c> for an emoji it created.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="emojiId">The emoji ID.</param>
    /// <returns>
    /// The emoji, or the refusal of the guild, or <see cref="StateFailureKind.UnknownEmoji"/> for an emoji that is not of this guild.
    /// </returns>
    internal StateResult<EmojiSnapshot> GetGuildEmoji(StateCaller caller, ulong guildId, ulong emojiId)
    {
        lock (_gate)
        {
            var resolved = ResolveGuildEmojiUnderLock(caller, guildId, emojiId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            var required = ExpressionPermissionFor(found.Emoji.CreatorId);
            var hidden = CheckPermissionsUnderLock(caller, found.Guild, channel: null, required) is not null;
            return SnapshotOfUnderLock(found.Emoji) with { CreatorHidden = hidden };
        }
    }

    /// <summary>
    /// Changes the name and the allowed roles of a guild emoji. Refusals in order: the guild and its access, the emoji, then the
    /// permission of the bot (<c>CREATE_GUILD_EXPRESSIONS</c> or <c>MANAGE_GUILD_EXPRESSIONS</c> for an emoji it created,
    /// <c>MANAGE_GUILD_EXPRESSIONS</c> otherwise), then the roles. A request that changes no value publishes nothing.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The change.</param>
    /// <returns>The emoji after the change, or the refusal.</returns>
    internal StateResult<EmojiSnapshot> UpdateGuildEmoji(StateCaller caller, UpdateGuildEmojiInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var requestedRoles = input.RoleIds.Value?.Distinct().ToArray() ?? [];

        lock (_gate)
        {
            var resolved = ResolveGuildEmojiUnderLock(caller, input.GuildId, input.EmojiId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            var (guild, emoji) = found;
            if (CheckPermissionsUnderLock(caller, guild, channel: null, ExpressionPermissionFor(emoji.CreatorId)) is { } missing)
            {
                return missing;
            }

            ImmutableArray<ulong>? newRoles = null;
            if (input.RoleIds.IsSet)
            {
                var roles = ResolveEmojiRolesUnderLock(caller, guild, requestedRoles);
                if (!roles.TryGetValue(out var roleIds))
                {
                    return roles.Failure;
                }

                newRoles = roleIds;
            }

            var before = SnapshotOfUnderLock(emoji);
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.EmojiUpdate, emoji.Id, instant: null);

            var changed = false;

            // Compared as a set: the same roles in another order change nothing.
            if (newRoles is { } replacement && !emoji.RoleIds.ToHashSet().SetEquals(replacement))
            {
                emoji.RoleIds.Clear();
                emoji.RoleIds.AddRange(replacement);
                changed = true;
            }

            if (input.Name is { } name && !string.Equals(emoji.Name, name, StringComparison.Ordinal))
            {
                emoji.Name = name;
                changed = true;
            }

            if (changed)
            {
                PublishGuildEmojisUnderLock(guild);
            }

            var updated = SnapshotOfUnderLock(emoji);
            RecordAuditUnderLock(audit, AuditChanges.Emoji(before, updated));
            return updated;
        }
    }

    /// <summary>
    /// Deletes a guild emoji, with the permission of <see cref="UpdateGuildEmoji"/>. The reactions already on messages stay, with the
    /// name they were created with.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="emojiId">The emoji ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> DeleteGuildEmoji(StateCaller caller, ulong guildId, ulong emojiId)
    {
        lock (_gate)
        {
            var resolved = ResolveGuildEmojiUnderLock(caller, guildId, emojiId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            var required = ExpressionPermissionFor(found.Emoji.CreatorId);
            if (CheckPermissionsUnderLock(caller, found.Guild, channel: null, required) is { } missing)
            {
                return missing;
            }

            var deleted = SnapshotOfUnderLock(found.Emoji);
            var audit = PrepareAuditUnderLock(found.Guild, AuditLogAction.EmojiDelete, emojiId, instant: null);
            _emojis.Remove(emojiId);
            found.Guild.EmojiIds.Remove(emojiId);
            PublishGuildEmojisUnderLock(found.Guild);
            RecordAuditUnderLock(audit, AuditChanges.Emoji(deleted, after: null));
            return true;
        }
    }

    /// <summary>
    /// Creates an emoji of the application. Every refusal comes before the first write: the application
    /// (<see cref="StateFailureKind.UnknownApplication"/>), the creator, the <see cref="MaxEmojisPerApplication"/> limit and the name,
    /// unique per application (observed, UR-079).
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="input">The emoji.</param>
    /// <returns>The emoji, or the refusal.</returns>
    internal StateResult<EmojiSnapshot> CreateApplicationEmoji(StateCaller caller, CreateApplicationEmojiInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            var resolved = ResolveApplicationUnderLock(input.ApplicationId);
            if (!resolved.TryGetValue(out var application))
            {
                return resolved.Failure;
            }

            var creatorId = input.CreatorId ?? application.Id;
            if (!_users.ContainsKey(creatorId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, creatorId);
            }

            if (application.EmojiIds.Count >= MaxEmojisPerApplication)
            {
                return new StateFailure(StateFailureKind.MaxApplicationEmojis, application.Id, Limit: MaxEmojisPerApplication);
            }

            if (IsApplicationEmojiNameTakenUnderLock(application, input.Name, except: null))
            {
                return new StateFailure(StateFailureKind.DuplicateEmojiName, application.Id, Name: input.Name);
            }

            var id = ResolveNewId(input.Id, ReadClock());
            _assigned.Add(id);
            var emoji = new EmojiEntity(id, input.Name, creatorId, NextOrdinal())
            {
                ApplicationId = application.Id,
                Animated = input.Animated,
            };
            _emojis.Add(id, emoji);
            application.EmojiIds.Add(id);

            PublishApplicationEmojisUnderLock(application);
            return SnapshotOfUnderLock(emoji);
        }
    }

    /// <summary>Lists the emojis of the application by creation order.</summary>
    /// <param name="caller">The caller, not used: an application has no member to hide from.</param>
    /// <param name="applicationId">The application of the route.</param>
    /// <returns>The emojis, or <see cref="StateFailureKind.UnknownApplication"/>.</returns>
    internal StateResult<ImmutableArray<EmojiSnapshot>> ListApplicationEmojis(StateCaller caller, ulong applicationId)
    {
        lock (_gate)
        {
            var resolved = ResolveApplicationUnderLock(applicationId);
            return resolved.TryGetValue(out var application) ? ApplicationEmojisOfUnderLock(application) : resolved.Failure;
        }
    }

    /// <summary>Gets one emoji of the application.</summary>
    /// <param name="caller">The caller, not used: an application has no member to hide from.</param>
    /// <param name="applicationId">The application of the route.</param>
    /// <param name="emojiId">The emoji ID.</param>
    /// <returns>
    /// The emoji, <see cref="StateFailureKind.UnknownApplication"/>, or <see cref="StateFailureKind.UnknownEmoji"/> for an emoji that is
    /// not of the application.
    /// </returns>
    internal StateResult<EmojiSnapshot> GetApplicationEmoji(StateCaller caller, ulong applicationId, ulong emojiId)
    {
        lock (_gate)
        {
            var resolved = ResolveApplicationEmojiUnderLock(applicationId, emojiId);
            return resolved.TryGetValue(out var found) ? SnapshotOfUnderLock(found.Emoji) : resolved.Failure;
        }
    }

    /// <summary>Renames an emoji of the application. A name another emoji has is refused; the same name publishes nothing.</summary>
    /// <param name="caller">The caller, not used: an application has no member to hide from.</param>
    /// <param name="input">The change.</param>
    /// <returns>The emoji after the change, or the refusal.</returns>
    internal StateResult<EmojiSnapshot> UpdateApplicationEmoji(StateCaller caller, UpdateApplicationEmojiInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var resolved = ResolveApplicationEmojiUnderLock(input.ApplicationId, input.EmojiId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            var (application, emoji) = found;
            if (input.Name is { } name && !string.Equals(emoji.Name, name, StringComparison.Ordinal))
            {
                if (IsApplicationEmojiNameTakenUnderLock(application, name, except: emoji.Id))
                {
                    return new StateFailure(StateFailureKind.DuplicateEmojiName, application.Id, Name: name);
                }

                emoji.Name = name;
                PublishApplicationEmojisUnderLock(application);
            }

            return SnapshotOfUnderLock(emoji);
        }
    }

    /// <summary>Deletes an emoji of the application. The reactions already on messages stay.</summary>
    /// <param name="caller">The caller, not used: an application has no member to hide from.</param>
    /// <param name="applicationId">The application of the route.</param>
    /// <param name="emojiId">The emoji ID.</param>
    /// <returns>Success, or the refusal.</returns>
    internal StateResult<bool> DeleteApplicationEmoji(StateCaller caller, ulong applicationId, ulong emojiId)
    {
        lock (_gate)
        {
            var resolved = ResolveApplicationEmojiUnderLock(applicationId, emojiId);
            if (!resolved.TryGetValue(out var found))
            {
                return resolved.Failure;
            }

            _emojis.Remove(emojiId);
            found.Application.EmojiIds.Remove(emojiId);
            PublishApplicationEmojisUnderLock(found.Application);
            return true;
        }
    }

    // The fake has one application, the bot's: every other ID is unknown (observed for an ID no application has, UR-079). Discord answers
    // 403 20012 for the application of another bot, which the fake cannot hold.
    private StateResult<ApplicationEntity> ResolveApplicationUnderLock(ulong applicationId) =>
        _applications.TryGetValue(applicationId, out var application)
            ? application
            : new StateFailure(StateFailureKind.UnknownApplication, applicationId);

    private StateResult<(ApplicationEntity Application, EmojiEntity Emoji)> ResolveApplicationEmojiUnderLock(
        ulong applicationId,
        ulong emojiId
    )
    {
        var resolved = ResolveApplicationUnderLock(applicationId);
        if (!resolved.TryGetValue(out var application))
        {
            return resolved.Failure;
        }

        return _emojis.TryGetValue(emojiId, out var emoji) && emoji.ApplicationId == application.Id
            ? (application, emoji)
            : new StateFailure(StateFailureKind.UnknownEmoji, emojiId);
    }

    // Case matters: the same name in another case is another name (observed, UR-079).
    private bool IsApplicationEmojiNameTakenUnderLock(ApplicationEntity application, string name, ulong? except) =>
        application.EmojiIds.Any(id => id != except && string.Equals(_emojis[id].Name, name, StringComparison.Ordinal));

    private ImmutableArray<EmojiSnapshot> ApplicationEmojisOfUnderLock(ApplicationEntity application) =>
        [.. application.EmojiIds.Select(id => SnapshotOfUnderLock(_emojis[id]))];

    private void PublishApplicationEmojisUnderLock(ApplicationEntity application) =>
        Publish(new ApplicationEmojisUpdated(NextChangeNumber(), application.Id, new(ApplicationEmojisOfUnderLock(application))));

    // The roles of a guild emoji that are roles of the guild. An unknown one is ignored for the bot (observed at the creation, UR-078;
    // extrapolated to the change) and refused for the seed, where it can only be a mistake of the test.
    private StateResult<ImmutableArray<ulong>> ResolveEmojiRolesUnderLock(
        StateCaller caller,
        GuildEntity guild,
        IReadOnlyList<ulong> requested
    )
    {
        var roles = ImmutableArray.CreateBuilder<ulong>(requested.Count);
        foreach (var roleId in requested)
        {
            if (guild.RoleIds.Contains(roleId))
            {
                roles.Add(roleId);
            }
            else if (caller != StateCaller.Bot)
            {
                return new StateFailure(StateFailureKind.UnknownRole, roleId);
            }
        }

        return roles.ToImmutable();
    }

    // The guild (with its access), then an emoji of that guild: one of another owner is unknown there.
    private StateResult<(GuildEntity Guild, EmojiEntity Emoji)> ResolveGuildEmojiUnderLock(StateCaller caller, ulong guildId, ulong emojiId)
    {
        var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
        if (!access.TryGetValue(out var guild))
        {
            return access.Failure;
        }

        return _emojis.TryGetValue(emojiId, out var emoji) && emoji.GuildId == guild.Id
            ? (guild, emoji)
            : new StateFailure(StateFailureKind.UnknownEmoji, emojiId);
    }

    private void PublishGuildEmojisUnderLock(GuildEntity guild) =>
        Publish(new GuildEmojisUpdated(NextChangeNumber(), guild.Id, new(EmojisOfUnderLock(guild))));

    private ImmutableArray<EmojiSnapshot> EmojisOfUnderLock(GuildEntity guild) =>
        [.. guild.EmojiIds.Select(id => SnapshotOfUnderLock(_emojis[id]))];

    private EmojiSnapshot SnapshotOfUnderLock(EmojiEntity emoji) => emoji.ToSnapshot(_users[emoji.CreatorId].ToSnapshot());

    private RequiredPermissions ExpressionPermissionFor(ulong creatorId) =>
        creatorId == _botId ? EitherExpressionPermission : ManageExpressions;

    // What a new reaction of the bot needs (ADR 0017, § 4): an emoji of its application, or an available emoji of a guild it is in,
    // with one of the roles of an emoji restricted to roles (hypothesis: no permission, not even ADMINISTRATOR, replaces them).
    private bool IsUsableByBotUnderLock(EmojiEntity emoji) =>
        emoji.GuildId is { } guildId
            ? emoji.Available
                && _botId is { } botId
                && _members.TryGetValue((guildId, botId), out var bot)
                && (emoji.RoleIds.Count == 0 || emoji.RoleIds.Exists(id => id == guildId || bot.RoleIds.Contains(id)))
            : emoji.ApplicationId == _botId;
}
