using System.Collections.Immutable;

namespace Enx.NetCord.Testing.State;

// Voice states (M3-07): who is in which voice or stage channel. No voice connection is modeled (docs/vision.md). A voice state never outlives
// its membership, its channel or the Gateway session that joined: the operations that remove one of them end it here, with a fact.
internal sealed partial class FakeDiscordState
{
    private readonly Dictionary<(ulong GuildId, ulong UserId), VoiceStateEntity> _voiceStates = [];

    /// <summary>
    /// Joins, moves in or leaves a voice or stage channel, or changes the self mute and deafen flags there. Every refusal comes before the first
    /// write: the guild and the member, then the channel (<see cref="StateFailureKind.UnknownChannel"/> when it is not of the guild,
    /// <see cref="StateFailureKind.CannotExecuteOnChannelType"/> when it is neither voice nor stage). A <see cref="VoiceStateUpdated"/> is
    /// published only when something changes, the session included. The <c>CONNECT</c> permission and the user limit are not checked (M4-REST-05).
    /// </summary>
    /// <param name="caller">The caller.</param>
    /// <param name="input">The request.</param>
    /// <returns>Whether something changed, or the refusal.</returns>
    internal StateResult<bool> SetVoiceState(StateCaller caller, SetVoiceStateInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        lock (_gate)
        {
            var resolved = ResolveMember(caller, input.GuildId, input.UserId);
            if (!resolved.TryGetValue(out var member))
            {
                return resolved.Failure;
            }

            if (input.ChannelId is not { } channelId)
            {
                return EndVoiceStateUnderLock(input.GuildId, input.UserId);
            }

            var found = ResolveVoiceChannelUnderLock(input.GuildId, channelId);
            if (!found.TryGetValue(out var channel))
            {
                return found.Failure;
            }

            var key = (input.GuildId, input.UserId);
            if (!_voiceStates.TryGetValue(key, out var voice))
            {
                voice = new VoiceStateEntity(input.GuildId, input.UserId, channelId, input.SessionId) { Suppress = StartsSuppressed(channel) };
                _voiceStates.Add(key, voice);
            }
            else if (voice.ChannelId == channelId && voice.SelfMute == input.SelfMute && voice.SelfDeaf == input.SelfDeaf
                && string.Equals(voice.SessionId, input.SessionId, StringComparison.Ordinal))
            {
                return false;
            }
            else if (voice.ChannelId != channelId)
            {
                MoveVoiceState(voice, channel);
            }

            voice.SessionId = input.SessionId;
            voice.SelfMute = input.SelfMute;
            voice.SelfDeaf = input.SelfDeaf;
            PublishVoiceStateUnderLock(SnapshotOf(voice, member), member);
            return true;
        }
    }

    /// <summary>Ends the voice states a Gateway session holds: the session is over, so its user leaves the channels (hypothesis, UR-144).</summary>
    /// <param name="sessionId">The session.</param>
    internal void EndVoiceStatesOfSession(string sessionId)
    {
        lock (_gate)
        {
            EndVoiceStatesUnderLock(voice => string.Equals(voice.SessionId, sessionId, StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// The channel of the guild a member can be in: <see cref="StateFailureKind.UnknownChannel"/> when it is not of the guild,
    /// <see cref="StateFailureKind.CannotExecuteOnChannelType"/> when it is neither voice nor stage. Call only under the lock.
    /// </summary>
    private StateResult<ChannelEntity> ResolveVoiceChannelUnderLock(ulong guildId, ulong channelId)
    {
        if (!_channels.TryGetValue(channelId, out var channel) || channel.GuildId != guildId)
        {
            return new StateFailure(StateFailureKind.UnknownChannel, channelId);
        }

        return ChannelTraits.Of(channel.Kind).Family == ChannelFamily.Voice
            ? channel
            : new StateFailure(StateFailureKind.CannotExecuteOnChannelType, channelId);
    }

    private static void MoveVoiceState(VoiceStateEntity voice, ChannelEntity destination)
    {
        voice.ChannelId = destination.Id;
        voice.Suppress = StartsSuppressed(destination);
    }

    // The audience of a stage may not speak until a moderator lets it (hypothesis for a user who joins, UR-144).
    private static bool StartsSuppressed(ChannelEntity channel) => channel.Kind == ChannelKind.GuildStageVoice;

    private static VoiceStateSnapshot SnapshotOf(VoiceStateEntity voice, MemberEntity member) => new(
        voice.GuildId, voice.ChannelId, voice.UserId, voice.SessionId, member.Deaf, member.Mute, voice.SelfDeaf, voice.SelfMute, voice.Suppress);

    /// <summary>
    /// Ends the voice state of a member, if any, and publishes it with a <see langword="null"/> channel. Call it before the membership is removed,
    /// which the fact names. Call only under the lock.
    /// </summary>
    private bool EndVoiceStateUnderLock(ulong guildId, ulong userId)
    {
        if (!_voiceStates.Remove((guildId, userId), out var voice))
        {
            return false;
        }

        var member = _members[(guildId, userId)];
        PublishVoiceStateUnderLock(SnapshotOf(voice, member) with { ChannelId = null, Suppress = false }, member);
        return true;
    }

    /// <summary>Ends the voice states of a channel that was deleted. Call only under the lock.</summary>
    private void EndVoiceStatesOfChannelUnderLock(ulong channelId) => EndVoiceStatesUnderLock(voice => voice.ChannelId == channelId);

    private void EndVoiceStatesUnderLock(Func<VoiceStateEntity, bool> predicate)
    {
        foreach (var key in _voiceStates.Values.Where(predicate).Select(voice => (voice.GuildId, voice.UserId)).Order().ToList())
        {
            EndVoiceStateUnderLock(key.GuildId, key.UserId);
        }
    }

    private void PublishVoiceStateUnderLock(VoiceStateSnapshot voice, MemberEntity member)
        => Publish(new VoiceStateUpdated(NextChangeNumber(), voice, DetailsOf(member)));

    /// <summary>The voice states of a guild, by ascending user ID. Call only under the lock.</summary>
    private ImmutableArray<VoiceStateSnapshot> VoiceStatesOfUnderLock(ulong guildId)
        => [.. _voiceStates.Values.Where(voice => voice.GuildId == guildId).OrderBy(voice => voice.UserId).Select(voice => SnapshotOf(voice, _members[(guildId, voice.UserId)]))];
}
