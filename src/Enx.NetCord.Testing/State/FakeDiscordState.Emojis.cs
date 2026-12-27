using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The custom emojis (ADR 0017): creation, by the seed and later by the REST routes, and the guild listing. Every effective
// mutation publishes one fact with the whole list after the commit.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most emojis the application can own, for every caller.</summary>
    internal const int MaxEmojisPerApplication = 2000;

    // Every custom emoji of the fake by ID, whoever owns it: how a reaction finds one. The owners keep the creation order.
    private readonly Dictionary<ulong, EmojiEntity> _emojis = [];

    /// <summary>
    /// Creates an emoji of a guild. Every refusal comes before the first write: the guild and its access (profile
    /// <see cref="GuildAccessProfile.Denied"/>), the creator, then the first role that is not one of the guild. The limits of 50 static and
    /// 50 animated emojis that apply to the bot come with M4-REST-04: none is checked yet.
    /// </summary>
    /// <param name="caller">Who asks; <see cref="StateCaller.Bot"/> from <c>Rest/</c>.</param>
    /// <param name="input">The emoji.</param>
    /// <returns>The emoji, or the refusal.</returns>
    internal StateResult<EmojiSnapshot> CreateGuildEmoji(StateCaller caller, CreateGuildEmojiInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Name);
        ValidateExplicitId(input.Id, nameof(input));
        var roleIds = input.RoleIds?.Distinct().ToArray() ?? []; // copy: the caller's list may change under us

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

            foreach (var roleId in roleIds)
            {
                if (!guild.RoleIds.Contains(roleId))
                {
                    return new StateFailure(StateFailureKind.UnknownRole, roleId);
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

            Publish(new GuildEmojisUpdated(NextChangeNumber(), guild.Id, new(EmojisOfUnderLock(guild))));
            return SnapshotOfUnderLock(emoji);
        }
    }

    /// <summary>
    /// Creates an emoji of the application. Every refusal comes before the first write: the application of the route must be
    /// the bot's, then the creator, the <see cref="MaxEmojisPerApplication"/> limit and the name, unique per application
    /// (hypothesis, UR-079).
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
                return new StateFailure(StateFailureKind.MaxApplicationEmojis, application.Id);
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

    private ImmutableArray<EmojiSnapshot> EmojisOfUnderLock(GuildEntity guild) =>
        [.. guild.EmojiIds.Select(id => SnapshotOfUnderLock(_emojis[id]))];

    private EmojiSnapshot SnapshotOfUnderLock(EmojiEntity emoji) => emoji.ToSnapshot(_users[emoji.CreatorId].ToSnapshot());

    // What a new reaction of the bot needs (ADR 0017, § 4): an emoji of its application, or an available emoji of a guild it is in.
    private bool IsUsableByBotUnderLock(EmojiEntity emoji) =>
        emoji.GuildId is { } guildId
            ? emoji.Available && _botId is { } botId && _members.ContainsKey((guildId, botId))
            : emoji.ApplicationId == _botId;
}
