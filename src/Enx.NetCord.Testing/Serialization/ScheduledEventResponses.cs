using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord <c>ScheduledEventResponse</c> (the external, stage and voice variants of the spec have the same properties). Every property
/// the spec requires is written, as <c>null</c> when it has no value; <c>creator</c> is always written and <c>user_count</c> only when the
/// request asks for it.
/// </summary>
internal sealed class ScheduledEventResponse
{
    /// <summary>Gets the event ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the stage or voice channel ID, or <see langword="null"/> for an external event.</summary>
    [JsonPropertyName("channel_id")]
    public string? ChannelId { get; init; }

    /// <summary>Gets the ID of the user who created the event.</summary>
    [JsonPropertyName("creator_id")]
    public required string CreatorId { get; init; }

    /// <summary>Gets the user who created the event.</summary>
    [JsonPropertyName("creator")]
    public required UserResponse Creator { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the description, or <see langword="null"/>.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Gets the scheduled start, ISO 8601.</summary>
    [JsonPropertyName("scheduled_start_time")]
    public required string ScheduledStartTime { get; init; }

    /// <summary>Gets the scheduled end, ISO 8601, or <see langword="null"/>.</summary>
    [JsonPropertyName("scheduled_end_time")]
    public string? ScheduledEndTime { get; init; }

    /// <summary>Gets the privacy level, always 2 (guild only).</summary>
    [JsonPropertyName("privacy_level")]
    public required int PrivacyLevel { get; init; }

    /// <summary>Gets the status (1 to 4).</summary>
    [JsonPropertyName("status")]
    public required int Status { get; init; }

    /// <summary>Gets where the event happens (1 stage, 2 voice, 3 external).</summary>
    [JsonPropertyName("entity_type")]
    public required int EntityType { get; init; }

    /// <summary>Gets the stage instance ID of an active stage event, a snowflake string, or <see langword="null"/>.</summary>
    [JsonPropertyName("entity_id")]
    public string? EntityId { get; init; }

    /// <summary>Gets the metadata of an external event, or <see langword="null"/> for the others.</summary>
    [JsonPropertyName("entity_metadata")]
    public ScheduledEventMetadataResponse? EntityMetadata { get; init; }

    /// <summary>Gets the cover image hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("image")]
    public string? Image { get; init; }

    /// <summary>Gets the recurrence rule, always <see langword="null"/>: the fake models none.</summary>
    [JsonPropertyName("recurrence_rule")]
    public string? RecurrenceRule { get; init; }

    /// <summary>Gets the exceptions of the recurrence, always empty.</summary>
    [JsonPropertyName("guild_scheduled_event_exceptions")]
    public required List<string> Exceptions { get; init; }

    /// <summary>Gets the number of interested users, written only when asked for.</summary>
    [JsonPropertyName("user_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? UserCount { get; init; }
}

/// <summary>The <c>entity_metadata</c> of an external scheduled event.</summary>
internal sealed class ScheduledEventMetadataResponse
{
    /// <summary>Gets the place of the event.</summary>
    [JsonPropertyName("location")]
    public required string Location { get; init; }
}

/// <summary>The Discord <c>ScheduledEventUserResponse</c>: a user interested in an event.</summary>
internal sealed class ScheduledEventUserResponse
{
    /// <summary>Gets the event ID.</summary>
    [JsonPropertyName("guild_scheduled_event_id")]
    public required string EventId { get; init; }

    /// <summary>Gets the user ID.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the user.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>Gets the membership of the user, written with <c>with_member=true</c> for one who is still a member.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuildMemberResponse? Member { get; init; }

    /// <summary>Gets the answer, always 1 (interested).</summary>
    [JsonPropertyName("response")]
    public required int Response { get; init; }
}
