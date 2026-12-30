using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>An incoming webhook (the spec's <c>GuildIncomingWebhookResponse</c>). Channel follower webhooks are not modeled.</summary>
internal sealed class IncomingWebhookResponse
{
    /// <summary>Gets the webhook ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the webhook type, <c>1</c> (incoming).</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the user who created the webhook; omitted on the routes of the webhook token.</summary>
    [JsonPropertyName("user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? User { get; init; }

    /// <summary>Gets the default name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the default avatar hash.</summary>
    [JsonPropertyName("avatar")]
    public required string? Avatar { get; init; }

    /// <summary>Gets the secret token; omitted in the audit log, which shows no secret.</summary>
    [JsonPropertyName("token")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public required string? Token { get; init; }

    /// <summary>Gets the application that owns the webhook.</summary>
    [JsonPropertyName("application_id")]
    public required string? ApplicationId { get; init; }
}
