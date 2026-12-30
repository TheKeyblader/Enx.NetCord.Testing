using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// What the Gateway tells the bot depends on what the bot sees of a guild (ADR 0019, § 7): a channel it does not see is obfuscated, what
// happens in it is not told, nor its threads (ADR 0020, § 8), and a few events need a permission. All of it is decided here, in the commit
// that publishes the fact: the Gateway translates the queued facts without reading the state or a permission. Permissions are computed in
// FakeDiscordState.Permissions.cs.
internal sealed partial class FakeDiscordState
{
    /// <summary>The name of a channel the bot does not see (<c>change-log.mdx</c>, "Channel Obfuscation is Now Live for All Bots").</summary>
    internal const string ObfuscatedChannelName = "___hidden___";

    // GUILD_BAN_ADD and GUILD_BAN_REMOVE (gateway-events.mdx, "Guild Ban Add"), INVITE_CREATE and INVITE_DELETE ("Invites").
    private static readonly RequiredPermissions BanEventPermissions = RequiredPermissions.Any(
        Permissions.BanUsers | Permissions.ViewAuditLog
    );
    private static readonly RequiredPermissions InviteEventPermissions = RequiredPermissions.All(Permissions.ManageChannels);

    private static readonly RequiredPermissions AutoModerationPermissions = RequiredPermissions.All(Permissions.ManageGuild);

    // The open commit that may change what the bot sees of a guild; its facts wait for its end (TrackBotViewUnderLock).
    private BotViewCommit? _botViewCommit;

    /// <summary>
    /// Opens the commit of an operation that publishes a fact of a guild channel, or that may change what the bot sees of the guild: a role,
    /// the roles of a member, an overwrite, a parent, a voice state. Until the end of the commit its facts are held, in order; then each
    /// channel fact takes the form the bot is entitled to, judged on the state as committed, and every channel the bot sees or stops
    /// seeing without a <see cref="ChannelUpdated"/> of its own gets one, after the others, then one <see cref="ThreadAccessGained"/> tells
    /// the threads it gained access to. Call it right after taking the lock, with <see langword="using"/>: an operation that writes channels
    /// in several steps would otherwise judge them half-written. An operation on a thread alone does not need it: it changes the view of no
    /// channel, and its facts are judged when they are published (<see cref="IsUnseenThreadFactUnderLock"/>).
    /// </summary>
    /// <remarks>
    /// What is due (<see cref="RunDeadlinesUnderLock"/>) happens first, before the view changes: the end of a poll and the archival of a
    /// thread are judged on what the bot saw until then, and a <see cref="ThreadAccessGained"/> lists only threads that are still active.
    /// </remarks>
    /// <param name="guildId">The guild, or <see langword="null"/> (a private channel, an unknown channel): nothing to track.</param>
    /// <returns>The commit to dispose under the lock, or <see langword="null"/> when nothing is tracked or a commit is already open.</returns>
    private BotViewCommit? TrackBotViewUnderLock(ulong? guildId)
    {
        if (_botViewCommit is not null || guildId is not { } id || !_guilds.TryGetValue(id, out var guild))
        {
            return null;
        }

        DateTimeOffset? now = null;
        RunDeadlinesUnderLock(guild, ref now);
        return _botViewCommit = new BotViewCommit(this, guild);
    }

    /// <summary><see cref="TrackBotViewUnderLock"/> for the guild of a channel. Call only under the lock.</summary>
    private BotViewCommit? TrackBotViewOfChannelUnderLock(ulong channelId) =>
        TrackBotViewUnderLock(_channels.TryGetValue(channelId, out var channel) ? channel.GuildId : null);

    /// <summary>
    /// Whether the bot is a member of the guild of a channel and does not see it. <see langword="false"/> outside a guild and without a
    /// membership, where there is no permission to compute: the Gateway already drops the facts of a guild the bot is not in. A thread is
    /// seen with its parent, and a private one takes being in it or <c>MANAGE_THREADS</c> (<see cref="IsViewedUnderLock"/>). Call only under
    /// the lock.
    /// </summary>
    private bool IsUnseenByBotUnderLock(ChannelEntity channel) =>
        channel.GuildId is { } guildId
        && _botId is { } botId
        && _members.TryGetValue((guildId, botId), out var bot)
        && !IsViewedUnderLock(_guilds[guildId], channel, bot);

