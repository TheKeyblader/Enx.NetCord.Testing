using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// Stage instances (ADR 0022, § 4, M4-REST-07B), at most one per stage channel. Every operation resolves its channel first; then a creation
// refuses a channel that is not a stage, the bot must be a stage moderator except to read, and only then is the stage looked for. A stage and
// its scheduled event move together: the starting and completing sides are in ChangeStatusUnderLock (FakeDiscordState.ScheduledEvents.cs),
// which every change of status goes through, and the closing of a stage here completes its event through it. No operation reads or writes a
// voice state, and none writes a message.
internal sealed partial class FakeDiscordState
{
    // By stage channel ID.
    private readonly Dictionary<ulong, StageInstanceEntity> _stageInstances = [];

    /// <summary>
    /// Opens a stage and publishes <see cref="StageInstanceCreated"/>, then, when it names a scheduled event, starts that event and publishes
    /// <see cref="ScheduledEventUpdated"/>. Refusals, in order: the channel (<see cref="StateFailureKind.UnknownChannel"/>,
    /// <see cref="StateFailureKind.MissingAccess"/>); a channel that is not a stage (<see cref="StateFailureKind.CannotExecuteOnChannelType"/>);
    /// for the bot, a stage moderator's permissions (<see cref="StateFailureKind.MissingPermissions"/>); an open stage
    /// (<see cref="StateFailureKind.StageAlreadyOpen"/>); an event the guild does not have (<see cref="StateFailureKind.UnknownScheduledEvent"/>);
    /// one that is not the scheduled stage event of this channel (<see cref="StateFailureKind.InvalidStageScheduledEvent"/>).
    /// </summary>
    internal StateResult<StageInstanceSnapshot> CreateStageInstance(StateCaller caller, StageInstanceInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var access = ResolveOperationChannelUnderLock(caller, input.ChannelId, ref now);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            if (channel.Kind != ChannelKind.GuildStageVoice)
            {
                return new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channel.Id);
            }

            if (CheckStageModeratorUnderLock(caller, channel) is { } missing)
            {
                return missing;
            }

            if (_stageInstances.ContainsKey(channel.Id))
            {
                return new StateFailure(StateFailureKind.StageAlreadyOpen, channel.Id);
            }

            ScheduledEventEntity? linked = null;
            if (input.ScheduledEventId is { } eventId)
            {
                if (!_guilds[channel.GuildId!.Value].ScheduledEventIds.Contains(eventId))
                {
                    return new StateFailure(StateFailureKind.UnknownScheduledEvent, eventId);
                }

                linked = _scheduledEvents[eventId];
                if (
                    linked.EntityType != GuildScheduledEventEntityType.StageInstance
                    || linked.ChannelId != channel.Id
                    || linked.Status != GuildScheduledEventStatus.Scheduled
                )
                {
                    return new StateFailure(StateFailureKind.InvalidStageScheduledEvent, eventId);
                }
            }

            var id = ResolveNewId(input.Id, now ?? ReadClock());
            var snapshot = OpenStageUnderLock(id, channel, input.Topic, input.PrivacyLevel, linked?.Id);
            if (linked is not null)
            {
                // The stage is open already: starting its event opens nothing more.
                ChangeStatusUnderLock(linked, GuildScheduledEventStatus.Active);
                Publish(new ScheduledEventUpdated(NextChangeNumber(), linked.GuildId, SnapshotOf(linked)));
            }

