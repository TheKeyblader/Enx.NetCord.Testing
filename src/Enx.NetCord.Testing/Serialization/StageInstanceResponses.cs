using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>StageInstanceResponse</c>. Every property the spec requires is written, as <c>null</c> when it has no value.</summary>
internal sealed class StageInstanceResponse
{
    /// <summary>Gets the stage instance ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the stage channel ID, a snowflake string.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the topic.</summary>
    [JsonPropertyName("topic")]
    public required string Topic { get; init; }

    /// <summary>Gets the privacy level (1 public, deprecated; 2 guild only).</summary>
    [JsonPropertyName("privacy_level")]
    public required int PrivacyLevel { get; init; }

    /// <summary>Gets whether Stage Discovery is disabled (deprecated), always <see langword="false"/>.</summary>
    [JsonPropertyName("discoverable_disabled")]
    public required bool DiscoverableDisabled { get; init; }

    /// <summary>Gets the ID of the scheduled event of the stage, or <see langword="null"/>.</summary>
    [JsonPropertyName("guild_scheduled_event_id")]
    public string? GuildScheduledEventId { get; init; }
}
