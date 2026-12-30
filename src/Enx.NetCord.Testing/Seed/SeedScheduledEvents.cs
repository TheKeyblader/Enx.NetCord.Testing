using Enx.NetCord.Testing.Rest.Routes.ScheduledEvents;
using Enx.NetCord.Testing.State;
using NetCord;

namespace Enx.NetCord.Testing;

/// <summary>
/// The scheduled event gestures of the seed (ADR 0022): each validates its arguments as the routes do, then runs the operation of the state
/// as the fixture caller and describes its refusal. No REST request is recorded.
/// </summary>
internal static class SeedScheduledEvents
{
    /// <summary>Creates an external event.</summary>
    public static ulong CreateExternal(
        FakeDiscord fake,
        ulong guildId,
        string name,
        ulong creatorId,
        string location,
        DateTimeOffset start,
        DateTimeOffset end,
        ulong? id,
        string? description
    )
    {
        ArgumentNullException.ThrowIfNull(location);
        ValidateLength(location, ScheduledEventValidators.MaxLocationLength, nameof(location), "A location");
        CheckArguments(name, start, end, id, description);
        fake.ThrowIfDisposed();

        var input = new ScheduledEventInput(name, GuildScheduledEventEntityType.External, start)
        {
            EndsAt = end,
            Location = location,
            Description = description,
            CreatorId = creatorId,
            Id = id,
        };
        return Create(fake, guildId, input);
    }

    /// <summary>Creates an event hosted in a voice or stage channel: a stage event in a stage channel, a voice event otherwise.</summary>
    public static ulong CreateInChannel(
        FakeDiscord fake,
        ulong channelId,
        string name,
        ulong creatorId,
        DateTimeOffset start,
        DateTimeOffset? end,
        ulong? id,
        string? description
    )
    {
        CheckArguments(name, start, end, id, description);
        fake.ThrowIfDisposed();
        if (fake.State.FindChannel(channelId) is not { GuildId: { } guildId } channel)
        {
            throw SeedGuard.Describe(new StateFailure(StateFailureKind.UnknownChannel, channelId));
        }

        var type =
            channel.Kind == ChannelKind.GuildStageVoice ? GuildScheduledEventEntityType.StageInstance : GuildScheduledEventEntityType.Voice;
        var input = new ScheduledEventInput(name, type, start)
        {
            EndsAt = end,
            ChannelId = channelId,
            Description = description,
            CreatorId = creatorId,
            Id = id,
        };
        return Create(fake, guildId, input);
    }

    /// <summary>Records the interest of a member, which must change something.</summary>
    public static void Subscribe(FakeDiscord fake, ulong guildId, ulong eventId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.AddScheduledEventUser(StateCaller.Fixture, guildId, eventId, userId);
        if (!result.TryGetValue(out var added))
        {
            throw result.Failure.Kind switch
            {
                StateFailureKind.ScheduledEventFinished => SubscriptionsFrozen(result.Failure),
                StateFailureKind.ScheduledEventSubscriberIsBot => new InvalidOperationException(
                    $"User {userId} is a bot: apps cannot subscribe to scheduled events."
                ),
                _ => Describe(guildId, result.Failure),
            };
        }

        if (!added)
        {
            throw new InvalidOperationException($"User {userId} is already subscribed to scheduled event {eventId}.");
        }
    }

    /// <summary>Removes the interest of a user, which must change something.</summary>
    public static void Unsubscribe(FakeDiscord fake, ulong guildId, ulong eventId, ulong userId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.RemoveScheduledEventUser(StateCaller.Fixture, guildId, eventId, userId);
        if (!result.TryGetValue(out var removed))
        {
            throw result.Failure.Kind == StateFailureKind.ScheduledEventFinished
                ? SubscriptionsFrozen(result.Failure)
                : Describe(guildId, result.Failure);
        }

        if (!removed)
        {
            throw new InvalidOperationException($"User {userId} is not subscribed to scheduled event {eventId}.");
        }
    }

