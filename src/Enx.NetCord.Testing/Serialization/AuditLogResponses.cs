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
internal class AuditLogEntryResponse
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
}
