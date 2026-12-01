using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>GuildBanResponse</c>: a ban and the user it concerns.</summary>
internal sealed class GuildBanResponse
{
    /// <summary>Gets the banned user.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>Gets the reason of the ban, or <see langword="null"/> (a required property of the spec, written as <c>null</c>).</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }
}

/// <summary>The Discord <c>BulkBanUsersResponse</c>.</summary>
internal sealed class BulkBanUsersResponse
{
    /// <summary>Gets the IDs of the users who were banned, snowflake strings.</summary>
    [JsonPropertyName("banned_users")]
    public required List<string> BannedUsers { get; init; }

    /// <summary>Gets the IDs of the users who could not be banned or already were, snowflake strings.</summary>
    [JsonPropertyName("failed_users")]
    public required List<string> FailedUsers { get; init; }
}
