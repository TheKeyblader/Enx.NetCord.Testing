using System.Collections.Immutable;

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

    // Every custom emoji of the fake by ID, whoever owns it: how a reaction finds one. The owners keep the creation order.
    private readonly Dictionary<ulong, EmojiEntity> _emojis = [];

    /// <summary>
    /// Creates an emoji of a guild. Every refusal comes before the first write: the guild and its access (profile
    /// <see cref="GuildAccessProfile.Denied"/>), the creator, the roles, then, for <see cref="StateCaller.Bot"/> only, the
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
            var access = _access.ResolveGuild(caller, input.GuildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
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

            var id = ResolveNewId(input.Id, ReadClock());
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
            return SnapshotOfUnderLock(emoji);
        }
    }

    /// <summary>Lists the emojis of a guild by creation order (<c>GET /guilds/{guild_id}/emojis</c>).</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>The emojis, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    internal StateResult<ImmutableArray<EmojiSnapshot>> ListGuildEmojis(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
            return access.TryGetValue(out var guild) ? EmojisOfUnderLock(guild) : access.Failure;
        }
    }

    /// <summary>Gets one emoji of a guild (<c>GET /guilds/{guild_id}/emojis/{emoji_id}</c>).</summary>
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
            return resolved.TryGetValue(out var found) ? SnapshotOfUnderLock(found.Emoji) : resolved.Failure;
        }
    }

    /// <summary>
    /// Changes the name and the allowed roles of a guild emoji. Same order of refusals as the creation, the emoji after the guild.
    /// A request that changes no value publishes nothing.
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
            var changed = false;
            if (input.RoleIds.IsSet)
            {
                var roles = ResolveEmojiRolesUnderLock(caller, guild, requestedRoles);
                if (!roles.TryGetValue(out var roleIds))
                {
                    return roles.Failure;
                }

                // Compared as a set: the same roles in another order change nothing.
                if (!emoji.RoleIds.ToHashSet().SetEquals(roleIds))
                {
                    emoji.RoleIds.Clear();
                    emoji.RoleIds.AddRange(roleIds);
                    changed = true;
                }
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

            return SnapshotOfUnderLock(emoji);
        }
    }

    /// <summary>Deletes a guild emoji. The reactions already on messages stay, with the name they were created with.</summary>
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

            _emojis.Remove(emojiId);
            found.Guild.EmojiIds.Remove(emojiId);
            PublishGuildEmojisUnderLock(found.Guild);
            return true;
        }
    }

    /// <summary>
    /// Creates an emoji of the application. Every refusal comes before the first write: the application of the route must be
    /// the bot's, then the creator, the <see cref="MaxEmojisPerApplication"/> limit and the name, unique per application
    /// (observed, UR-079).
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
            // The rule of the commands (CheckCommandScope), whoever asks: the fake has one application.
            if (_botId != input.ApplicationId || !_applications.TryGetValue(input.ApplicationId, out var application))
            {
                return new StateFailure(StateFailureKind.MissingAccess, input.ApplicationId);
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

            if (application.EmojiIds.Any(existing => string.Equals(_emojis[existing].Name, input.Name, StringComparison.Ordinal)))
            {
                return new StateFailure(StateFailureKind.DuplicateEmojiName, application.Id);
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

            var emojis = application.EmojiIds.Select(existing => SnapshotOfUnderLock(_emojis[existing]));
            Publish(new ApplicationEmojisUpdated(NextChangeNumber(), application.Id, EquatableArray<EmojiSnapshot>.From(emojis)));
            return SnapshotOfUnderLock(emoji);
        }
    }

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
        var access = _access.ResolveGuild(caller, guildId, GuildAccessProfile.Denied);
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

    // What a new reaction of the bot needs (ADR 0017, § 4): an emoji of its application, or an available emoji of a guild it is in.
    private bool IsUsableByBotUnderLock(EmojiEntity emoji) =>
        emoji.GuildId is { } guildId
            ? emoji.Available && _botId is { } botId && _members.ContainsKey((guildId, botId))
            : emoji.ApplicationId == _botId;
}
