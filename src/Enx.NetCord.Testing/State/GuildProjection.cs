using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// A complete guild as the bot sees it when it receives the guild (ADR 0009, § 5): the single shape the Gateway turns into
/// <c>GUILD_CREATE</c>, whether the guild comes with the session (<see cref="StateProjection.BotGuilds"/>) or the bot joins it
/// (<see cref="BotJoinedGuild"/>, <see cref="GuildCreated.Projection"/>). Taken under the state lock, in one go.
/// </summary>
/// <param name="Details">The guild, its roles in creation order (<c>@everyone</c> first) and its member count, the bot and the owner included.</param>
/// <param name="Channels">
/// The guild channels, by ascending ID (the order of <c>GET /guilds/{guild_id}/channels</c>); a channel the bot does not see is in its
/// obfuscated form (ADR 0019, § 7), which the REST list omits.
/// </param>
/// <param name="Members">Every member with its user, in membership order; the Gateway decides which of them a session receives.</param>
/// <param name="BotMember">The bot's membership with its user; its <c>joined_at</c> is the guild's <c>joined_at</c>.</param>
/// <param name="VoiceStates">The members in a voice or stage channel, by ascending user ID.</param>
/// <param name="Presences">The presences of the members who are not offline, by ascending user ID; the Gateway decides which of them a session receives.</param>
/// <param name="Threads">The active threads of the guild the bot sees, by ascending ID, each with the bot's membership of it.</param>
/// <param name="ScheduledEvents">The scheduled and active events of the guild the bot sees, by ascending ID (the list route).</param>
/// <param name="StageInstances">The open stages of the guild, by ascending ID, whether the bot sees their channel or not.</param>
internal sealed record GuildProjection(
    GuildDetails Details,
    ImmutableArray<ChannelSnapshot> Channels,
    ImmutableArray<MemberDetails> Members,
    MemberDetails BotMember,
    ImmutableArray<VoiceStateSnapshot> VoiceStates,
    ImmutableArray<PresenceSnapshot> Presences,
    ImmutableArray<ChannelSnapshot> Threads,
    ImmutableArray<ScheduledEventSnapshot> ScheduledEvents,
    ImmutableArray<StageInstanceSnapshot> StageInstances
)
{
    /// <summary>Gets the guild.</summary>
    internal GuildSnapshot Guild => Details.Guild;

    /// <summary>Gets the total number of members of the guild (<c>member_count</c>).</summary>
    internal int MemberCount => Details.MemberCount;
}
