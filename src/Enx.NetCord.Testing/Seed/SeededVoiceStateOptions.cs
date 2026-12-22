namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded voice state: whether the user muted or deafened themselves. Neither by default.</summary>
/// <remarks>
/// These are the user's own settings (<c>self_mute</c>, <c>self_deaf</c>). The mute and deafen a moderator sets for the whole guild belong to
/// the membership: see <see cref="SeededGuild.SetMemberMute"/> and <see cref="SeededGuild.SetMemberDeaf"/>.
/// </remarks>
public sealed class SeededVoiceStateOptions
{
    /// <summary>Gets whether the user muted themselves.</summary>
    public bool SelfMute { get; init; }

    /// <summary>Gets whether the user deafened themselves.</summary>
    public bool SelfDeaf { get; init; }
}
