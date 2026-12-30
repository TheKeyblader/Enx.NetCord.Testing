using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>GuildAuditLogResponse</c>: every list is a required property of the spec, empty included.</summary>
internal sealed class GuildAuditLogResponse
{
    [JsonPropertyName("audit_log_entries")]
    public required IReadOnlyList<AuditLogEntryResponse> Entries { get; init; }

    [JsonPropertyName("users")]
    public required IReadOnlyList<UserResponse> Users { get; init; }

    /// <summary>Gets the integrations: always empty, the fake has none.</summary>
    [JsonPropertyName("integrations")]
    public IReadOnlyList<JsonElement> Integrations { get; init; } = [];

    [JsonPropertyName("webhooks")]
    public IReadOnlyList<IncomingWebhookResponse> Webhooks { get; init; } = [];

    [JsonPropertyName("guild_scheduled_events")]
    public IReadOnlyList<ScheduledEventResponse> ScheduledEvents { get; init; } = [];

    [JsonPropertyName("threads")]
    public IReadOnlyList<ThreadResponse> Threads { get; init; } = [];

    /// <summary>Gets the application commands: always empty, the fake has no command permission entry.</summary>
    [JsonPropertyName("application_commands")]
    public IReadOnlyList<ApplicationCommandResponse> ApplicationCommands { get; init; } = [];

    [JsonPropertyName("auto_moderation_rules")]
    public IReadOnlyList<AutoModerationRuleResponse> AutoModerationRules { get; init; } = [];
}

/// <summary>The Discord <c>AuditLogEntryResponse</c>. The Gateway event is this object plus <c>guild_id</c>.</summary>
internal sealed class AuditLogEntryResponse
{
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    [JsonPropertyName("action_type")]
    public required int ActionType { get; init; }

    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets the target, or <see langword="null"/> (a required property of the spec, written as <c>null</c>).</summary>
    [JsonPropertyName("target_id")]
    public string? TargetId { get; init; }

    [JsonPropertyName("reason")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Reason { get; init; }

    /// <summary>Gets the changes, omitted when the action has none.</summary>
    [JsonPropertyName("changes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AuditLogChangeResponse>? Changes { get; init; }

    /// <summary>Gets the additional information, omitted when the action has none.</summary>
    [JsonPropertyName("options")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AuditLogOptionsResponse? Options { get; init; }
}

/// <summary>The Discord <c>AuditLogObjectChangeResponse</c>. A side is omitted when the field has no value on it.</summary>
internal sealed class AuditLogChangeResponse
{
    [JsonPropertyName("key")]
    public required string Key { get; init; }

    [JsonPropertyName("old_value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? OldValue { get; init; }

    [JsonPropertyName("new_value")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? NewValue { get; init; }
}

/// <summary>The <c>options</c> of an audit log entry: every value is a string, numbers included (spec).</summary>
internal sealed class AuditLogOptionsResponse
{
    [JsonPropertyName("channel_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelId { get; init; }

    [JsonPropertyName("count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Count { get; init; }

    [JsonPropertyName("message_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MessageId { get; init; }

    [JsonPropertyName("id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Id { get; init; }

    [JsonPropertyName("type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Type { get; init; }

    [JsonPropertyName("role_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RoleName { get; init; }
}