    /// <summary>Starts, completes or cancels an event; the status it already has is refused.</summary>
    public static void ChangeStatus(FakeDiscord fake, ulong guildId, ulong eventId, GuildScheduledEventStatus status)
    {
        fake.ThrowIfDisposed();
        var update = new ScheduledEventUpdate { Status = status };
        var result = fake.State.UpdateScheduledEvent(StateCaller.Fixture, guildId, eventId, update);
        if (result.TryGetValue(out _))
        {
            return;
        }

        var failure = result.Failure;
        if (failure.Kind is StateFailureKind.InvalidScheduledEventTransition or StateFailureKind.ScheduledEventFinished)
        {
            var rule = status switch
            {
                GuildScheduledEventStatus.Active => "only a scheduled event can start",
                GuildScheduledEventStatus.Completed => "only an active event can end",
                _ => "only a scheduled event can be canceled",
            };
            throw new InvalidOperationException($"Scheduled event {eventId} is {NameOf(failure)}: {rule}.");
        }

        if (failure.Kind == StateFailureKind.StageCreationFailed)
        {
            throw new InvalidOperationException(
                $"Channel {failure.ResourceId} already has an open stage: close it before starting scheduled event {eventId}."
            );
        }

        throw Describe(guildId, failure);
    }

    /// <summary>Deletes an event, whatever its status.</summary>
    public static void Delete(FakeDiscord fake, ulong guildId, ulong eventId)
    {
        fake.ThrowIfDisposed();
        var result = fake.State.DeleteScheduledEvent(StateCaller.Fixture, guildId, eventId);
        if (!result.TryGetValue(out _))
        {
            throw Describe(guildId, result.Failure);
        }
    }

    private static ulong Create(FakeDiscord fake, ulong guildId, ScheduledEventInput input)
    {
        var result = fake.State.CreateScheduledEvent(StateCaller.Fixture, guildId, input);
        return result.TryGetValue(out var created) ? created.Id : throw Describe(guildId, result.Failure);
    }

    // What the route refuses of the body, refused here before anything is allocated or written.
    private static void CheckArguments(string name, DateTimeOffset start, DateTimeOffset? end, ulong? id, string? description)
    {
        ArgumentNullException.ThrowIfNull(name);
        ValidateLength(name, ScheduledEventValidators.MaxNameLength, nameof(name), "An event name");
        if (description is not null)
        {
            ValidateLength(description, ScheduledEventValidators.MaxDescriptionLength, nameof(description), "An event description");
        }

        if (end <= start)
        {
            throw new ArgumentException("A scheduled event ends after it starts.", nameof(end));
        }

        SeedGuard.ValidateId(id);
    }

    // Counted in code points, as the REST routes do.
    private static void ValidateLength(string value, int maxLength, string parameterName, string what)
    {
        var length = value.EnumerateRunes().Count();
        if (length < 1 || length > maxLength)
        {
            throw new ArgumentOutOfRangeException(parameterName, length, $"{what} is between 1 and {maxLength} characters long.");
        }
    }

    private static InvalidOperationException Describe(ulong guildId, StateFailure failure) =>
        failure.Kind switch
        {
            StateFailureKind.UnknownScheduledEvent => new InvalidOperationException(
                $"Guild {guildId} has no scheduled event {failure.ResourceId}."
            ),
            StateFailureKind.TooManyScheduledEvents => new InvalidOperationException(
                $"Guild {guildId} already has {failure.Limit} scheduled events that are scheduled or active."
            ),
            _ => SeedGuard.Describe(failure),
        };

    private static InvalidOperationException SubscriptionsFrozen(StateFailure failure) =>
        new($"Scheduled event {failure.ResourceId} is {NameOf(failure)}: its subscriptions no longer change.");

    // The status a refusal carries, as the messages write it.
    private static string NameOf(StateFailure failure) =>
        (GuildScheduledEventStatus)failure.Index!.Value switch
        {
            GuildScheduledEventStatus.Scheduled => "scheduled",
            GuildScheduledEventStatus.Active => "active",
            GuildScheduledEventStatus.Completed => "completed",
            _ => "canceled",
        };
}
