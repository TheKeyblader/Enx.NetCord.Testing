using NetCord;

namespace Enx.NetCord.Testing.State;

// The guild scheduled events of M4-REST-07A (ADR 0022): the entity, its detached values, the facts and the inputs. The operations are in
// FakeDiscordState.ScheduledEvents.cs.

/// <summary>
/// A guild scheduled event (ADR 0022, § 1). It leaves the state when it is deleted or when its channel is removed; a completed or canceled
/// event stays. It has no privacy level (always guild only), no recurrence and no entity ID.
/// </summary>
/// <param name="id">The event ID.</param>
/// <param name="guildId">The guild.</param>
/// <param name="creatorId">The user who created the event.</param>
internal sealed class ScheduledEventEntity(ulong id, ulong guildId, ulong creatorId)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong CreatorId { get; } = creatorId;
    internal required string Name { get; set; }
    internal string? Description { get; set; }
    internal required GuildScheduledEventEntityType EntityType { get; set; }

    // The stage or voice channel; null for an external event.
    internal ulong? ChannelId { get; set; }

    // The place of an external event; null for the others.
    internal string? Location { get; set; }

    internal required DateTimeOffset StartsAt { get; set; }
    internal DateTimeOffset? EndsAt { get; set; }

    // Written by ChangeStatusUnderLock alone.
    internal GuildScheduledEventStatus Status { get; set; } = GuildScheduledEventStatus.Scheduled;

    internal string? ImageHash { get; set; }

    // The interested users, by ascending ID; a member who leaves stays in it.
    internal SortedSet<ulong> Subscribers { get; } = [];

    // The instant under which the event is in the index of the deadline pass, or null when it is not in it.
    internal DateTimeOffset? TrackedDue { get; set; }
}

/// <summary>A detached scheduled event.</summary>
/// <param name="Id">The event ID.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelId">The stage or voice channel, or <see langword="null"/> for an external event.</param>
/// <param name="Creator">The user who created the event.</param>
/// <param name="Name">The name.</param>
/// <param name="Description">The description, or <see langword="null"/>.</param>
/// <param name="EntityType">Where the event happens.</param>
/// <param name="Location">The place of an external event, or <see langword="null"/>.</param>
/// <param name="StartsAt">The scheduled start.</param>
/// <param name="EndsAt">The scheduled end, or <see langword="null"/>.</param>
/// <param name="Status">The status.</param>
/// <param name="ImageHash">The cover image hash, or <see langword="null"/>.</param>
/// <param name="UserCount">The number of interested users.</param>
/// <param name="EntityId">The stage instance that goes with an active stage event, or <see langword="null"/>.</param>
internal sealed record ScheduledEventSnapshot(
    ulong Id,
    ulong GuildId,
    ulong? ChannelId,
    UserSnapshot Creator,
    string Name,
    string? Description,
    GuildScheduledEventEntityType EntityType,
    string? Location,
    DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt,
    GuildScheduledEventStatus Status,
    string? ImageHash,
    int UserCount,
    ulong? EntityId
);

/// <summary>A user interested in a scheduled event.</summary>
/// <param name="User">The user.</param>
/// <param name="Member">The membership of the user in the guild of the event, or <see langword="null"/> once they are no longer a member.</param>
internal sealed record ScheduledEventSubscriber(UserSnapshot User, MemberSnapshot? Member);

/// <summary>A scheduled event was created (the Gateway will turn it into <c>GUILD_SCHEDULED_EVENT_CREATE</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Event">The event.</param>
internal sealed record ScheduledEventCreated(long Number, ulong GuildId, ScheduledEventSnapshot Event) : StateChange(Number);

/// <summary>
/// A scheduled event was modified, started, completed or canceled (<c>GUILD_SCHEDULED_EVENT_UPDATE</c>, M4-REST-07D). Every accepted
/// modification publishes one, even without a change.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Event">The event after the change.</param>
internal sealed record ScheduledEventUpdated(long Number, ulong GuildId, ScheduledEventSnapshot Event) : StateChange(Number);

