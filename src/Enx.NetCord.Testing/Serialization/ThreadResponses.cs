using System.Text.Json.Serialization;

namespace Enx.NetCord.Testing.Serialization;

/// <summary>The Discord <c>ThreadResponse</c>: a thread (types <c>10</c>, <c>11</c>, <c>12</c>), as <c>thread</c> of a message too.</summary>
internal sealed record ThreadResponse
{
    /// <summary>Gets the thread ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the thread type.</summary>
    [JsonPropertyName("type")]
    public required int Type { get; init; }

    /// <summary>Gets the ID of the last message.</summary>
    [JsonPropertyName("last_message_id")]
    public string? LastMessageId { get; init; }

    /// <summary>Gets the channel flags.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets the timestamp of the last pin; omitted when the thread has none, as for a channel.</summary>
    [JsonPropertyName("last_pin_timestamp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastPinTimestamp { get; init; }

    /// <summary>Gets the ID of the guild.</summary>
    [JsonPropertyName("guild_id")]
    public required string GuildId { get; init; }

    /// <summary>Gets the name.</summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>Gets the ID of the channel the thread was created in.</summary>
    [JsonPropertyName("parent_id")]
    public required string ParentId { get; init; }

    /// <summary>Gets the slowmode in seconds.</summary>
    [JsonPropertyName("rate_limit_per_user")]
    public required int RateLimitPerUser { get; init; }

    /// <summary>Gets the ID of the creator of the thread.</summary>
    [JsonPropertyName("owner_id")]
    public required string OwnerId { get; init; }

    /// <summary>Gets the thread metadata.</summary>
    [JsonPropertyName("thread_metadata")]
    public required ThreadMetadataResponse ThreadMetadata { get; init; }

    /// <summary>Gets the number of messages of the thread.</summary>
    [JsonPropertyName("message_count")]
    public required int MessageCount { get; init; }

    /// <summary>Gets the number of members of the thread, 50 at most.</summary>
    [JsonPropertyName("member_count")]
    public required int MemberCount { get; init; }

    /// <summary>Gets the number of messages ever sent in the thread.</summary>
    [JsonPropertyName("total_message_sent")]
    public required int TotalMessageSent { get; init; }

    /// <summary>Gets the bot's membership of the thread; omitted when the bot is not a member.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ThreadMemberResponse? Member { get; init; }

    /// <summary>Gets the tags of a post of a forum or media channel; omitted for any other thread.</summary>
    [JsonPropertyName("applied_tags")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AppliedTags { get; init; }

    /// <summary>Gets the first message of a new post; written by the route that creates it only.</summary>
    [JsonPropertyName("message")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MessageResponse? Message { get; init; }
}

/// <summary>The Discord <c>ThreadMetadataResponse</c>.</summary>
internal sealed class ThreadMetadataResponse
{
    /// <summary>Gets whether the thread is archived.</summary>
    [JsonPropertyName("archived")]
    public required bool Archived { get; init; }

    /// <summary>Gets when the archive status last changed, ISO 8601.</summary>
    [JsonPropertyName("archive_timestamp")]
    public required string ArchiveTimestamp { get; init; }

    /// <summary>Gets the minutes of inactivity before the thread is archived.</summary>
    [JsonPropertyName("auto_archive_duration")]
    public required int AutoArchiveDuration { get; init; }

    /// <summary>Gets whether the thread is locked.</summary>
    [JsonPropertyName("locked")]
    public required bool Locked { get; init; }

    /// <summary>Gets when the thread was created, ISO 8601.</summary>
    [JsonPropertyName("create_timestamp")]
    public required string CreateTimestamp { get; init; }

    /// <summary>Gets whether members may add others; written for a private thread only.</summary>
    [JsonPropertyName("invitable")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Invitable { get; init; }
}

/// <summary>The Discord <c>ThreadsResponse</c>: a list of threads and the bot's memberships of them.</summary>
internal sealed class ThreadsResponse
{
    /// <summary>Gets the threads.</summary>
    [JsonPropertyName("threads")]
    public required List<ThreadResponse> Threads { get; init; }

    /// <summary>Gets the bot's membership of each listed thread it is in.</summary>
    [JsonPropertyName("members")]
    public required List<ThreadMemberResponse> Members { get; init; }

    /// <summary>Gets whether older archived threads are left; <see langword="false"/> for the list of the active ones.</summary>
    [JsonPropertyName("has_more")]
    public required bool HasMore { get; init; }
}

/// <summary>The Discord <c>ThreadMemberResponse</c>.</summary>
internal sealed class ThreadMemberResponse
{
    /// <summary>Gets the ID of the thread.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the ID of the user.</summary>
    [JsonPropertyName("user_id")]
    public required string UserId { get; init; }

    /// <summary>Gets when the user joined the thread, ISO 8601.</summary>
    [JsonPropertyName("join_timestamp")]
    public required string JoinTimestamp { get; init; }

    /// <summary>Gets the thread settings of the user; <c>0</c>.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }

    /// <summary>Gets the membership of the guild; written under <c>with_member=true</c> only.</summary>
    [JsonPropertyName("member")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuildMemberResponse? Member { get; init; }
}
