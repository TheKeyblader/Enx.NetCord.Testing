using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>MyGuildResponse</c>: a partial guild of <c>GET /users/@me/guilds</c>.</summary>
internal sealed class MyGuildResponse
{
    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the icon hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; init; }

    /// <summary>Gets the banner hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets whether the current user owns the guild.</summary>
    [JsonPropertyName("owner")]
    public required bool Owner { get; init; }

    /// <summary>Gets the permissions of the current user in the guild, a bit set written as a string.</summary>
    [JsonPropertyName("permissions")]
    public required string Permissions { get; init; }

    /// <summary>Gets the guild features; always empty.</summary>
    [JsonPropertyName("features")]
    public required List<string> Features { get; init; }

    /// <summary>Gets the approximate member count; absent unless <c>with_counts</c> was requested.</summary>
    [JsonPropertyName("approximate_member_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ApproximateMemberCount { get; init; }

    /// <summary>Gets the approximate presence count; absent unless <c>with_counts</c> was requested.</summary>
    [JsonPropertyName("approximate_presence_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ApproximatePresenceCount { get; init; }
}
