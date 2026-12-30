using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// The guild routes of M1-REST-06: read the guild, update it, and reorder its channels. Creating a channel is CreateGuildChannel
// (FakeDiscordState.Channels.cs), listing them is ListGuildChannels (FakeDiscordState.cs).
internal sealed partial class FakeDiscordState
{
    /// <summary>
    /// Reads a guild with its roles and member count for a caller (<c>GET /guilds/{guild_id}</c> and <c>/preview</c>). Profile
    /// <see cref="GuildAccessProfile.Hidden"/>: a guild the bot is not a member of is indistinguishable from an unknown one.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>The guild details or <see cref="StateFailureKind.UnknownGuild"/>.</returns>
    internal StateResult<GuildDetails> GetGuildDetails(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Hidden);
            return access.TryGetValue(out var guild) ? DetailsOf(guild) : access.Failure;
        }
    }

    /// <summary>
    /// Projects a guild with its custom emojis; its <see cref="GuildSnapshot.OwnerId"/> is the stored owner every reader reports. Call only
    /// under the lock.
    /// </summary>
    private GuildSnapshot SnapshotOf(GuildEntity guild) =>
        guild.ToSnapshot() with
        {
            Emojis = new(EmojisOfUnderLock(guild)),
            Stickers = new(StickersOfUnderLock(guild)),
        };

    private GuildDetails DetailsOf(GuildEntity guild) =>
        new(
            SnapshotOf(guild),
            [.. guild.RoleIds.Select(id => _roles[id].ToSnapshot())],
            guild.MemberUserIds.Count,
            PresenceCountUnderLock(guild)
        );

    /// <summary>
    /// Projects a complete guild of which the bot is a member (ADR 0009, § 5): the single shape of <c>GUILD_CREATE</c>. Channels by
    /// ascending ID, like <see cref="ListGuildChannels"/>, those the bot does not see obfuscated instead of absent; members in membership
    /// order. Call only under the lock.
    /// </summary>
    /// <param name="guild">The guild.</param>
    /// <param name="botId">The bot user ID; the bot must be a member.</param>
    /// <returns>The projection.</returns>
    private GuildProjection ProjectGuildUnderLock(GuildEntity guild, ulong botId)
    {
        var members = guild
            .MemberUserIds.Select(userId => _members[(guild.Id, userId)])
            .OrderBy(member => member.Ordinal)
            .Select(member => new MemberDetails(member.ToSnapshot(), _users[member.UserId].ToSnapshot()))
            .ToImmutableArray();
        return new GuildProjection(
            DetailsOf(guild),
            ChannelsSeenByBotUnderLock(guild),
            members,
            members.First(member => member.Member.UserId == botId),
            VoiceStatesOfUnderLock(guild.Id),
            PresencesOfUnderLock(guild.Id),
            [.. ActiveThreadsUnderLock(guild).Where(thread => !IsUnseenByBotUnderLock(thread)).Select(SnapshotOfChannelUnderLock)],
            ListedScheduledEventsUnderLock(guild, _members[(guild.Id, botId)]),
            StageInstancesOfUnderLock(guild.Id)
        );
    }

    /// <summary>
    /// Applies a partial update to a guild (<c>PATCH /guilds/{guild_id}</c>). Every refusal comes before the first write: a channel
    /// setting must name a channel of this guild of the right type (AFK: voice; system, rules, public updates and safety alerts: text
    /// or announcement), checked in the order of the spec's schema. A <see cref="GuildUpdated"/> is published only when a value
    /// actually changes. Profile <see cref="GuildAccessProfile.Hidden"/>, like the read. The bot needs
    /// <see cref="RoutePermissions.ModifyGuild"/>, judged after its access and before the channel settings.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The update.</param>
    /// <returns>
    /// The guild after the update, <see cref="StateFailureKind.UnknownGuild"/>, <see cref="StateFailureKind.MissingPermissions"/> or
    /// <see cref="StateFailureKind.InvalidGuildChannelReference"/>.
    /// </returns>
    internal StateResult<GuildDetails> UpdateGuild(StateCaller caller, UpdateGuildInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, input.GuildId, GuildAccessProfile.Hidden);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ModifyGuild) is { } missing)
            {
                return missing;
            }

            var current = guild.Settings;
            var refusal = CheckGuildChannelReference(guild, input.AfkChannel, "afk_channel_id", current.AfkChannelId, voice: true)
                ?? CheckGuildChannelReference(guild, input.SystemChannel, "system_channel_id", current.SystemChannelId, voice: false)
                ?? CheckGuildChannelReference(guild, input.RulesChannel, "rules_channel_id", current.RulesChannelId, voice: false)
                ?? CheckGuildChannelReference(
                    guild,
                    input.PublicUpdatesChannel,
                    "public_updates_channel_id",
                    current.PublicUpdatesChannelId,
                    voice: false
                )
                ?? CheckGuildChannelReference(
                    guild,
                    input.SafetyAlertsChannel,
                    "safety_alerts_channel_id",
                    current.SafetyAlertsChannelId,
                    voice: false
                );
            if (refusal is { } failure)
            {
                return failure;
            }

            var before = guild.ToSnapshot();
            var audit = PrepareAuditUnderLock(guild, AuditLogAction.GuildUpdate, guild.Id, instant: null);

            var changed = false;
            if (input.Name is { } name && !string.Equals(guild.Name, name, StringComparison.Ordinal))
            {
                guild.Name = name;
                changed = true;
            }

            if (input.Description.IsSet && !string.Equals(guild.Description, input.Description.Value, StringComparison.Ordinal))
            {
                guild.Description = input.Description.Value;
                changed = true;
            }

            if (input.Icon.IsSet && !string.Equals(guild.IconHash, input.Icon.Value, StringComparison.Ordinal))
            {
                guild.IconHash = input.Icon.Value;
                changed = true;
            }

            var updated = current with
            {
                VerificationLevel = input.VerificationLevel ?? current.VerificationLevel,
                DefaultMessageNotifications = input.DefaultMessageNotifications ?? current.DefaultMessageNotifications,
                ExplicitContentFilter = input.ExplicitContentFilter ?? current.ExplicitContentFilter,
                PreferredLocale = input.PreferredLocale ?? current.PreferredLocale,
                AfkTimeout = input.AfkTimeout ?? current.AfkTimeout,
                AfkChannelId = input.AfkChannel.IsSet ? input.AfkChannel.Value : current.AfkChannelId,
                SystemChannelId = input.SystemChannel.IsSet ? input.SystemChannel.Value : current.SystemChannelId,
                SystemChannelFlags = input.SystemChannelFlags ?? current.SystemChannelFlags,
                RulesChannelId = input.RulesChannel.IsSet ? input.RulesChannel.Value : current.RulesChannelId,
                PublicUpdatesChannelId = input.PublicUpdatesChannel.IsSet
                    ? input.PublicUpdatesChannel.Value
                    : current.PublicUpdatesChannelId,
                SafetyAlertsChannelId = input.SafetyAlertsChannel.IsSet ? input.SafetyAlertsChannel.Value : current.SafetyAlertsChannelId,
                PremiumProgressBarEnabled = input.PremiumProgressBarEnabled ?? current.PremiumProgressBarEnabled,
                SplashHash = input.Splash.IsSet ? input.Splash.Value : current.SplashHash,
                BannerHash = input.Banner.IsSet ? input.Banner.Value : current.BannerHash,
                DiscoverySplashHash = input.DiscoverySplash.IsSet ? input.DiscoverySplash.Value : current.DiscoverySplashHash,
                HomeHeaderHash = input.HomeHeader.IsSet ? input.HomeHeader.Value : current.HomeHeaderHash,
            };
            if (updated != current)
            {
                guild.Settings = updated;
                changed = true;
            }

            if (changed)
            {
                Publish(new GuildUpdated(NextChangeNumber(), SnapshotOf(guild)));
            }

            RecordAuditUnderLock(audit, AuditChanges.Guild(before, guild.ToSnapshot()));
            return DetailsOf(guild);
        }
    }

    /// <summary>
    /// Replaces the features of a guild (ADR 0018, § 2): the gesture of an administrator or of Discord, which no REST request of the bot
    /// makes, so it takes no <see cref="StateCaller"/>, like <see cref="CreateGuild"/>. Compared as sets: the same set writes nothing
    /// (the stored order stays) and publishes nothing; otherwise one <see cref="GuildUpdated"/>. No channel is touched and no ID is
    /// allocated.
    /// </summary>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="features">The complete set of features.</param>
    /// <returns>Whether the set changed, or <see cref="StateFailureKind.UnknownGuild"/>.</returns>
    internal StateResult<bool> SetGuildFeatures(ulong guildId, EquatableArray<string> features)
    {
        lock (_gate)
        {
            // A gesture on a guild that resolves none: what is due happens first all the same (ADR 0021, § 6).
            DateTimeOffset? now = null;
            RunDeadlinesUnderLock(guild: null, ref now);
            if (!_guilds.TryGetValue(guildId, out var guild))
            {
                return new StateFailure(StateFailureKind.UnknownGuild, guildId);
            }

            var replacement = DistinctFeatures(features);
            if (guild.Features.ToHashSet(StringComparer.Ordinal).SetEquals(replacement))
            {
                return false;
            }

            guild.Features = replacement;
            Publish(new GuildUpdated(NextChangeNumber(), SnapshotOf(guild)));
            return true;
        }
    }

    /// <summary>A guild holds each feature once, in the order first given.</summary>
    private static EquatableArray<string> DistinctFeatures(EquatableArray<string> features) =>
        EquatableArray<string>.From(features.Distinct(StringComparer.Ordinal));

    /// <summary>
    /// The only reading of the features of a guild, by ordinal comparison: the rules that make a channel depend on the guild
    /// (<c>CanBecome</c>, <c>CanCreate</c> and <c>IsRequiredForCommunity</c>) go through it.
    /// </summary>
    private static bool HasFeature(GuildEntity guild, string name) => guild.Features.Contains(name, StringComparer.Ordinal);

    /// <summary>Checks that a channel setting names a channel of the guild of the right type. A cleared, unchanged or unset setting is not checked. Call only under the lock.</summary>
    private StateFailure? CheckGuildChannelReference(GuildEntity guild, Change<ulong?> change, string field, ulong? current, bool voice)
    {
        if (!change.IsSet || change.Value is not { } id || id == current)
        {
            return null;
        }

        if (
            _channels.TryGetValue(id, out var channel)
            && channel.GuildId == guild.Id
            && (voice ? channel.Kind == ChannelKind.GuildVoice : channel.Kind is ChannelKind.GuildText or ChannelKind.GuildAnnouncement)
        )
        {
            return null;
        }

        return new StateFailure(StateFailureKind.InvalidGuildChannelReference, id, Field: field);
    }

    /// <summary>Returns the settings without any reference to a channel, or <see langword="null"/> when none pointed to it.</summary>
    private static GuildSettings? ClearChannelReferences(GuildSettings settings, ulong channelId)
    {
        var cleared = settings with
        {
            AfkChannelId = settings.AfkChannelId == channelId ? null : settings.AfkChannelId,
            SystemChannelId = settings.SystemChannelId == channelId ? null : settings.SystemChannelId,
            RulesChannelId = settings.RulesChannelId == channelId ? null : settings.RulesChannelId,
            PublicUpdatesChannelId = settings.PublicUpdatesChannelId == channelId ? null : settings.PublicUpdatesChannelId,
            SafetyAlertsChannelId = settings.SafetyAlertsChannelId == channelId ? null : settings.SafetyAlertsChannelId,
        };
        return cleared == settings ? null : cleared;
    }

    /// <summary>Installs the application in a guild without its bot user (ADR 0004, amendment 04L). True when the guild was not installed; false, with nothing written, when it already was.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <returns>Whether the guild was installed by this call, <see cref="StateFailureKind.UnknownGuild"/> or <see cref="StateFailureKind.MissingAccess"/>.</returns>
    /// <exception cref="InvalidOperationException">The bot identity does not exist yet.</exception>
    internal StateResult<bool> InstallApplication(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            if (_botId is null)
            {
                throw new InvalidOperationException("The application cannot be installed: the bot identity does not exist yet.");
            }

            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (_access.IsApplicationInstalled(guild))
            {
                return false;
            }

            guild.ApplicationAuthorized = true;
            Publish(new ApplicationInstalled(NextChangeNumber(), guild.Id));
            return true;
        }
    }

    /// <summary>
    /// Applies the batch of <c>PATCH /guilds/{guild_id}/channels</c> (ADR 0013, § 4): the whole batch is checked before the first
    /// write, then applied in the order of the array, in one commit. Checks, in order: at most one entry carries a parent
    /// (<see cref="StateFailureKind.TooManyParentChanges"/>; every such entry counts, whether its value is the current parent,
    /// <see langword="null"/>, repeated on the same channel or given to an unknown ID), then entry by entry the rights of the
    /// <see cref="StateCaller.Bot"/> caller (ADR 0019, § 2) and the parent invariants of § 2 for the channel that moves. An entry whose ID is
    /// not a channel of this guild is ignored. <see cref="ChannelPlacement.LockPermissions"/> copies the overwrites of the new category onto
    /// the channel that moves into it. One <see cref="ChannelUpdated"/> is published per channel whose position, parent or overwrites really
    /// differ after the batch, by order of first appearance in the array; a channel named twice gets one.
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="guildId">The guild ID.</param>
    /// <param name="placements">The entries, in order.</param>
    /// <returns>
    /// The number of channels that changed, <see cref="StateFailureKind.UnknownGuild"/>/<see cref="StateFailureKind.MissingAccess"/>,
    /// <see cref="StateFailureKind.MissingPermissions"/>, <see cref="StateFailureKind.TooManyParentChanges"/>, or a parent refusal
    /// (<see cref="StateFailureKind.InvalidChannelParent"/>, <see cref="StateFailureKind.ChannelParentNotCategory"/>,
    /// <see cref="StateFailureKind.ChannelCannotHaveParent"/>, <see cref="StateFailureKind.ChannelParentFull"/>).
    /// </returns>
    internal StateResult<int> UpdateChannelPositions(StateCaller caller, ulong guildId, IReadOnlyList<ChannelPlacement> placements)
    {
        ArgumentNullException.ThrowIfNull(placements);
        var entries = placements.ToArray(); // copy: the caller's list may change under us

        lock (_gate)
        {
            using var view = TrackBotViewUnderLock(guildId);
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            if (entries.Count(entry => entry.Parent.IsSet) > 1)
            {
                return new StateFailure(StateFailureKind.TooManyParentChanges, guild.Id);
            }

            // Entry by entry, in the order of the array: the rights on the channel, then its new parent, then the rights there. Everything is
            // judged on the state before the batch, and before anything is written.
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];
                if (FindGuildChannel(entry.ChannelId) is not { } channel)
                {
                    continue;
                }

                if (CheckPlacementOfChannelUnderLock(caller, guild, channel, entry) is { } refusal)
                {
                    return refusal;
                }

                if (
                    entry.Parent.IsSet
                    && entry.Parent.Value != channel.ParentId
                    && entry.Parent.Value is { } parentId
                    && CheckParent(guild, channel.Kind, parentId) is { } parentFailure
                )
                {
                    return parentFailure with { Index = index }; // the REST layer reports it at `N.parent_id`
                }

                if (CheckPlacementDestinationUnderLock(caller, guild, channel, entry) is { } destination)
                {
                    return destination;
                }
            }

            // What the audit log counts is known before the first write, as its entry is prepared before it.
            var moved = entries
                .Select(entry => entry.ChannelId)
                .Distinct()
                .Count(channelId => FindGuildChannel(channelId) is { } channel && Moves(channel, entries));
            var audit =
                moved == 0
                    ? null
                    : PrepareAuditUnderLock(guild, AuditLogAction.ChannelPositionUpdate, targetId: null, instant: null, new(Count: moved));

            var before = new Dictionary<ulong, (int Position, ulong? ParentId, ImmutableArray<PermissionOverwriteValue> Overwrites)>();
            var order = new List<ulong>();
            foreach (var entry in entries)
            {
                if (FindGuildChannel(entry.ChannelId) is not { } channel)
                {
                    continue; // observed: an unknown ID is ignored (UR-009)
                }

                if (before.TryAdd(channel.Id, (channel.Position, channel.ParentId, channel.Overwrites)))
                {
                    order.Add(channel.Id);
                }

                if (entry.Position is { } position)
                {
                    channel.Position = position;
                }

                if (entry.Parent.IsSet)
                {
                    // `lock_permissions` copies the list of the category the channel moves into (guild.mdx); nothing judges the copy.
                    if (entry.LockPermissions && entry.Parent.Value is { } parentId && parentId != channel.ParentId)
                    {
                        channel.Overwrites = _channels[parentId].Overwrites;
                    }

                    channel.ParentId = entry.Parent.Value;
                }
            }

            var changed = 0;
            foreach (var channelId in order)
            {
                var channel = _channels[channelId];
                var (oldPosition, oldParentId, oldOverwrites) = before[channelId];
                if (
                    (oldPosition, oldParentId) != (channel.Position, channel.ParentId)
                    || !SameOverwrites(oldOverwrites, channel.Overwrites)
                )
                {
                    Publish(new ChannelUpdated(NextChangeNumber(), channel.ToSnapshot()));
                    changed++;
                }
            }

            RecordAuditUnderLock(audit);
            return changed;

            // Whether the batch leaves the channel elsewhere: the last position given to it, or the parent given to it, differs.
            static bool Moves(ChannelEntity channel, ChannelPlacement[] batch)
            {
                var position = channel.Position;
                var parentId = channel.ParentId;
                foreach (var entry in batch.Where(entry => entry.ChannelId == channel.Id))
                {
                    position = entry.Position ?? position;
                    parentId = entry.Parent.IsSet ? entry.Parent.Value : parentId;
                }

                return (position, parentId) != (channel.Position, channel.ParentId);
            }

            // A thread has no position: its ID is ignored like an unknown one.
            ChannelEntity? FindGuildChannel(ulong channelId) =>
                _channels.TryGetValue(channelId, out var channel) && channel.GuildId == guild.Id && channel.Thread is null ? channel : null;
        }
    }

    // What an entry of the position batch takes of the bot on the channel it names (ADR 0019, § 2; guild.mdx, "Modify Guild Channel
    // Positions"). A position alone takes MANAGE_CHANNELS in the guild or on the current category, seen or not. A parent takes the channel
    // seen and MANAGE_CHANNELS on it, else 50001; `lock_permissions` takes MANAGE_ROLES there too.
    private StateFailure? CheckPlacementOfChannelUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ChannelEntity channel,
        ChannelPlacement entry
    )
    {
        if (caller == StateCaller.Fixture)
        {
            return null;
        }

        if (!entry.Parent.IsSet)
        {
            return
                CheckPermissionsUnderLock(caller, guild, channel: null, RoutePermissions.ManageChannels) is { } missing
                && (
                    channel.ParentId is not { } parentId
                    || CheckPermissionsUnderLock(caller, guild, _channels[parentId], RoutePermissions.ManageChannels) is not null
                )
                ? missing with
                {
                    ResourceId = channel.Id,
                }
                : null;
        }

        if (
            !IsViewedUnderLock(guild, channel, BotMemberUnderLock(guild))
            || CheckPermissionsUnderLock(caller, guild, channel, RoutePermissions.ManageChannels) is not null
        )
        {
            return new StateFailure(StateFailureKind.MissingAccess, channel.Id);
        }

        return entry.LockPermissions ? CheckPermissionsUnderLock(caller, guild, channel, RoutePermissions.ManageRoles) : null;
    }

    // A parent also takes MANAGE_CHANNELS where the channel goes: the category, or the guild for a channel that leaves its category.
    private StateFailure? CheckPlacementDestinationUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ChannelEntity channel,
        ChannelPlacement entry
    )
    {
        if (!entry.Parent.IsSet)
        {
            return null;
        }

        var destination = entry.Parent.Value is { } parentId ? _channels.GetValueOrDefault(parentId) : null;
        return CheckPermissionsUnderLock(caller, guild, destination, RoutePermissions.ManageChannels) is null
            ? null
            : new StateFailure(StateFailureKind.MissingAccess, destination?.Id ?? channel.Id);
    }
}
