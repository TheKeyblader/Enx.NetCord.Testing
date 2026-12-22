using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>GatewayResponse</c>, the body of <c>GET /gateway</c>.</summary>
internal sealed class GatewayResponse
{
    /// <summary>Gets the WebSocket URL to connect to.</summary>
    [JsonPropertyName("url")]
    public required string Url { get; init; }
}

/// <summary>The Discord <c>GatewayBotResponse</c>, the body of <c>GET /gateway/bot</c>.</summary>
internal sealed class GatewayBotResponse
{
    /// <summary>Gets the WebSocket URL to connect to.</summary>
    [JsonPropertyName("url")]
    public required string Url { get; init; }

    /// <summary>Gets the recommended number of shards.</summary>
    [JsonPropertyName("shards")]
    public required int Shards { get; init; }

    /// <summary>Gets the limit on session starts.</summary>
    [JsonPropertyName("session_start_limit")]
    public required GatewayBotSessionStartLimitResponse SessionStartLimit { get; init; }
}

/// <summary>The Discord <c>GatewayBotSessionStartLimitResponse</c> (<c>gateway.mdx</c>, « Session Start Limit Object »).</summary>
internal sealed class GatewayBotSessionStartLimitResponse
{
    /// <summary>Gets the number of session starts allowed.</summary>
    [JsonPropertyName("total")]
    public required int Total { get; init; }

    /// <summary>Gets the number of session starts left.</summary>
    [JsonPropertyName("remaining")]
    public required int Remaining { get; init; }

    /// <summary>Gets the time after which the limit resets, in milliseconds.</summary>
    [JsonPropertyName("reset_after")]
    public required int ResetAfter { get; init; }

    /// <summary>Gets the number of IDENTIFY requests allowed per five seconds.</summary>
    [JsonPropertyName("max_concurrency")]
    public required int MaxConcurrency { get; init; }
}
