using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord <c>GuildInviteResponse</c>: an invite to a guild channel. The metadata (<c>uses</c>, <c>max_uses</c>, <c>max_age</c>,
/// <c>temporary</c>, <c>created_at</c>) and the approximate counts are optional in the spec and written only where Discord writes them.
/// </summary>
internal sealed class GuildInviteResponse
{
    /// <summary>Gets the invite type; <c>0</c> for a guild invite.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the invite code.</summary>
    [JsonPropertyName("code")]
    public required string Code { get; init; }

    /// <summary>Gets the user who created the invite.</summary>
    [JsonPropertyName("inviter")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? Inviter { get; init; }

    /// <summary>Gets the lifetime in seconds (metadata).</summary>
    [JsonPropertyName("max_age")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxAge { get; init; }

    /// <summary>Gets when the invite was created (metadata).</summary>
    [JsonPropertyName("created_at")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CreatedAt { get; init; }

    /// <summary>Gets when the invite expires, or <see langword="null"/> (a required property of the spec, written as <c>null</c>).</summary>
    [JsonPropertyName("expires_at")]
    public string? ExpiresAt { get; init; }

    /// <summary>Gets the guild invite flags.</summary>
    [JsonPropertyName("flags")]
    public int Flags { get; init; }

    /// <summary>Gets the partial guild the invite is for.</summary>
    [JsonPropertyName("guild")]
    public required InviteGuildResponse Guild { get; init; }

    /// <summary>Gets the ID of the guild, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the partial channel the invite is for.</summary>
    [JsonPropertyName("channel")]
    public required InviteChannelResponse Channel { get; init; }

    /// <summary>Gets the type of target (1 stream, 2 embedded application).</summary>
    [JsonPropertyName("target_type")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TargetType { get; init; }

    /// <summary>Gets the user whose stream the invite shows.</summary>
    [JsonPropertyName("target_user")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UserResponse? TargetUser { get; init; }

    /// <summary>Gets how many times the invite was used (metadata).</summary>
    [JsonPropertyName("uses")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Uses { get; init; }

    /// <summary>Gets the most uses of the invite, 0 for unlimited (metadata).</summary>
    [JsonPropertyName("max_uses")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxUses { get; init; }

    /// <summary>Gets whether the invite grants temporary membership (metadata).</summary>
    [JsonPropertyName("temporary")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Temporary { get; init; }

    /// <summary>Gets the approximate member count, present with <c>with_counts</c>.</summary>
    [JsonPropertyName("approximate_member_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ApproximateMemberCount { get; init; }

    /// <summary>Gets the approximate presence count, present with <c>with_counts</c>.</summary>
    [JsonPropertyName("approximate_presence_count")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ApproximatePresenceCount { get; init; }

    /// <summary>Gets the roles given to who accepts the invite, absent when it gives none.</summary>
    [JsonPropertyName("roles")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<InviteGuildRoleResponse>? Roles { get; init; }
}

/// <summary>
/// The Discord <c>InviteGuildRoleResponse</c>: the partial role of an invite, with the properties <c>invite.mdx</c> lists. The spec's optional
/// <c>permissions</c> is not one of them.
/// </summary>
internal sealed class InviteGuildRoleResponse
{
    /// <summary>Gets the role ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the position.</summary>
    [JsonPropertyName("position")]
    public required int Position { get; init; }

    /// <summary>Gets the integer color; <c>0</c> for none.</summary>
    [JsonPropertyName("color")]
    public required int Color { get; init; }

    /// <summary>Gets the color set.</summary>
    [JsonPropertyName("colors")]
    public required GuildRoleColorsResponse Colors { get; init; }

    /// <summary>Gets the icon hash, written as <c>null</c> for none.</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; init; }

    /// <summary>Gets the Unicode emoji of the role, written as <c>null</c> for none.</summary>
    [JsonPropertyName("unicode_emoji")]
    public string? UnicodeEmoji { get; init; }
}

/// <summary>The Discord <c>InviteGuildResponse</c>: the partial guild of an invite. Every property is required by the spec; the nullable ones are written as <c>null</c>.</summary>
internal sealed class InviteGuildResponse
{
    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the guild name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the invite splash hash.</summary>
    [JsonPropertyName("splash")]
    public string? Splash { get; init; }

    /// <summary>Gets the banner hash.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets the description.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>Gets the icon hash.</summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; init; }

    /// <summary>Gets the features of the guild.</summary>
    [JsonPropertyName("features")]
    public required List<string> Features { get; init; }

    /// <summary>Gets the verification level.</summary>
    [JsonPropertyName("verification_level")]
    public int? VerificationLevel { get; init; }

    /// <summary>Gets the vanity URL code; the fake models none.</summary>
    [JsonPropertyName("vanity_url_code")]
    public string? VanityUrlCode { get; init; }

    /// <summary>Gets the NSFW level.</summary>
    [JsonPropertyName("nsfw_level")]
    public int? NsfwLevel { get; init; }

    /// <summary>Gets whether the guild is NSFW.</summary>
    [JsonPropertyName("nsfw")]
    public bool? Nsfw { get; init; }

    /// <summary>Gets the number of boosts.</summary>
    [JsonPropertyName("premium_subscription_count")]
    public int PremiumSubscriptionCount { get; init; }
}

/// <summary>The Discord <c>InviteChannelResponse</c>: the partial channel of an invite.</summary>
internal sealed class InviteChannelResponse
{
    /// <summary>Gets the channel ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the channel type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the channel name, written as <c>null</c> when it has none.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; init; }

    /// <summary>Gets whether the channel is NSFW.</summary>
    [JsonPropertyName("nsfw")]
    public bool Nsfw { get; init; }
}
