using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>
/// The Discord <c>GuildMemberResponse</c> (also what <c>PrivateGuildMemberResponse</c> adds nothing required to: its optional
/// <c>permissions</c>, <c>avatar_decoration_data</c> and <c>collectibles</c> are not modeled and stay absent).
/// </summary>
internal sealed class GuildMemberResponse
{
    /// <summary>Gets the user the membership represents.</summary>
    [JsonPropertyName("user")]
    public required UserResponse User { get; init; }

    /// <summary>Gets the guild nickname, or <see langword="null"/> for none.</summary>
    [JsonPropertyName("nick")]
    public string? Nick { get; init; }

    /// <summary>Gets the guild avatar hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("avatar")]
    public string? Avatar { get; init; }

    /// <summary>Gets the guild banner hash, or <see langword="null"/>.</summary>
    [JsonPropertyName("banner")]
    public string? Banner { get; init; }

    /// <summary>Gets the role IDs, snowflake strings; <c>@everyone</c> is never listed.</summary>
    [JsonPropertyName("roles")]
    public required List<string> Roles { get; init; }

    /// <summary>Gets when the user joined, ISO 8601.</summary>
    [JsonPropertyName("joined_at")]
    public required string JoinedAt { get; init; }

    /// <summary>Gets when the user started boosting the guild; always <see langword="null"/> (boosts are not modeled).</summary>
    [JsonPropertyName("premium_since")]
    public string? PremiumSince { get; init; }

    /// <summary>Gets whether the user is deafened in voice channels.</summary>
    [JsonPropertyName("deaf")]
    public required bool Deaf { get; init; }

    /// <summary>Gets whether the user is muted in voice channels.</summary>
    [JsonPropertyName("mute")]
    public required bool Mute { get; init; }

    /// <summary>Gets the guild member flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets whether the user has not passed the membership screening; always <see langword="false"/> (screening is not modeled).</summary>
    [JsonPropertyName("pending")]
    public required bool Pending { get; init; }

    /// <summary>Gets when the timeout ends, ISO 8601, or <see langword="null"/>.</summary>
    [JsonPropertyName("communication_disabled_until")]
    public string? CommunicationDisabledUntil { get; init; }
}

/// <summary>
/// The body answered by <c>POST /guilds/{guild_id}/members-search</c>, a route Discord does not document: NetCord reads only
/// <c>members</c>; the other properties are what Discord's own client is reported to receive (hypothesis, see the parity row).
/// </summary>
internal sealed class GuildMembersSearchResponse
{
    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the page, by descending <c>(joined_at, user_id)</c>.</summary>
    [JsonPropertyName("members")]
    public required List<GuildMemberSearchEntryResponse> Members { get; init; }

    /// <summary>Gets the number of members in the page.</summary>
    [JsonPropertyName("page_result_count")]
    public required int PageResultCount { get; init; }

    /// <summary>Gets the number of members that match the search, whatever the page.</summary>
    [JsonPropertyName("total_result_count")]
    public required int TotalResultCount { get; init; }
}

/// <summary>One result of a member search: the member and how they joined (not modeled: always unspecified).</summary>
internal sealed class GuildMemberSearchEntryResponse
{
    /// <summary>Gets the member.</summary>
    [JsonPropertyName("member")]
    public required GuildMemberResponse Member { get; init; }

    /// <summary>Gets the code of the invite the member joined with; always <see langword="null"/> (joins are not traced).</summary>
    [JsonPropertyName("source_invite_code")]
    public string? SourceInviteCode { get; init; }

    /// <summary>Gets how the member joined; always <c>0</c> (unspecified, not a NetCord <c>GuildUserJoinSourceType</c> value; UR-028).</summary>
    [JsonPropertyName("join_source_type")]
    public required int JoinSourceType { get; init; }

    /// <summary>Gets the ID of the member who invited them; always <see langword="null"/>.</summary>
    [JsonPropertyName("inviter_id")]
    public string? InviterId { get; init; }
}
