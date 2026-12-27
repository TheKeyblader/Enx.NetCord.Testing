using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>ListApplicationEmojisResponse</c>: the emojis of the application under <c>items</c>.</summary>
internal sealed class ApplicationEmojiListResponse
{
    /// <summary>Gets the emojis, by creation order.</summary>
    [JsonPropertyName("items")]
    public required List<EmojiResponse> Items { get; init; }
}

/// <summary>
/// The Discord <c>EmojiResponse</c>: an emoji of a guild (or of the application). <c>user</c> is written by the emoji routes only, never in the
/// emojis a guild object carries (hypothesis, UR-081); there is no image field, the ID is the CDN key.
/// </summary>
internal sealed class EmojiResponse
{
    /// <summary>Gets the emoji ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the IDs of the roles allowed to use the emoji.</summary>
    [JsonPropertyName("roles")]
    public required List<string> Roles { get; init; }

    /// <summary>Gets whether the name must be written between colons; always <see langword="true"/>.</summary>
    [JsonPropertyName("require_colons")]
    public required bool RequireColons { get; init; }

    /// <summary>Gets whether an integration manages the emoji; always <see langword="false"/>.</summary>
    [JsonPropertyName("managed")]
    public required bool Managed { get; init; }

    /// <summary>Gets whether the emoji is animated.</summary>
    [JsonPropertyName("animated")]
    public required bool Animated { get; init; }

    /// <summary>Gets whether the emoji can be used.</summary>
    [JsonPropertyName("available")]
    public required bool Available { get; init; }

    /// <summary>Gets the user who uploaded the emoji; absent from the emojis of a guild object.</summary>
    [JsonPropertyName("user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? User { get; init; }
}