    /// <summary>
    /// Whether a fact is committed and numbered, but not told to the bot: what happens in a private channel it is not part of
    /// (<see cref="IsBotAbsentChannelFactUnderLock"/>), the content of a channel it does not see (<see cref="ContentChannelOf"/>; hypothesis,
    /// UR-214), a thread it does not see (<see cref="IsUnseenThreadFactUnderLock"/>), and an event reserved to a permission the bot does not
    /// have (the applied value). Judged when the fact is published: the invites of a deleted channel and a deleted thread are, before they
    /// leave the state. Call only under the lock.
    /// </summary>
    private bool IsWithheldFromBotUnderLock(StateChange change) =>
        IsBotAbsentChannelFactUnderLock(change)
        || (ContentChannelOf(change) is { } id && _channels.TryGetValue(id, out var channel) && IsUnseenByBotUnderLock(channel))
        || IsUnseenThreadFactUnderLock(change)
        || change switch
        {
            // A scheduled event of a channel the bot does not see is not told, nor its subscriptions (SE4, SE15).
            ScheduledEventCreated created => IsUnseenChannelUnderLock(created.Event.ChannelId),
            ScheduledEventUpdated updated => IsUnseenChannelUnderLock(updated.Event.ChannelId),
            ScheduledEventDeleted deleted => IsUnseenChannelUnderLock(deleted.Event.ChannelId),
            ScheduledEventUserAdded added => IsUnseenChannelUnderLock(added.ChannelId),
            ScheduledEventUserRemoved removed => IsUnseenChannelUnderLock(removed.ChannelId),
            // The four auto moderation events are reserved to MANAGE_GUILD (documented), wherever the content was written.
            AutoModerationRuleCreated created => LacksEventPermissionUnderLock(created.GuildId, channelId: null, AutoModerationPermissions),
            AutoModerationRuleUpdated updated => LacksEventPermissionUnderLock(updated.GuildId, channelId: null, AutoModerationPermissions),
            AutoModerationRuleDeleted deleted => LacksEventPermissionUnderLock(deleted.GuildId, channelId: null, AutoModerationPermissions),
            AutoModerationActionExecuted executed => LacksEventPermissionUnderLock(
                executed.GuildId,
                channelId: null,
                AutoModerationPermissions
            ),
            BanAdded added => LacksEventPermissionUnderLock(added.Ban.GuildId, channelId: null, BanEventPermissions),
            BanRemoved removed => LacksEventPermissionUnderLock(removed.Ban.GuildId, channelId: null, BanEventPermissions),
            // GUILD_AUDIT_LOG_ENTRY_CREATE is reserved to VIEW_AUDIT_LOG (documented, gateway-events.mdx).
            AuditLogEntryCreated created => LacksEventPermissionUnderLock(
                created.Entry.GuildId,
                channelId: null,
                RoutePermissions.ViewAuditLog
            ),
            InviteCreated created => LacksEventPermissionUnderLock(
                created.Invite.GuildId,
                created.Invite.ChannelId,
                InviteEventPermissions
            ),
            InviteDeleted deleted => LacksEventPermissionUnderLock(
                deleted.Invite.GuildId,
                deleted.Invite.ChannelId,
                InviteEventPermissions
            ),
            _ => false,
        };

    /// <summary>
    /// Whether a fact tells a thread the bot does not see (<c>threads.mdx</c>: "Clients will not be informed of a thread through the gateway if
    /// they do not have permission to view that thread"): the rule of the messages of the thread and of <see cref="GuildProjection.Threads"/>.
    /// The removal of the bot from a thread is always told ("Losing Access to Channels"). Call only under the lock, with the thread in the state.
    /// </summary>
    private bool IsUnseenThreadFactUnderLock(StateChange change) =>
        change switch
        {
            ThreadCreated created => IsUnseenByBotUnderLock(_channels[created.Thread.Id]),
            ThreadUpdated updated => IsUnseenByBotUnderLock(_channels[updated.Thread.Id]),
            ThreadDeleted deleted => IsUnseenByBotUnderLock(_channels[deleted.Thread.Id]),
            ThreadMembersUpdated updated => !(_botId is { } botId && updated.RemovedIds.Contains(botId))
                && IsUnseenByBotUnderLock(_channels[updated.Thread.Id]),
            _ => false,
        };

    private bool IsUnseenChannelUnderLock(ulong? channelId) =>
        channelId is { } id && _channels.TryGetValue(id, out var channel) && IsUnseenByBotUnderLock(channel);

    // Not judged without a membership of the bot, for the reason of IsUnseenByBotUnderLock.
    private bool LacksEventPermissionUnderLock(ulong guildId, ulong? channelId, RequiredPermissions required) =>
        _botId is { } botId
        && _members.TryGetValue((guildId, botId), out var bot)
        && !required.IsMetBy(EffectivePermissionsUnderLock(_guilds[guildId], channelId is { } id ? _channels[id] : null, bot));