/// <summary>A scheduled event was deleted, alone or with its channel (<c>GUILD_SCHEDULED_EVENT_DELETE</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Event">The event as it was.</param>
internal sealed record ScheduledEventDeleted(long Number, ulong GuildId, ScheduledEventSnapshot Event) : StateChange(Number);

/// <summary>A user became interested in a scheduled event (<c>GUILD_SCHEDULED_EVENT_USER_ADD</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="EventId">The event.</param>
/// <param name="UserId">The user.</param>
/// <param name="ChannelId">The channel of the event, or <see langword="null"/>: it decides whether the bot is told.</param>
internal sealed record ScheduledEventUserAdded(long Number, ulong GuildId, ulong EventId, ulong UserId, ulong? ChannelId)
    : StateChange(Number);

/// <summary>A user is no longer interested in a scheduled event (<c>GUILD_SCHEDULED_EVENT_USER_REMOVE</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="EventId">The event.</param>
/// <param name="UserId">The user.</param>
/// <param name="ChannelId">The channel of the event, or <see langword="null"/>: it decides whether the bot is told.</param>
internal sealed record ScheduledEventUserRemoved(long Number, ulong GuildId, ulong EventId, ulong UserId, ulong? ChannelId)
    : StateChange(Number);

/// <summary>A request to create a scheduled event.</summary>
/// <param name="Name">The name.</param>
/// <param name="EntityType">Where the event happens.</param>
/// <param name="StartsAt">The scheduled start; in the past only from the seed.</param>
internal sealed record ScheduledEventInput(string Name, GuildScheduledEventEntityType EntityType, DateTimeOffset StartsAt)
{
    /// <summary>Gets the scheduled end, required for an external event.</summary>
    internal DateTimeOffset? EndsAt { get; init; }

    /// <summary>Gets the channel of a stage or voice event; an external one has none.</summary>
    internal ulong? ChannelId { get; init; }

    /// <summary>Gets the place of an external event; ignored for the others.</summary>
    internal string? Location { get; init; }

    /// <summary>Gets the description.</summary>
    internal string? Description { get; init; }

    /// <summary>Gets the hash of the cover image.</summary>
    internal string? ImageHash { get; init; }

    /// <summary>Gets the member who creates the event; seed only, the bot creates its own.</summary>
    internal ulong CreatorId { get; init; }

    /// <summary>Gets an explicit ID; seed only.</summary>
    internal ulong? Id { get; init; }
}

/// <summary>A partial modification of a scheduled event: what is not set does not change.</summary>
internal sealed record ScheduledEventUpdate
{
    /// <summary>Gets the new name.</summary>
    internal string? Name { get; init; }

    /// <summary>Gets the new description, <see langword="null"/> clearing it.</summary>
    internal Change<string> Description { get; init; }

    /// <summary>Gets the hash of the new cover image, <see langword="null"/> removing it.</summary>
    internal Change<string> ImageHash { get; init; }

    /// <summary>Gets the new type.</summary>
    internal GuildScheduledEventEntityType? EntityType { get; init; }

    /// <summary>Gets the new channel; a sent <see langword="null"/> is not the same as nothing sent.</summary>
    internal Change<ulong?> ChannelId { get; init; }

    /// <summary>Gets the new place, <see langword="null"/> clearing it; ignored unless the event is external after the modification.</summary>
    internal Change<string> Location { get; init; }

    /// <summary>Gets the new start.</summary>
    internal DateTimeOffset? StartsAt { get; init; }

    /// <summary>Gets the new end, <see langword="null"/> removing it.</summary>
    internal Change<DateTimeOffset?> EndsAt { get; init; }

    /// <summary>Gets the requested status.</summary>
    internal GuildScheduledEventStatus? Status { get; init; }
}
