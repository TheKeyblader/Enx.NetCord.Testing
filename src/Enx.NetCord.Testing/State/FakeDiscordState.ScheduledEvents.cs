using System.Collections.Immutable;
using NetCord;

namespace Enx.NetCord.Testing.State;

// Guild scheduled events (ADR 0022, § 1 to § 3, M4-REST-07A). An event is kept by ID, and each guild lists its own; the external events that
// will start or complete by themselves are also indexed by due instant for the deadline pass (FakeDiscordState.Deadlines.cs). Every
// operation resolves its guild first, then the event in that guild, then, in this order: what the bot sees, its permissions on the event as
// it is, a finished event, the channel of arrival, its permissions there, and the form of the result. StateCaller.Fixture skips the lines
// about the bot.
internal sealed partial class FakeDiscordState
{
    /// <summary>The most scheduled or active events a guild holds (<c>guild-scheduled-event.mdx</c>).</summary>
    internal const int MaxUncompletedScheduledEvents = 100;

    // What a stage moderator holds in the stage channel (stage-instance.mdx, "Stage Moderator").
    private const Permissions StageModeratorPermissions = Permissions.ManageChannels | Permissions.MuteUsers | Permissions.MoveUsers;

    private readonly Dictionary<ulong, ScheduledEventEntity> _scheduledEvents = [];

    // The external events that are scheduled (due at their start) or active (due at their end): the deadline pass reads the minimum only.
    private readonly SortedSet<(DateTimeOffset Due, ulong EventId)> _dueScheduledEvents = [];

    /// <summary>
    /// Creates a scheduled event and publishes <see cref="ScheduledEventCreated"/>. Refusals, in order: the guild; a creator of the seed who
    /// is no user (<see cref="StateFailureKind.UnknownUser"/>) or no member (<see cref="StateFailureKind.UnknownMember"/>); for a stage or
    /// voice event, its channel, before any permission read in it (<see cref="StateFailureKind.ScheduledEventFieldRequired"/>,
    /// <see cref="StateFailureKind.UnknownChannel"/>, <see cref="StateFailureKind.CannotExecuteOnChannelType"/>); for the bot, the
    /// permissions (<see cref="StateFailureKind.MissingPermissions"/>); what an external event must and must not have
    /// (<see cref="StateFailureKind.ScheduledEventChannelNotAllowed"/>, <see cref="StateFailureKind.ScheduledEventFieldRequired"/>); the
    /// dates (<see cref="StateFailureKind.ScheduledEventStartInPast"/> for the bot alone,
    /// <see cref="StateFailureKind.ScheduledEventEndBeforeStart"/>); then the limit of
    /// <see cref="MaxUncompletedScheduledEvents"/> (<see cref="StateFailureKind.TooManyScheduledEvents"/>).
    /// </summary>
    internal StateResult<ScheduledEventSnapshot> CreateScheduledEvent(StateCaller caller, ulong guildId, ScheduledEventInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ValidateExplicitId(input.Id, nameof(input));

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied, ref now);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            var creatorId = input.CreatorId;
            if (caller == StateCaller.Bot)
            {
                creatorId = _botId!.Value;
            }
            else if (!_users.ContainsKey(creatorId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, creatorId);
            }
            else if (!_members.ContainsKey((guild.Id, creatorId)))
            {
                return new StateFailure(StateFailureKind.UnknownMember, creatorId);
            }

            ChannelEntity? channel = null;
            if (input.EntityType != GuildScheduledEventEntityType.External)
            {
                var resolved = ResolveScheduledEventChannelUnderLock(guild, input.EntityType, input.ChannelId);
                if (!resolved.TryGetValue(out channel))
                {
                    return resolved.Failure;
                }
            }

            if (
                CheckPermissionsUnderLock(
                    caller,
                    guild,
                    channel,
                    RequiredPermissions.All(Permissions.CreateEvents | ScheduledEventTypePermissions(input.EntityType))
                ) is
                { } missing
            )
            {
                return missing;
            }