    /// <summary>
    /// Whether the bot may enter a voice or stage channel with its own voice state update (op 4): it needs <c>CONNECT</c> there and, when the
    /// channel already holds as many members as its user limit, bots included, <c>MOVE_MEMBERS</c> (<c>voice-connections.mdx</c>, "Bot users
    /// respect the voice channel's user limit"). Call only under the lock.
    /// </summary>
    private bool MayBotEnterUnderLock(ChannelEntity channel)
    {
        var guild = _guilds[channel.GuildId!.Value];
        var bot = BotMemberUnderLock(guild);
        if ((EffectivePermissionsUnderLock(guild, channel, bot) & ConnectPermission) == 0)
        {
            return false;
        }

        return channel.Voice is not { UserLimit: > 0 and var limit }
            || _voiceStates.Values.Count(voice => voice.ChannelId == channel.Id) < limit
            || (ChannelPermissionsUnderLock(guild, channel, bot) & (ulong)Permissions.MoveUsers) != 0;
    }

    /// <summary>The channels of a guild as <c>GUILD_CREATE</c> lists them: by ascending ID, those the bot does not see obfuscated. Call only under the lock.</summary>
    private ImmutableArray<ChannelSnapshot> ChannelsSeenByBotUnderLock(GuildEntity guild) =>
        [.. guild.ChannelIds.Order().Select(id => SeenByBotUnderLock(_channels[id]))];

    private ChannelSnapshot SeenByBotUnderLock(ChannelEntity channel) =>
        IsUnseenByBotUnderLock(channel) ? Obfuscated(channel.ToSnapshot()) : channel.ToSnapshot();

    /// <summary>
    /// The form of a guild channel the bot does not see (<c>channel.mdx</c>, "Obfuscated Channels"): <c>id</c>, <c>type</c>, <c>position</c> and
    /// <c>parent_id</c> are kept, and <c>guild_id</c> too, which the docs do not cite; the name is replaced, the only flag is
    /// <c>CHANNEL_OBFUSCATED</c> and the only overwrite denies <c>VIEW_CHANNEL</c> to <c>@everyone</c>. The docs do not name the other reduced
    /// fields: here each takes the value it has in a channel nothing was set on (hypothesis).
    /// </summary>
    private static ChannelSnapshot Obfuscated(ChannelSnapshot channel) =>
        channel with
        {
            Name = ObfuscatedChannelName,
            Flags = (int)ChannelFlags.ChannelObfuscated,
            Overwrites = new([
                new PermissionOverwriteValue(channel.GuildId!.Value, PermissionOverwriteKind.Role, Allow: 0, Deny: ViewChannelPermission),
            ]),
            Topic = null,
            Nsfw = false,
            RateLimitPerUser = 0,
            LastMessageId = null,
            LastPinTimestamp = null,
            WasEverPinned = false,
            DefaultAutoArchiveDuration = null,
            DefaultThreadRateLimitPerUser = null,
            Voice = null,
            Forum = null,
        };

    /// <summary>
    /// One commit during which the facts are held (<see cref="TrackBotViewUnderLock"/>). It knows what the bot saw before; at its end it
    /// queues the facts, then a <see cref="ChannelUpdated"/> for each channel whose view changed unannounced: by ascending ID, the
    /// categories last (a category follows its channel: <c>channel.mdx</c>, "Obfuscated Channels"; the order is a hypothesis, UR-214). Last, one
    /// <see cref="ThreadAccessGained"/> for the channels whose threads the bot sees more of than before (<see cref="ThreadAccess"/>): the
    /// client knows the channels by then.
    /// </summary>
    private sealed class BotViewCommit : IDisposable
    {
        private readonly FakeDiscordState _state;
        private readonly GuildEntity _guild;
        private readonly HashSet<ulong> _unseenBefore;
        private readonly Dictionary<ulong, ThreadAccess> _threadAccessBefore;
        private readonly bool _wasMember;
        private readonly bool _sawEveryChannel;
        private readonly List<StateChange> _held = [];

        internal BotViewCommit(FakeDiscordState state, GuildEntity guild)
        {
            _state = state;
            _guild = guild;
            _wasMember = IsBotMember();
            _sawEveryChannel = SeesEveryChannel();
            _unseenBefore = _sawEveryChannel ? [] : [.. guild.ChannelIds.Where(id => state.IsUnseenByBotUnderLock(state._channels[id]))];

            // Nothing to gain for an administrator, nor for a bot that is not there.
            _threadAccessBefore = _wasMember && !_sawEveryChannel ? ThreadAccessByChannel() : [];
        }

