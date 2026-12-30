using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord auto moderation rule (the five variants of the spec have the same properties, told apart by <c>trigger_type</c>). Every
/// property the spec requires is written.
/// </summary>
internal sealed class AutoModerationRuleResponse
{
    /// <summary>Gets the rule ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the ID of the user who created the rule.</summary>
    [JsonPropertyName("creator_id")]
    public required string CreatorId { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the event type (1 message send, 2 member update).</summary>
    [JsonPropertyName("event_type")]
    public required int EventType { get; init; }

    /// <summary>Gets the trigger type.</summary>
    [JsonPropertyName("trigger_type")]
    public required int TriggerType { get; init; }

    /// <summary>Gets the keys of the trigger type; an empty object for a type that has none.</summary>
    [JsonPropertyName("trigger_metadata")]
    public required AutoModerationTriggerMetadataResponse TriggerMetadata { get; init; }

    /// <summary>Gets the actions, in the order they were sent.</summary>
    [JsonPropertyName("actions")]
    public required List<AutoModerationActionResponse> Actions { get; init; }

    /// <summary>Gets whether the rule is enabled.</summary>
    [JsonPropertyName("enabled")]
    public required bool Enabled { get; init; }

    /// <summary>Gets the exempt roles.</summary>
    [JsonPropertyName("exempt_roles")]
    public required List<string> ExemptRoles { get; init; }

    /// <summary>Gets the exempt channels.</summary>
    [JsonPropertyName("exempt_channels")]
    public required List<string> ExemptChannels { get; init; }
}

/// <summary>The trigger metadata of a rule: a key is written exactly when the trigger type of the rule has it.</summary>
internal sealed class AutoModerationTriggerMetadataResponse
{
    /// <summary>Gets the words of a keyword or member profile rule.</summary>
    [JsonPropertyName("keyword_filter")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? KeywordFilter { get; init; }

    /// <summary>Gets the patterns of a keyword or member profile rule.</summary>
    [JsonPropertyName("regex_patterns")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RegexPatterns { get; init; }

    /// <summary>Gets the word lists of a keyword preset rule.</summary>
    [JsonPropertyName("presets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<int>? Presets { get; init; }

    /// <summary>Gets the words that do not trigger the rule.</summary>
    [JsonPropertyName("allow_list")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AllowList { get; init; }

    /// <summary>Gets the limit of a mention spam rule.</summary>
    [JsonPropertyName("mention_total_limit")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MentionTotalLimit { get; init; }

    /// <summary>Gets whether a mention spam rule detects mention raids.</summary>
    [JsonPropertyName("mention_raid_protection_enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? MentionRaidProtectionEnabled { get; init; }
}

/// <summary>An action of a rule.</summary>
internal sealed class AutoModerationActionResponse
{
    /// <summary>Gets the action type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the values of the action; an empty object without any.</summary>
    [JsonPropertyName("metadata")]
    public required AutoModerationActionMetadataResponse Metadata { get; init; }
}

/// <summary>The values of an action: only those of its type are written.</summary>
internal sealed class AutoModerationActionMetadataResponse
{
    /// <summary>Gets the alert channel.</summary>
    [JsonPropertyName("channel_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelId { get; init; }

    /// <summary>Gets the duration of a timeout.</summary>
    [JsonPropertyName("duration_seconds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DurationSeconds { get; init; }

    /// <summary>Gets the explanation shown to a blocked member.</summary>
    [JsonPropertyName("custom_message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomMessage { get; init; }
}