            var instant = now ?? ReadClock();
            var external = input.EntityType == GuildScheduledEventEntityType.External;
            if (external && CheckExternalEventUnderLock(guild, input.ChannelId, input.Location, input.EndsAt) is { } incomplete)
            {
                return incomplete;
            }

            var startsAt = input.StartsAt.ToUniversalTime();
            var endsAt = input.EndsAt?.ToUniversalTime();
            if (caller == StateCaller.Bot && startsAt < instant)
            {
                return new StateFailure(StateFailureKind.ScheduledEventStartInPast, guild.Id);
            }

            if (endsAt <= startsAt)
            {
                return new StateFailure(StateFailureKind.ScheduledEventEndBeforeStart, guild.Id);
            }

            var uncompleted = guild.ScheduledEventIds.Count(id => !IsFinished(_scheduledEvents[id].Status));
            if (uncompleted >= MaxUncompletedScheduledEvents)
            {
                return new StateFailure(StateFailureKind.TooManyScheduledEvents, guild.Id, MaxUncompletedScheduledEvents);
            }

            var eventId = ResolveNewId(input.Id, instant);
            _assigned.Add(eventId);
            var entity = new ScheduledEventEntity(eventId, guild.Id, creatorId)
            {
                Name = input.Name,
                Description = input.Description,
                EntityType = input.EntityType,
                ChannelId = channel?.Id,
                Location = external ? input.Location : null,
                StartsAt = startsAt,
                EndsAt = endsAt,
                ImageHash = input.ImageHash,
            };
            _scheduledEvents.Add(eventId, entity);
            guild.ScheduledEventIds.Add(eventId);
            TrackScheduledEventUnderLock(entity);