            return snapshot;
        }
    }

    /// <summary>
    /// Reads the stage of a channel. Refusals: the channel, then <see cref="StateFailureKind.UnknownStageInstance"/> for a channel without
    /// one, of whatever type. No permission is judged beyond the access to the channel.
    /// </summary>
    internal StateResult<StageInstanceSnapshot> GetStageInstance(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            var access = ResolveOperationChannelUnderLock(caller, channelId);
            if (!access.TryGetValue(out var channel))
            {
                return access.Failure;
            }

            return _stageInstances.TryGetValue(channel.Id, out var stage)
                ? SnapshotOf(stage)
                : new StateFailure(StateFailureKind.UnknownStageInstance, channel.Id);
        }
    }

    /// <summary>
    /// Modifies the stage of a channel and publishes <see cref="StageInstanceUpdated"/>, even without a change; what is
    /// <see langword="null"/> does not change. Refusals, in order: the channel; for the bot, a stage moderator's permissions; no stage. The
    /// name of the scheduled event of the stage is not touched.
    /// </summary>
    internal StateResult<StageInstanceSnapshot> UpdateStageInstance(
        StateCaller caller,
        ulong channelId,
        string? topic,
        StageInstancePrivacyLevel? privacyLevel
    )
    {
        lock (_gate)
        {
            var found = ResolveManagedStageUnderLock(caller, channelId);
            if (!found.TryGetValue(out var stage))
            {
                return found.Failure;
            }

            stage.Topic = topic ?? stage.Topic;
            stage.PrivacyLevel = privacyLevel ?? stage.PrivacyLevel;
            var snapshot = SnapshotOf(stage);
            Publish(new StageInstanceUpdated(NextChangeNumber(), stage.GuildId, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Closes the stage of a channel and publishes <see cref="StageInstanceDeleted"/>, then, when it has a scheduled event, completes that
    /// event and publishes <see cref="ScheduledEventUpdated"/>. Refusals as <see cref="UpdateStageInstance"/>.
    /// </summary>
    internal StateResult<StageInstanceSnapshot> DeleteStageInstance(StateCaller caller, ulong channelId)
    {
        lock (_gate)
        {
            var found = ResolveManagedStageUnderLock(caller, channelId);
            if (!found.TryGetValue(out var stage))
            {
                return found.Failure;
            }

            var snapshot = CloseStageUnderLock(stage);
            if (stage.ScheduledEventId is { } eventId)
            {
                // The stage of an event lives exactly as long as the event is active. No permission on the event is judged (SI6).
                var linked = _scheduledEvents[eventId];
                ChangeStatusUnderLock(linked, GuildScheduledEventStatus.Completed);
                Publish(new ScheduledEventUpdated(NextChangeNumber(), linked.GuildId, SnapshotOf(linked)));
            }

            return snapshot;
        }
    }

    // The stage the caller may modify or close: the channel, the permissions, then the stage. Call only under the lock.
    private StateResult<StageInstanceEntity> ResolveManagedStageUnderLock(StateCaller caller, ulong channelId)
    {
        var access = ResolveOperationChannelUnderLock(caller, channelId);
        if (!access.TryGetValue(out var channel))
        {
            return access.Failure;
        }

        if (CheckStageModeratorUnderLock(caller, channel) is { } missing)
        {
            return missing;
        }

        return _stageInstances.TryGetValue(channel.Id, out var stage)
            ? stage
            : new StateFailure(StateFailureKind.UnknownStageInstance, channel.Id);
    }

    // stage-instance.mdx, "Stage Moderator": the three permissions, in the channel. A private channel has none to judge.
    private StateFailure? CheckStageModeratorUnderLock(StateCaller caller, ChannelEntity channel) =>
        CheckChannelPermissionsUnderLock(caller, channel, RequiredPermissions.All(StageModeratorPermissions));

    // Call only under the lock, after every refusal and with an ID resolved by ResolveNewId.
    private StageInstanceSnapshot OpenStageUnderLock(
        ulong id,
        ChannelEntity channel,
        string topic,
        StageInstancePrivacyLevel privacyLevel,
        ulong? scheduledEventId
    )
    {
        _assigned.Add(id);
        var stage = new StageInstanceEntity(id, channel.GuildId!.Value, channel.Id)
        {
            Topic = topic,
            PrivacyLevel = privacyLevel,
            ScheduledEventId = scheduledEventId,
        };
        _stageInstances.Add(channel.Id, stage);
        var snapshot = SnapshotOf(stage);
        Publish(new StageInstanceCreated(NextChangeNumber(), stage.GuildId, snapshot));
        return snapshot;
    }

    private StageInstanceSnapshot CloseStageUnderLock(StageInstanceEntity stage)
    {
        var snapshot = SnapshotOf(stage);
        _stageInstances.Remove(stage.ChannelId);
        Publish(new StageInstanceDeleted(NextChangeNumber(), stage.GuildId, snapshot));
        return snapshot;
    }

    // The stage that goes with an event: open exactly while the event is active; none for another event.
    private StageInstanceEntity? StageOfEventUnderLock(ScheduledEventEntity entity) =>
        entity.ChannelId is { } channelId && _stageInstances.TryGetValue(channelId, out var stage) && stage.ScheduledEventId == entity.Id
            ? stage
            : null;

    // Closes it when the event completes or is deleted; nothing for another event, or once it is closed.
    private void CloseStageOfEventUnderLock(ScheduledEventEntity entity)
    {
        if (StageOfEventUnderLock(entity) is { } stage)
        {
            CloseStageUnderLock(stage);
        }
    }

    // The stage of a channel about to leave the state. Its event left just before it (DeleteScheduledEventsOfChannelUnderLock), so that no
    // status changes. Call only under the lock, before RemoveChannelUnderLock.
    private void DeleteStageInstanceOfChannelUnderLock(ulong channelId)
    {
        if (_stageInstances.TryGetValue(channelId, out var stage))
        {
            CloseStageUnderLock(stage);
        }
    }

    // The open stages of a guild, by ascending ID, whatever the bot sees (SI8). What GUILD_CREATE carries. Call only under the lock.
    private ImmutableArray<StageInstanceSnapshot> StageInstancesOfUnderLock(ulong guildId) =>
        [.. _stageInstances.Values.Where(stage => stage.GuildId == guildId).OrderBy(stage => stage.Id).Select(SnapshotOf)];

    private static StageInstanceSnapshot SnapshotOf(StageInstanceEntity stage) =>
        new(stage.Id, stage.GuildId, stage.ChannelId, stage.Topic, stage.PrivacyLevel, stage.ScheduledEventId);
}
