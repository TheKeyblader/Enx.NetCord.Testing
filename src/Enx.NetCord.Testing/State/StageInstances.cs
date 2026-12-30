using NetCord;

namespace Enx.NetCord.Testing.State;

// The stage instances of M4-REST-07B (ADR 0022): the entity, its detached value, the facts and the input. The operations are in
// FakeDiscordState.StageInstances.cs.

/// <summary>
/// The live stage of a stage channel (ADR 0022, § 4): at most one per channel. It leaves the state when it is closed, when its scheduled
/// event is completed or deleted, or when its channel is removed; an empty channel never closes it.
/// </summary>
/// <param name="id">The stage instance ID.</param>
/// <param name="guildId">The guild.</param>
/// <param name="channelId">The stage channel.</param>
internal sealed class StageInstanceEntity(ulong id, ulong guildId, ulong channelId)
{
    internal ulong Id { get; } = id;
    internal ulong GuildId { get; } = guildId;
    internal ulong ChannelId { get; } = channelId;
    internal required string Topic { get; set; }
    internal required StageInstancePrivacyLevel PrivacyLevel { get; set; }

    // The active stage event this stage goes with: closing one ends the other.
    internal ulong? ScheduledEventId { get; init; }
}

/// <summary>A detached stage instance.</summary>
/// <param name="Id">The stage instance ID.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelId">The stage channel.</param>
/// <param name="Topic">The topic.</param>
/// <param name="PrivacyLevel">The privacy level.</param>
/// <param name="ScheduledEventId">The scheduled event of the stage, or <see langword="null"/>.</param>
internal sealed record StageInstanceSnapshot(
    ulong Id,
    ulong GuildId,
    ulong ChannelId,
    string Topic,
    StageInstancePrivacyLevel PrivacyLevel,
    ulong? ScheduledEventId
);

/// <summary>A stage was opened (the Gateway will turn it into <c>STAGE_INSTANCE_CREATE</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Stage">The stage instance.</param>
internal sealed record StageInstanceCreated(long Number, ulong GuildId, StageInstanceSnapshot Stage) : StateChange(Number);

/// <summary>
/// A stage instance was modified (<c>STAGE_INSTANCE_UPDATE</c>, M4-REST-07D). Every accepted modification publishes one, even without a
/// change.
/// </summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Stage">The stage instance after the change.</param>
internal sealed record StageInstanceUpdated(long Number, ulong GuildId, StageInstanceSnapshot Stage) : StateChange(Number);

/// <summary>A stage was closed, alone, with its scheduled event or with its channel (<c>STAGE_INSTANCE_DELETE</c>, M4-REST-07D).</summary>
/// <param name="Number">The change number.</param>
/// <param name="GuildId">The guild.</param>
/// <param name="Stage">The stage instance as it was.</param>
internal sealed record StageInstanceDeleted(long Number, ulong GuildId, StageInstanceSnapshot Stage) : StateChange(Number);

/// <summary>A request to open a stage.</summary>
/// <param name="ChannelId">The stage channel.</param>
/// <param name="Topic">The topic.</param>
internal sealed record StageInstanceInput(ulong ChannelId, string Topic)
{
    /// <summary>Gets the privacy level.</summary>
    internal StageInstancePrivacyLevel PrivacyLevel { get; init; } = StageInstancePrivacyLevel.GuildOnly;

    /// <summary>Gets the scheduled event the stage starts, or <see langword="null"/> for none.</summary>
    internal ulong? ScheduledEventId { get; init; }

    /// <summary>Gets an explicit ID; seed only.</summary>
    internal ulong? Id { get; init; }
}
