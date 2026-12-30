using System.Text.Json.Serialization;
using Enx.NetCord.Testing.Serialization;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>The <c>d</c> of a Hello (opcode 10).</summary>
internal sealed class HelloPayload
{
    /// <summary>Gets the interval, in milliseconds, the client should heartbeat with.</summary>
    [JsonPropertyName("heartbeat_interval")]
    public required long HeartbeatInterval { get; init; }
}

/// <summary>An unavailable guild of <c>READY.guilds</c> (<c>guild.mdx</c>, « Unavailable Guild Object »).</summary>
internal sealed class UnavailableGuildPayload
{
    /// <summary>Gets the guild ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets whether the guild is unavailable; always <see langword="true"/> in <c>READY</c>.</summary>
    [JsonPropertyName("unavailable")]
    public required bool Unavailable { get; init; }
}

/// <summary>The partial application of <c>READY</c>: <c>id</c> and <c>flags</c>.</summary>
internal sealed class ReadyApplicationPayload
{
    /// <summary>Gets the application ID, a snowflake string.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the application flags; the fake models none, so zero.</summary>
    [JsonPropertyName("flags")]
    public required int Flags { get; init; }
}

/// <summary>The <c>d</c> of the <c>READY</c> dispatch (<c>gateway-events.mdx</c>, « Ready Event Fields »).</summary>
internal sealed class ReadyPayload
{
    /// <summary>Gets the API version the client asked for, 9 or 10.</summary>
    [JsonPropertyName("v")]
    public required int Version { get; init; }

    /// <summary>Gets the bot user.</summary>
    [JsonPropertyName("user")]
    public required CurrentUserResponse User { get; init; }

    /// <summary>Gets the guilds of the bot on this shard, as unavailable guilds.</summary>
    [JsonPropertyName("guilds")]
    public required List<UnavailableGuildPayload> Guilds { get; init; }

    /// <summary>Gets the session ID.</summary>
    [JsonPropertyName("session_id")]
    public required string SessionId { get; init; }

    /// <summary>Gets the URL to resume with: the sentinel host.</summary>
    [JsonPropertyName("resume_gateway_url")]
    public required string ResumeGatewayUrl { get; init; }

    /// <summary>Gets the shard sent when identifying, as <c>[shard_id, num_shards]</c>; omitted when none was sent.</summary>
    [JsonPropertyName("shard")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int[]? Shard { get; init; }

    /// <summary>Gets the partial application.</summary>
    [JsonPropertyName("application")]
    public required ReadyApplicationPayload Application { get; init; }
}

/// <summary>
/// Generated metadata for the <c>d</c> payloads the Gateway writes (ADR 0006). It lives in <c>Gateway/</c> rather than in
/// <c>FakeDiscordJsonContext</c> to keep the Gateway's wire shapes in its own folder; the envelope is written by
/// <see cref="GatewayFrames"/>.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(HelloPayload))]
[JsonSerializable(typeof(ReadyPayload))]
[JsonSerializable(typeof(Dispatch.MessageDeletePayload))]
[JsonSerializable(typeof(Dispatch.MessageDeleteBulkPayload))]
[JsonSerializable(typeof(Dispatch.MessageReactionAddPayload))]
[JsonSerializable(typeof(Dispatch.MessageReactionRemovePayload))]
[JsonSerializable(typeof(Dispatch.MessageReactionRemoveAllPayload))]
[JsonSerializable(typeof(Dispatch.MessageReactionRemoveEmojiPayload))]
[JsonSerializable(typeof(Dispatch.PollVotePayload))]
[JsonSerializable(typeof(Dispatch.ChannelPinsUpdatePayload))]
[JsonSerializable(typeof(Dispatch.TypingStartPayload))]
[JsonSerializable(typeof(Dispatch.GuildDeletePayload))]
[JsonSerializable(typeof(Dispatch.GuildUserEventPayload))]
[JsonSerializable(typeof(Dispatch.GuildRoleEventPayload))]
[JsonSerializable(typeof(Dispatch.GuildRoleDeletePayload))]
[JsonSerializable(typeof(Dispatch.GuildEmojisUpdatePayload))]
[JsonSerializable(typeof(Dispatch.GuildStickersUpdatePayload))]
[JsonSerializable(typeof(Dispatch.InviteCreatePayload))]
[JsonSerializable(typeof(Dispatch.InviteDeletePayload))]
[JsonSerializable(typeof(Dispatch.WebhooksUpdatePayload))]
[JsonSerializable(typeof(Dispatch.VoiceStatePayload))]
[JsonSerializable(typeof(Dispatch.GuildMembersChunkPayload))]
[JsonSerializable(typeof(Dispatch.PresencePayload))]
[JsonSerializable(typeof(Dispatch.ThreadDeletePayload))]
[JsonSerializable(typeof(Dispatch.ScheduledEventUserPayload))]
[JsonSerializable(typeof(Dispatch.AutoModerationActionExecutionPayload))]
internal sealed partial class GatewayJsonContext : JsonSerializerContext;
