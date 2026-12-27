using System.Globalization;

namespace Enx.NetCord.Testing.State;

/// <summary>The voice state of one member: present exactly while the member is in a voice or stage channel of the guild.</summary>
internal sealed class VoiceStateEntity(ulong guildId, ulong userId, ulong channelId, string sessionId)
{
    internal ulong GuildId { get; } = guildId;
    internal ulong UserId { get; } = userId;
    internal ulong ChannelId { get; set; } = channelId;
    internal string SessionId { get; set; } = sessionId;
    internal bool SelfMute { get; set; }
    internal bool SelfDeaf { get; set; }
    internal bool Suppress { get; set; }

    /// <summary>
    /// The session ID of a voice state the seed creates: no client holds one for this user. It has 32 characters like a session of the
    /// Gateway (a counter written in hexadecimal), is stable per user and is never one of them, so no closing session ends the state.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <returns>Sixteen <c>f</c> followed by the user ID in sixteen hexadecimal digits.</returns>
    internal static string SeedSessionId(ulong userId) => "ffffffffffffffff" + userId.ToString("x16", CultureInfo.InvariantCulture);
}

/// <summary>Whether a user muted or deafened themselves.</summary>
/// <param name="SelfMute">Whether the user muted themselves.</param>
/// <param name="SelfDeaf">Whether the user deafened themselves.</param>
internal readonly record struct VoiceSelfFlags(bool SelfMute, bool SelfDeaf);

/// <summary>
/// A detached voice state (<c>voice.mdx</c>, « Voice State Object »). <see cref="Deaf"/> and <see cref="Mute"/> are read from the membership,
/// their only place in the state.
/// </summary>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelId">The channel, or <see langword="null"/> once the member left it.</param>
/// <param name="UserId">The user.</param>
/// <param name="SessionId">The session that joined.</param>
/// <param name="Deaf">Whether the member is deafened by the guild.</param>
/// <param name="Mute">Whether the member is muted by the guild.</param>
/// <param name="SelfDeaf">Whether the user deafened themselves.</param>
/// <param name="SelfMute">Whether the user muted themselves.</param>
/// <param name="Suppress">Whether the user may not speak: the audience of a stage.</param>
internal sealed record VoiceStateSnapshot(
    ulong GuildId,
    ulong? ChannelId,
    ulong UserId,
    string SessionId,
    bool Deaf,
    bool Mute,
    bool SelfDeaf,
    bool SelfMute,
    bool Suppress
);

/// <summary>What a user asks for its voice state in a guild (Gateway opcode 4).</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="UserId">The user, who must be a member.</param>
/// <param name="ChannelId">The channel to join or move to, or <see langword="null"/> to leave.</param>
/// <param name="SelfMute">Whether the user is muted by themselves.</param>
/// <param name="SelfDeaf">Whether the user is deafened by themselves.</param>
/// <param name="SessionId">The session that asks.</param>
internal sealed record SetVoiceStateInput(ulong GuildId, ulong UserId, ulong? ChannelId, bool SelfMute, bool SelfDeaf, string SessionId);
