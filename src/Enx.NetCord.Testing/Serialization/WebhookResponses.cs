using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// A webhook: an incoming one (the spec's <c>GuildIncomingWebhookResponse</c>) or a follower of an announcement channel
/// (<c>ChannelFollowerWebhookResponse</c>), which has no <c>token</c>, a <c>null</c> <c>application_id</c> and its source.
/// </summary>
internal sealed class WebhookResponse
{
    /// <summary>Gets the webhook ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the webhook type, <c>1</c> (incoming) or <c>2</c> (channel follower).</summary>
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

    /// <summary>Gets the secret token of an incoming webhook; omitted for a follower and in the audit log, which shows no secret.</summary>
    [JsonPropertyName("token")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public required string? Token { get; init; }

    /// <summary>Gets the application that owns the webhook, <c>null</c> for a follower.</summary>
    [JsonPropertyName("application_id")]
    public required string? ApplicationId { get; init; }

    /// <summary>Gets the guild of the followed channel; only for a follower whose creator still has access to it.</summary>
    [JsonPropertyName("source_guild")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WebhookSourceGuildResponse? SourceGuild { get; init; }

    /// <summary>Gets the followed channel; present with <see cref="SourceGuild"/>.</summary>
    [JsonPropertyName("source_channel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WebhookSourceChannelResponse? SourceChannel { get; init; }
}

/// <summary>The partial guild of a followed channel (<c>WebhookSourceGuildResponse</c>).</summary>
internal sealed class WebhookSourceGuildResponse
{
    /// <summary>Gets the guild ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the icon hash.</summary>
    [JsonPropertyName("icon")]
    public required string? Icon { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }
}

/// <summary>The partial followed channel (<c>WebhookSourceChannelResponse</c>).</summary>
internal sealed class WebhookSourceChannelResponse
{
    /// <summary>Gets the channel ID.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }
}

/// <summary>The answer of <c>POST /channels/{channel_id}/followers</c> (<c>ChannelFollowerResponse</c>).</summary>
internal sealed class FollowedChannelResponse
{
    /// <summary>Gets the followed (source) channel ID.</summary>
    [JsonPropertyName("channel_id")]
    public required string ChannelId { get; init; }

    /// <summary>Gets the ID of the webhook created in the target channel.</summary>
    [JsonPropertyName("webhook_id")]
    public required string WebhookId { get; init; }
}