            var snapshot = SnapshotOf(entity);
            Publish(new ScheduledEventCreated(NextChangeNumber(), guild.Id, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Modifies a scheduled event and publishes <see cref="ScheduledEventUpdated"/>, even without a change. Refusals, in order: the guild;
    /// the event (<see cref="StateFailureKind.UnknownScheduledEvent"/>); for the bot, an event it does not see
    /// (<see cref="StateFailureKind.MissingAccess"/>) and its permissions on the event as it is
    /// (<see cref="StateFailureKind.MissingPermissions"/>); a completed or canceled event
    /// (<see cref="StateFailureKind.ScheduledEventFinished"/>); when the type or the channel changes, the channel of arrival, then the
    /// permissions of the bot there; then the form of the result: a field an active event no longer changes, what its type requires or
    /// refuses, the dates and the status; then, for the start of a stage event, a channel whose stage is already open
    /// (<see cref="StateFailureKind.StageCreationFailed"/>). The bot may ask for the current status again; the seed may not. Starting a
    /// stage event opens the stage of its channel, completing it closes the stage, the fact of the stage first.
    /// </summary>
    internal StateResult<ScheduledEventSnapshot> UpdateScheduledEvent(
        StateCaller caller,
        ulong guildId,
        ulong eventId,
        ScheduledEventUpdate update
    )
    {
        ArgumentNullException.ThrowIfNull(update);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            if (CheckScheduledEventSeenUnderLock(caller, guild, entity) is { } unseen)
            {
                return unseen;
            }

            var channel = entity.ChannelId is { } current ? _channels[current] : null;
            if (CheckScheduledEventManagementUnderLock(caller, guild, entity, entity.EntityType, channel) is { } missing)
            {
                return missing;
            }

            if (IsFinished(entity.Status))
            {
                return Finished(entity);
            }

            var type = update.EntityType ?? entity.EntityType;
            var channelId = update.ChannelId.IsSet ? update.ChannelId.Value : entity.ChannelId;
            if (type != entity.EntityType || channelId != entity.ChannelId)
            {
                ChannelEntity? arrival = null;
                if (type != GuildScheduledEventEntityType.External)
                {
                    var resolved = ResolveScheduledEventChannelUnderLock(guild, type, channelId);
                    if (!resolved.TryGetValue(out arrival))
                    {
                        return resolved.Failure;
                    }
                }

                if (CheckScheduledEventManagementUnderLock(caller, guild, entity, type, arrival) is { } refused)
                {
                    return refused;
                }
            }

            var external = type == GuildScheduledEventEntityType.External;
            var startsAt = update.StartsAt?.ToUniversalTime() ?? entity.StartsAt;
            var endsAt = update.EndsAt.IsSet ? update.EndsAt.Value?.ToUniversalTime() : entity.EndsAt;
            var location =
                !external ? null
                : update.Location.IsSet ? update.Location.Value
                : entity.Location;

            if (entity.Status == GuildScheduledEventStatus.Active)
            {
                var frozen =
                    type != entity.EntityType ? "entity_type"
                    : channelId != entity.ChannelId ? "channel_id"
                    : startsAt != entity.StartsAt ? "scheduled_start_time"
                    : null;
                if (frozen is not null)
                {
                    return new StateFailure(StateFailureKind.ScheduledEventFieldFrozen, entity.Id, Field: frozen);
                }
            }

            if (external)
            {
                // Becoming external takes an explicit "channel_id": null: the fake does not clear the channel by itself (SE17).
                if (entity.EntityType != GuildScheduledEventEntityType.External && !update.ChannelId.IsSet)
                {
                    return new StateFailure(StateFailureKind.ScheduledEventFieldRequired, entity.Id, Field: "channel_id");
                }

                if (CheckExternalEventUnderLock(guild, channelId, location, endsAt) is { } incomplete)
                {
                    return incomplete;
                }
            }

            if (caller == StateCaller.Bot && startsAt != entity.StartsAt && startsAt < (now ??= ReadClock()))
            {
                return new StateFailure(StateFailureKind.ScheduledEventStartInPast, entity.Id);
            }

            if (endsAt <= startsAt)
            {
                return new StateFailure(StateFailureKind.ScheduledEventEndBeforeStart, entity.Id);
            }

            var status = update.Status ?? entity.Status;
            if (
                update.Status is not null
                && !(status == entity.Status ? caller == StateCaller.Bot : IsScheduledEventTransition(entity.Status, status))
            )
            {
                return new StateFailure(StateFailureKind.InvalidScheduledEventTransition, entity.Id, Index: (int)entity.Status);
            }

            // Starting a stage event opens the stage of its channel, the one of arrival: its ID is reserved before the first write.
            ulong? openedStageId = null;
            if (
                type == GuildScheduledEventEntityType.StageInstance
                && entity.Status == GuildScheduledEventStatus.Scheduled
                && status == GuildScheduledEventStatus.Active
            )
            {
                if (_stageInstances.ContainsKey(channelId!.Value))
                {
                    return new StateFailure(StateFailureKind.StageCreationFailed, channelId.Value);
                }

                openedStageId = ResolveNewId(null, now ?? ReadClock());
            }

            entity.Name = update.Name ?? entity.Name;
            entity.Description = update.Description.IsSet ? update.Description.Value : entity.Description;
            entity.ImageHash = update.ImageHash.IsSet ? update.ImageHash.Value : entity.ImageHash;
            entity.EntityType = type;
            entity.ChannelId = channelId;
            entity.Location = location;
            entity.StartsAt = startsAt;
            entity.EndsAt = endsAt;
            if (status != entity.Status)
            {
                ChangeStatusUnderLock(entity, status, openedStageId);
            }
            else
            {
                TrackScheduledEventUnderLock(entity);
            }

            var snapshot = SnapshotOf(entity);
            Publish(new ScheduledEventUpdated(NextChangeNumber(), guild.Id, snapshot));
            return snapshot;
        }
    }

    /// <summary>
    /// Deletes a scheduled event, whatever its status, and publishes <see cref="ScheduledEventDeleted"/>. Refusals, in order: the guild,
    /// the event, then for the bot an event it does not see and its permissions on it.
    /// </summary>
    internal StateResult<ScheduledEventSnapshot> DeleteScheduledEvent(StateCaller caller, ulong guildId, ulong eventId)
    {
        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            if (CheckScheduledEventSeenUnderLock(caller, guild, entity) is { } unseen)
            {
                return unseen;
            }

            var channel = entity.ChannelId is { } current ? _channels[current] : null;
            if (CheckScheduledEventManagementUnderLock(caller, guild, entity, entity.EntityType, channel) is { } missing)
            {
                return missing;
            }

            var snapshot = SnapshotOf(entity);
            CloseStageOfEventUnderLock(entity);
            Publish(new ScheduledEventDeleted(NextChangeNumber(), guild.Id, snapshot));
            RemoveScheduledEventUnderLock(guild, entity);
            return snapshot;
        }
    }