        internal void Hold(StateChange change) => _held.Add(change);

        public void Dispose()
        {
            _state._botViewCommit = null;
            var announced = new HashSet<ulong>();
            foreach (var change in _held)
            {
                if (change is ChannelCreated created)
                {
                    announced.Add(created.Channel.Id);
                }
                else if (change is ChannelUpdated updated)
                {
                    announced.Add(updated.Channel.Id);
                }

                _state._subscriber?.Write(AsSeenByBot(change));
            }

            // A bot that arrives or leaves is told about the whole guild, not channel by channel; one that saw every channel and still
            // does has no change to be told.
            if (!_wasMember || !IsBotMember() || (_sawEveryChannel && SeesEveryChannel()))
            {
                return;
            }

            var changed = _guild
                .ChannelIds.Where(id =>
                    !announced.Contains(id) && _unseenBefore.Contains(id) != _state.IsUnseenByBotUnderLock(_state._channels[id])
                )
                .Select(id => _state._channels[id])
                .OrderBy(channel => channel.Kind == ChannelKind.GuildCategory)
                .ThenBy(channel => channel.Id);
            foreach (var channel in changed)
            {
                var update = new ChannelUpdated(_state.NextChangeNumber(), _state.SeenByBotUnderLock(channel));
                _state._subscriber?.Write(update);
            }

            PublishGainedThreadAccess();
        }

        // A channel created in the commit has no thread and is not compared. A channel without an active thread is listed too: a client drops
        // the threads it kept from before the loss of access (gateway-events.mdx, "Thread List Sync").
        private void PublishGainedThreadAccess()
        {
            if (_threadAccessBefore.Count == 0)
            {
                return;
            }

            ImmutableArray<ulong> gained =
            [
                .. ThreadAccessByChannel()
                    .Where(pair => _threadAccessBefore.TryGetValue(pair.Key, out var before) && pair.Value > before)
                    .Select(pair => pair.Key)
                    .Order(),
            ];
            if (gained.IsEmpty)
            {
                return;
            }

            ImmutableArray<ChannelSnapshot> threads =
            [
                .. _state
                    .ActiveThreadsUnderLock(_guild)
                    .Where(thread => gained.Contains(thread.ParentId!.Value) && !_state.IsUnseenByBotUnderLock(thread))
                    .Select(_state.SnapshotOfChannelUnderLock),
            ];
            _state._subscriber?.Write(new ThreadAccessGained(_state.NextChangeNumber(), _guild.Id, gained, threads));
        }

        // The channels that can have threads. Call only while the bot is a member of the guild.
        private Dictionary<ulong, ThreadAccess> ThreadAccessByChannel()
        {
            var bot = _state.BotMemberUnderLock(_guild);
            return _guild
                .ChannelIds.Select(id => _state._channels[id])
                .Where(channel => ChannelTraits.Of(channel.Kind).Family is ChannelFamily.Text or ChannelFamily.Forum)
                .ToDictionary(channel => channel.Id, channel => _state.ThreadAccessUnderLock(_guild, channel, bot));
        }

        // A created or changed channel is told as the bot sees it once the commit is over, a deleted one as the bot last saw it.
        private StateChange AsSeenByBot(StateChange change) =>
            change switch
            {
                ChannelCreated created when IsUnseen(created.Channel) => created with { Channel = Obfuscated(created.Channel) },
                ChannelUpdated updated when IsUnseen(updated.Channel) => updated with { Channel = Obfuscated(updated.Channel) },
                ChannelDeleted deleted when _unseenBefore.Contains(deleted.Channel.Id) => deleted with
                {
                    Channel = Obfuscated(deleted.Channel),
                },
                _ => change,
            };

        private bool IsUnseen(ChannelSnapshot channel) =>
            _state._channels.TryGetValue(channel.Id, out var entity) && _state.IsUnseenByBotUnderLock(entity);

        // The owner or an administrator, whatever the overwrites (permissions.mdx, "Permission Overwrites").
        private bool SeesEveryChannel() =>
            _state._botId is { } botId
            && _state._members.TryGetValue((_guild.Id, botId), out var bot)
            && (_state.GuildPermissionsUnderLock(_guild, bot) & AdministratorPermission) != 0;

        private bool IsBotMember() => _state._botId is { } botId && _state._members.ContainsKey((_guild.Id, botId));
    }
}
