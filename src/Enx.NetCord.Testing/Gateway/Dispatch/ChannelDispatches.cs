using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Enx.NetCord.Testing.Rest.Routes.Guilds;
using Enx.NetCord.Testing.Rest.Routes.Members;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The channel dispatches (<c>gateway-events.mdx</c>, « Channels », and <c>TYPING_START</c>). <c>CHANNEL_CREATE</c>, <c>CHANNEL_UPDATE</c> and
/// <c>CHANNEL_DELETE</c> carry the channel object of the REST routes: the DTO of the guild channel's family, or the group DM object (without
/// <c>guild_id</c>, shard 0, intent <c>GUILDS</c>; ADR 0014, § 5, UR-022). A 1:1 DM produces nothing: Discord sends <c>CHANNEL_CREATE</c> for
/// a guild channel only, and closing a DM publishes no fact.
/// </summary>
internal static class ChannelDispatches
{
    /// <summary>The event of a created channel.</summary>
    public const string ChannelCreate = "CHANNEL_CREATE";

    /// <summary>The event of a changed channel.</summary>
    public const string ChannelUpdate = "CHANNEL_UPDATE";

    /// <summary>The event of a deleted channel.</summary>
    public const string ChannelDelete = "CHANNEL_DELETE";

    /// <summary>The event of a pin or unpin.</summary>
    public const string ChannelPinsUpdate = "CHANNEL_PINS_UPDATE";

    /// <summary>The event of a user who starts typing.</summary>
    public const string TypingStart = "TYPING_START";

    /// <summary>
    /// The format of <c>last_pin_timestamp</c> in <c>CHANNEL_PINS_UPDATE</c>: six decimals and <c>+00:00</c> (observed on 2026-12-06, UR-017).
    /// </summary>
    private const string PinTimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'+00:00'";

    /// <summary>Translates a created channel; nothing for a 1:1 DM.</summary>
    /// <param name="created">The fact.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> CreateOf(ChannelCreated created) => Of(ChannelCreate, created.Channel, created.Recipients);

    /// <summary>Translates a changed channel; nothing for a 1:1 DM.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> UpdateOf(ChannelUpdated updated) => Of(ChannelUpdate, updated.Channel, updated.Recipients);

    /// <summary>Translates a deleted channel (or a group DM the bot left); nothing for a 1:1 DM.</summary>
    /// <param name="deleted">The fact.</param>
    /// <returns>The dispatches.</returns>
    public static IReadOnlyList<GatewayDispatch> DeleteOf(ChannelDeleted deleted) => Of(ChannelDelete, deleted.Channel, deleted.Recipients);

    /// <summary>Translates a pin or unpin: <c>last_pin_timestamp</c> is always written, <c>null</c> when no pin remains (observed, UR-017).</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch PinsUpdateOf(ChannelPinsUpdated updated)
    {
        var payload = new ChannelPinsUpdatePayload
        {
            GuildId = DispatchJson.OptionalId(updated.GuildId),
            ChannelId = DispatchJson.Id(updated.ChannelId),
            LastPinTimestamp = updated.LastPinTimestamp?.ToUniversalTime().ToString(PinTimestampFormat, CultureInfo.InvariantCulture),
        };
        return new(ChannelPinsUpdate, updated.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.ChannelPinsUpdatePayload));
    }

    /// <summary>Translates a user who starts typing: <c>timestamp</c> in Unix seconds, <c>member</c> with its user in a guild.</summary>
    /// <param name="typing">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch TypingStartOf(TypingStarted typing)
    {
        var payload = new TypingStartPayload
        {
            ChannelId = DispatchJson.Id(typing.ChannelId),
            GuildId = DispatchJson.OptionalId(typing.GuildId),
            UserId = DispatchJson.Id(typing.UserId),
            Timestamp = typing.Timestamp.ToUnixTimeSeconds(),
            Member = FullMember(typing.GuildId, typing.Member, typing.User),
        };
        return new(TypingStart, typing.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.TypingStartPayload));
    }

    /// <summary>The <c>member</c> of a reaction or typing event: the member object with its user, in a guild only.</summary>
    /// <param name="guildId">The guild, or <see langword="null"/>.</param>
    /// <param name="member">The membership, or <see langword="null"/>.</param>
    /// <param name="user">The user the state attached, or <see langword="null"/>.</param>
    /// <returns>The DTO, or <see langword="null"/>.</returns>
    internal static GuildMemberResponse? FullMember(ulong? guildId, MemberSnapshot? member, UserSnapshot? user)
        => guildId is not null && member is not null && user is not null ? MemberWire.ToMember(new MemberDetails(member, user)) : null;

    private static IReadOnlyList<GatewayDispatch> Of(string eventName, ChannelSnapshot channel, ImmutableArray<UserSnapshot> recipients)
    {
        switch (channel.Kind)
        {
            case ChannelKind.Dm:
                return [];
            case ChannelKind.GroupDm:
                var group = UserWire.ToGroupDmChannel(channel, recipients);
                return [new(eventName, null, JsonSerializer.SerializeToUtf8Bytes(group, FakeDiscordJsonContext.Default.PrivateGroupChannelResponse))];
            default:
                var data = JsonSerializer.SerializeToUtf8Bytes(GuildWire.ToChannelUnion(channel), FakeDiscordJsonContext.Default.GuildChannelUnion);
                return [new(eventName, channel.GuildId, data)];
        }
    }
}