    /// <summary>
    /// Reads a scheduled event, completed or canceled ones too. The bot is refused one it does not see
    /// (<see cref="StateFailureKind.MissingAccess"/>).
    /// </summary>
    internal StateResult<ScheduledEventSnapshot> GetScheduledEvent(StateCaller caller, ulong guildId, ulong eventId)
    {
        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            return CheckScheduledEventSeenUnderLock(caller, guild, entity) is { } unseen ? unseen : SnapshotOf(entity);
        }
    }

    /// <summary>The scheduled and active events of a guild, by ascending ID; for the bot, those it sees.</summary>
    internal StateResult<ImmutableArray<ScheduledEventSnapshot>> ListScheduledEvents(StateCaller caller, ulong guildId)
    {
        lock (_gate)
        {
            var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied);
            if (!access.TryGetValue(out var guild))
            {
                return access.Failure;
            }

            return ListedScheduledEventsUnderLock(guild, caller == StateCaller.Bot ? BotMemberUnderLock(guild) : null);
        }
    }

    /// <summary>
    /// The users interested in an event, by ascending user ID, at most <paramref name="limit"/> of them: those below
    /// <paramref name="before"/> closest to it when it is given, otherwise those above <paramref name="after"/>. Refusals as
    /// <see cref="GetScheduledEvent"/>.
    /// </summary>
    internal StateResult<ImmutableArray<ScheduledEventSubscriber>> ListScheduledEventUsers(
        StateCaller caller,
        ulong guildId,
        ulong eventId,
        ulong? before,
        ulong? after,
        int limit
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);

        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            if (CheckScheduledEventSeenUnderLock(caller, guild, entity) is { } unseen)
            {
                return unseen;
            }

            var page = before is { } ceiling
                ? entity.Subscribers.Where(id => id < ceiling).TakeLast(limit)
                : entity.Subscribers.Where(id => after is not { } floor || id > floor).Take(limit);
            return page.Select(id => new ScheduledEventSubscriber(
                    _users[id].ToSnapshot(),
                    _members.TryGetValue((guild.Id, id), out var member) ? member.ToSnapshot() : null
                ))
                .ToImmutableArray();
        }
    }

    /// <summary>
    /// Records the interest of a member in an event and publishes <see cref="ScheduledEventUserAdded"/>; <see langword="false"/>, with
    /// nothing written, when the user is already interested. Only the seed does it: no route of an application does. Refusals, in order:
    /// the guild, the event, a finished event, then the user (<see cref="StateFailureKind.UnknownUser"/>,
    /// <see cref="StateFailureKind.UnknownMember"/>, <see cref="StateFailureKind.ScheduledEventSubscriberIsBot"/>).
    /// </summary>
    internal StateResult<bool> AddScheduledEventUser(StateCaller caller, ulong guildId, ulong eventId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            if (IsFinished(entity.Status))
            {
                return Finished(entity);
            }

            if (!_users.TryGetValue(userId, out var user))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            if (!_members.ContainsKey((guild.Id, userId)))
            {
                return new StateFailure(StateFailureKind.UnknownMember, userId);
            }

            if (user.IsBot)
            {
                return new StateFailure(StateFailureKind.ScheduledEventSubscriberIsBot, userId);
            }

            if (!entity.Subscribers.Add(userId))
            {
                return false;
            }

            Publish(new ScheduledEventUserAdded(NextChangeNumber(), guild.Id, entity.Id, userId, entity.ChannelId));
            return true;
        }
    }

    /// <summary>
    /// Removes the interest of a user, who may have left the guild, and publishes <see cref="ScheduledEventUserRemoved"/>;
    /// <see langword="false"/>, with nothing written, when the user is not interested. Refusals, in order: the guild, the event, a finished
    /// event, then an unknown user.
    /// </summary>
    internal StateResult<bool> RemoveScheduledEventUser(StateCaller caller, ulong guildId, ulong eventId, ulong userId)
    {
        lock (_gate)
        {
            DateTimeOffset? now = null;
            var found = ResolveScheduledEventUnderLock(caller, guildId, eventId, ref now);
            if (!found.TryGetValue(out var target))
            {
                return found.Failure;
            }

            var (guild, entity) = target;
            if (IsFinished(entity.Status))
            {
                return Finished(entity);
            }

            if (!_users.ContainsKey(userId))
            {
                return new StateFailure(StateFailureKind.UnknownUser, userId);
            }

            if (!entity.Subscribers.Remove(userId))
            {
                return false;
            }

            Publish(new ScheduledEventUserRemoved(NextChangeNumber(), guild.Id, entity.Id, userId, entity.ChannelId));
            return true;
        }
    }

    /// <summary>The external events the deadline pass waits for, by due instant then by ID. Runs no pass: for tests.</summary>
    internal ImmutableArray<(DateTimeOffset Due, ulong EventId)> FindDueScheduledEvents()
    {
        lock (_gate)
        {
            return [.. _dueScheduledEvents];
        }
    }

    /// <summary>
    /// Starts the external events whose start has come and completes those whose end has come, by due instant then by ID, with one
    /// <see cref="ScheduledEventUpdated"/> each; an event past both gets two. The clock is read only when an external event is pending.
    /// Called by <see cref="RunDeadlinesUnderLock"/> alone. Call only under the lock.
    /// </summary>
    private void StartAndEndDueScheduledEventsUnderLock(ref DateTimeOffset? now)
    {
        if (_botViewCommit is not null || _dueScheduledEvents.Count == 0)
        {
            return;
        }

        var instant = now ??= ReadClock();
        while (_dueScheduledEvents.Count > 0 && _dueScheduledEvents.Min.Due <= instant)
        {
            var entity = _scheduledEvents[_dueScheduledEvents.Min.EventId];
            ChangeStatusUnderLock(
                entity,
                entity.Status == GuildScheduledEventStatus.Scheduled
                    ? GuildScheduledEventStatus.Active
                    : GuildScheduledEventStatus.Completed
            );
            Publish(new ScheduledEventUpdated(NextChangeNumber(), entity.GuildId, SnapshotOf(entity)));
        }
    }

    /// <summary>
    /// Deletes the events of a channel that is about to leave the state, finished ones too, by ascending ID, with one
    /// <see cref="ScheduledEventDeleted"/> each, judged on what the bot sees of the channel before it goes (SE11). No status changes. Call
    /// only under the lock, before <see cref="RemoveChannelUnderLock"/> and the <see cref="ChannelDeleted"/>.
    /// </summary>
    private void DeleteScheduledEventsOfChannelUnderLock(GuildEntity guild, ulong channelId)
    {
        foreach (var id in guild.ScheduledEventIds.Where(id => _scheduledEvents[id].ChannelId == channelId).ToArray())
        {
            var entity = _scheduledEvents[id];
            Publish(new ScheduledEventDeleted(NextChangeNumber(), guild.Id, SnapshotOf(entity)));
            RemoveScheduledEventUnderLock(guild, entity);
        }
    }

    // The scheduled and active events of a guild, by ascending ID; those `viewer` sees when one is given. What the list route gives the bot and
    // GUILD_CREATE carries. Call only under the lock.
    private ImmutableArray<ScheduledEventSnapshot> ListedScheduledEventsUnderLock(GuildEntity guild, MemberEntity? viewer) =>
        [
            .. guild
                .ScheduledEventIds.Select(id => _scheduledEvents[id])
                .Where(entity => !IsFinished(entity.Status) && (viewer is null || IsScheduledEventSeenUnderLock(guild, entity, viewer)))
                .Select(SnapshotOf),
        ];

    // The only write of the status (Scheduled to Active, Active to Completed, Scheduled to Canceled): the modification of an event, the
    // opening and closing of a stage and the deadline pass go through it. It publishes nothing for the event, its caller does, but it moves
    // the stage with the event (ADR 0022, § 4) and publishes the fact of the stage, which so comes first (SI6): a completed event closes its
    // stage, and a started one opens a stage under `openedStageId`, the ID its caller reserved (none when the stage is open already). Call
    // only under the lock.
    private void ChangeStatusUnderLock(ScheduledEventEntity entity, GuildScheduledEventStatus status, ulong? openedStageId = null)
    {
        if (openedStageId is { } stageId)
        {
            // The topic is the name of the event, which is at most 100 characters long, a topic 120.
            OpenStageUnderLock(stageId, _channels[entity.ChannelId!.Value], entity.Name, StageInstancePrivacyLevel.GuildOnly, entity.Id);
        }
        else if (status == GuildScheduledEventStatus.Completed)
        {
            CloseStageOfEventUnderLock(entity);
        }

        entity.Status = status;
        TrackScheduledEventUnderLock(entity);
    }

    // The only write of the index of the deadline pass: call after any write of the status, the dates or the type. Only an external event
    // starts and completes by itself. Call only under the lock.
    private void TrackScheduledEventUnderLock(ScheduledEventEntity entity)
    {
        UntrackScheduledEventUnderLock(entity);
        if (entity.EntityType != GuildScheduledEventEntityType.External)
        {
            return;
        }

        var due = entity.Status switch
        {
            GuildScheduledEventStatus.Scheduled => entity.StartsAt,
            GuildScheduledEventStatus.Active => entity.EndsAt,
            _ => null,
        };
        if (due is { } instant)
        {
            entity.TrackedDue = instant;
            _dueScheduledEvents.Add((instant, entity.Id));
        }
    }

    private void UntrackScheduledEventUnderLock(ScheduledEventEntity entity)
    {
        if (entity.TrackedDue is { } tracked)
        {
            _dueScheduledEvents.Remove((tracked, entity.Id));
            entity.TrackedDue = null;
        }
    }

    private void RemoveScheduledEventUnderLock(GuildEntity guild, ScheduledEventEntity entity)
    {
        UntrackScheduledEventUnderLock(entity);
        guild.ScheduledEventIds.Remove(entity.Id);
        _scheduledEvents.Remove(entity.Id);
    }

    // The guild, then the event of that guild: an event of another one is unknown.
    private StateResult<(GuildEntity Guild, ScheduledEventEntity Event)> ResolveScheduledEventUnderLock(
        StateCaller caller,
        ulong guildId,
        ulong eventId,
        ref DateTimeOffset? now
    )
    {
        var access = ResolveOperationGuildUnderLock(caller, guildId, GuildAccessProfile.Denied, ref now);
        if (!access.TryGetValue(out var guild))
        {
            return access.Failure;
        }

        return guild.ScheduledEventIds.Contains(eventId)
            ? (guild, _scheduledEvents[eventId])
            : new StateFailure(StateFailureKind.UnknownScheduledEvent, eventId);
    }

    // The channel of a stage or voice event, resolved before any permission is read in it. No access is judged here: a channel the bot does
    // not see is refused by the permissions it lacks there.
    private StateResult<ChannelEntity> ResolveScheduledEventChannelUnderLock(
        GuildEntity guild,
        GuildScheduledEventEntityType type,
        ulong? channelId
    )
    {
        if (channelId is not { } id)
        {
            return new StateFailure(StateFailureKind.ScheduledEventFieldRequired, guild.Id, Field: "channel_id");
        }

        if (!_channels.TryGetValue(id, out var channel) || channel.GuildId != guild.Id)
        {
            return new StateFailure(StateFailureKind.UnknownChannel, id);
        }

        var expected = type == GuildScheduledEventEntityType.StageInstance ? ChannelKind.GuildStageVoice : ChannelKind.GuildVoice;
        return channel.Kind == expected ? channel : new StateFailure(StateFailureKind.CannotExecuteOnChannelType, id);
    }

    // What an external event must and must not have.
    private static StateFailure? CheckExternalEventUnderLock(GuildEntity guild, ulong? channelId, string? location, DateTimeOffset? endsAt)
    {
        if (channelId is not null)
        {
            return new StateFailure(StateFailureKind.ScheduledEventChannelNotAllowed, guild.Id);
        }

        if (location is null)
        {
            return new StateFailure(StateFailureKind.ScheduledEventFieldRequired, guild.Id, Field: "entity_metadata.location");
        }

        return endsAt is null
            ? new StateFailure(StateFailureKind.ScheduledEventFieldRequired, guild.Id, Field: "scheduled_end_time")
            : null;
    }

    private static Permissions ScheduledEventTypePermissions(GuildScheduledEventEntityType type) =>
        type switch
        {
            GuildScheduledEventEntityType.StageInstance => StageModeratorPermissions,
            GuildScheduledEventEntityType.Voice => Permissions.ViewChannel | Permissions.Connect,
            _ => default,
        };

    // Modifying or deleting an event: MANAGE_EVENTS, or CREATE_EVENTS on an event the bot created, plus the permissions of its type, read in
    // its channel, or in the guild for an external event (guild-scheduled-event.mdx, "Permissions Requirements").
    private StateFailure? CheckScheduledEventManagementUnderLock(
        StateCaller caller,
        GuildEntity guild,
        ScheduledEventEntity entity,
        GuildScheduledEventEntityType type,
        ChannelEntity? channel
    )
    {
        var management =
            entity.CreatorId == _botId
                ? RequiredPermissions.Any(Permissions.ManageEvents | Permissions.CreateEvents)
                : RequiredPermissions.All(Permissions.ManageEvents);
        return CheckPermissionsUnderLock(caller, guild, channel, management)
            ?? CheckPermissionsUnderLock(caller, guild, channel, RequiredPermissions.All(ScheduledEventTypePermissions(type)));
    }

    private StateFailure? CheckScheduledEventSeenUnderLock(StateCaller caller, GuildEntity guild, ScheduledEventEntity entity) =>
        caller == StateCaller.Fixture || IsScheduledEventSeenUnderLock(guild, entity, BotMemberUnderLock(guild))
            ? null
            : new StateFailure(StateFailureKind.MissingAccess, entity.Id);

    // An external event is seen by every member, the others by who sees their channel (SE4).
    private bool IsScheduledEventSeenUnderLock(GuildEntity guild, ScheduledEventEntity entity, MemberEntity viewer) =>
        entity.ChannelId is not { } channelId || IsViewedUnderLock(guild, _channels[channelId], viewer);

    private static bool IsFinished(GuildScheduledEventStatus status) =>
        status is GuildScheduledEventStatus.Completed or GuildScheduledEventStatus.Canceled;

    private static StateFailure Finished(ScheduledEventEntity entity) =>
        new(StateFailureKind.ScheduledEventFinished, entity.Id, Index: (int)entity.Status);

    private static bool IsScheduledEventTransition(GuildScheduledEventStatus from, GuildScheduledEventStatus to) =>
        (from, to)
            is
                (GuildScheduledEventStatus.Scheduled, GuildScheduledEventStatus.Active)
                or
                (GuildScheduledEventStatus.Active, GuildScheduledEventStatus.Completed)
                or
                (GuildScheduledEventStatus.Scheduled, GuildScheduledEventStatus.Canceled);

    private ScheduledEventSnapshot SnapshotOf(ScheduledEventEntity entity) =>
        new(
            entity.Id,
            entity.GuildId,
            entity.ChannelId,
            _users[entity.CreatorId].ToSnapshot(),
            entity.Name,
            entity.Description,
            entity.EntityType,
            entity.Location,
            entity.StartsAt,
            entity.EndsAt,
            entity.Status,
            entity.ImageHash,
            entity.Subscribers.Count,
            StageOfEventUnderLock(entity)?.Id
        );
}
