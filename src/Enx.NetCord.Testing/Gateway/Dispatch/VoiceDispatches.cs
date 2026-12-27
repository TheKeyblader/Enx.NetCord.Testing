using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The voice dispatches: <c>VOICE_STATE_UPDATE</c> (<c>gateway-events.mdx</c>, « Voice State Update »), under <c>GUILD_VOICE_STATES</c>, the bot's
/// own voice state included. <c>VOICE_SERVER_UPDATE</c> is only sent by a test, with <see cref="FakeDiscordGateway.Dispatch"/>: the fake has no
/// voice server (<c>docs/vision.md</c>).
/// </summary>
internal static class VoiceDispatches
{
    /// <summary>The event of a user who joined, moved in or left a voice channel, or changed its flags there.</summary>
    public const string VoiceStateUpdate = "VOICE_STATE_UPDATE";

    /// <summary>Translates a changed voice state.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(VoiceStateUpdated updated)
    {
        var payload = PayloadOf(updated.VoiceState, updated.Member);
        return new(
            VoiceStateUpdate,
            updated.VoiceState.GuildId,
            GatewayFrames.Serialize(payload, GatewayJsonContext.Default.VoiceStatePayload)
        );
    }

    /// <summary>
    /// Projects a voice state of <c>GUILD_CREATE</c>: without <c>guild_id</c> (documented), nor <c>member</c>, which is in <c>members</c>
    /// (hypothesis, UR-144).
    /// </summary>
    /// <param name="voiceState">The voice state.</param>
    /// <returns>The payload.</returns>
    public static VoiceStatePayload PartialOf(VoiceStateSnapshot voiceState) => PayloadOf(voiceState, member: null);

    private static VoiceStatePayload PayloadOf(VoiceStateSnapshot voiceState, MemberDetails? member) =>
        new()
        {
            GuildId = member is null ? null : DispatchJson.Id(voiceState.GuildId),
            ChannelId = DispatchJson.OptionalId(voiceState.ChannelId),
            UserId = DispatchJson.Id(voiceState.UserId),
            Member = member is null ? null : MemberWire.ToMember(member),
            SessionId = voiceState.SessionId,
            Deaf = voiceState.Deaf,
            Mute = voiceState.Mute,
            SelfDeaf = voiceState.SelfDeaf,
            SelfMute = voiceState.SelfMute,
            Suppress = voiceState.Suppress,
        };
}
