using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The <c>d</c> of a Request Guild Members (opcode 8; <c>gateway-events.mdx</c>, « Request Guild Members Structure »). A <c>null</c> field is an
/// absent one: NetCord writes every field.
/// </summary>
/// <param name="GuildId">The guild.</param>
/// <param name="Query">The prefix, empty for every member; <see langword="null"/> when <paramref name="UserIds"/> is used.</param>
/// <param name="Limit">The most members a <paramref name="Query"/> returns; 0 for no limit of the client.</param>
/// <param name="UserIds">The users, or <see langword="null"/>. They win over a query sent with them (hypothesis, UR-144).</param>
/// <param name="Presences">Whether the presences are asked for.</param>
/// <param name="Nonce">The nonce, or <see langword="null"/> when absent or invalid.</param>
internal sealed record GuildMembersRequest(
    ulong GuildId,
    string? Query,
    int Limit,
    IReadOnlyList<ulong>? UserIds,
    bool Presences,
    string? Nonce
)
{
    /// <summary>The largest nonce, in UTF-8 bytes; a longer one is ignored.</summary>
    public const int MaxNonceBytes = 32;

    /// <summary>The most members returned for a prefix or for user IDs.</summary>
    public const int MaxFilteredMembers = 100;

    /// <summary>Gets whether the request is for the member list, which needs <c>GUILD_MEMBERS</c>: an empty query, whatever the limit.</summary>
    public bool IsMemberList => UserIds is null && Query is { Length: 0 };

    /// <summary>Reads a request.</summary>
    /// <param name="data">The <c>d</c>.</param>
    /// <returns>The request, or <see langword="null"/> when it is malformed.</returns>
    public static GuildMembersRequest? Read(JsonElement data)
    {
        if (
            data.ValueKind != JsonValueKind.Object
            || !data.TryGetMember("guild_id", out var guild)
            || !guild.TryGetSnowflake(out var guildId)
            || !data.TryGetFlag("presences", out var presences)
        )
        {
            return null;
        }

        var nonce =
            data.TryGetValue("nonce", out var n) && n.GetStringOrNull() is { } text && Encoding.UTF8.GetByteCount(text) <= MaxNonceBytes
                ? text
                : null;
        if (data.TryGetValue("user_ids", out var ids))
        {
            return ReadUserIds(ids) is { } userIds ? new GuildMembersRequest(guildId, null, 0, userIds, presences, nonce) : null;
        }

        // « one of query or user_ids », and a limit with a query.
        return
            data.TryGetValue("query", out var q)
            && q.GetStringOrNull() is { } query
            && data.TryGetValue("limit", out var l)
            && l.TryGetInt32Strict(out var limit)
            && limit >= 0
            ? new GuildMembersRequest(guildId, query, limit, null, presences, nonce)
            : null;
    }

    /// <summary>Reads « snowflake or array of snowflakes ».</summary>
    private static List<ulong>? ReadUserIds(JsonElement ids)
    {
        if (ids.TryGetSnowflake(out var single))
        {
            return [single];
        }

        if (ids.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var userIds = new List<ulong>();
        foreach (var element in ids.EnumerateArray())
        {
            if (!element.TryGetSnowflake(out var id))
            {
                return null;
            }

            userIds.Add(id);
        }

        return userIds;
    }
}

/// <summary>The <c>d</c> of an Update Voice State (opcode 4; « Gateway Voice State Update Structure »).</summary>
/// <param name="GuildId">The guild.</param>
/// <param name="ChannelId">The channel to join, or <see langword="null"/> to disconnect.</param>
/// <param name="SelfMute">Whether the client is muted; <see langword="false"/> when absent, as NetCord's <c>JoinVoiceChannelAsync</c> sends it.</param>
/// <param name="SelfDeaf">Whether the client is deafened; <see langword="false"/> when absent.</param>
internal sealed record VoiceStateRequest(ulong GuildId, ulong? ChannelId, bool SelfMute, bool SelfDeaf)
{
    /// <summary>Reads a request.</summary>
    /// <param name="data">The <c>d</c>.</param>
    /// <returns>The request, or <see langword="null"/> when it is malformed; <c>channel_id</c> must be present, even <c>null</c>.</returns>
    public static VoiceStateRequest? Read(JsonElement data)
    {
        if (
            data.ValueKind != JsonValueKind.Object
            || !data.TryGetMember("guild_id", out var guild)
            || !guild.TryGetSnowflake(out var guildId)
            || !data.TryGetMember("channel_id", out var channel)
            || !data.TryGetFlag("self_mute", out var selfMute)
            || !data.TryGetFlag("self_deaf", out var selfDeaf)
        )
        {
            return null;
        }

        if (channel.ValueKind == JsonValueKind.Null)
        {
            return new VoiceStateRequest(guildId, null, selfMute, selfDeaf);
        }

        return channel.TryGetSnowflake(out var channelId) ? new VoiceStateRequest(guildId, channelId, selfMute, selfDeaf) : null;
    }
}

/// <summary>The <c>d</c> of an Update Presence (opcode 3), also the <c>presence</c> of IDENTIFY (« Gateway Presence Update Structure »).</summary>
internal static class PresenceUpdateRequest
{
    /// <summary>
    /// Tells whether a presence is well formed: a documented <c>status</c>, and <c>since</c>, <c>activities</c> (each with its <c>name</c> and
    /// <c>type</c>) and <c>afk</c> of the documented type or <c>null</c>, which NetCord writes for an unset field. The fake keeps nothing of it.
    /// </summary>
    /// <param name="data">The presence.</param>
    /// <returns><see langword="true"/> when it is well formed.</returns>
    public static bool IsValid(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object
        && data.TryGetMember("status", out var status)
        && status.GetStringOrNull() is "online" or "dnd" or "idle" or "invisible" or "offline"
        && (!data.TryGetValue("since", out var since) || (since.ValueKind == JsonValueKind.Number && since.TryGetInt64(out _)))
        && data.TryGetFlag("afk", out _)
        && (
            !data.TryGetValue("activities", out var activities)
            || (activities.ValueKind == JsonValueKind.Array && activities.EnumerateArray().All(IsActivity))
        );

    private static bool IsActivity(JsonElement activity) =>
        activity.ValueKind == JsonValueKind.Object
        && activity.TryGetMember("name", out var name)
        && name.ValueKind == JsonValueKind.String
        && activity.TryGetMember("type", out var type)
        && type.TryGetInt32Strict(out _);
}

/// <summary>Reads of the fields of a client message, on top of <see cref="GatewayJsonElementExtensions"/>; none throws.</summary>
internal static class GatewayClientMessageExtensions
{
    /// <summary>Finds a property that is neither absent nor <c>null</c>.</summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the property has a value.</returns>
    public static bool TryGetValue(this JsonElement element, string name, out JsonElement value) =>
        element.TryGetMember(name, out value) && value.ValueKind != JsonValueKind.Null;

    /// <summary>Reads an optional boolean, <see langword="false"/> when absent or <c>null</c>.</summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="flag">The value.</param>
    /// <returns><see langword="false"/> when the property has another type.</returns>
    public static bool TryGetFlag(this JsonElement element, string name, out bool flag)
    {
        flag = false;
        if (!element.TryGetValue(name, out var value))
        {
            return true;
        }

        flag = value.ValueKind == JsonValueKind.True;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
    }

    /// <summary>Reads a snowflake, written as a string or as a number.</summary>
    /// <param name="element">The element.</param>
    /// <param name="id">The snowflake.</param>
    /// <returns><see langword="true"/> when the element is a snowflake.</returns>
    public static bool TryGetSnowflake(this JsonElement element, out ulong id) => element.TryGetUnsigned(out id);

    /// <summary>Reads an unsigned integer, written as a number or as a string of digits (accepted by Discord for <c>intents</c>, UR-039).</summary>
    /// <param name="element">The element.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the element is an unsigned integer in range.</returns>
    public static bool TryGetUnsigned(this JsonElement element, out ulong value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number
            ? element.TryGetUInt64(out value)
            : ulong.TryParse(element.GetStringOrNull(), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Reads the <c>seq</c> of a RESUME: a number that is not negative, whole or not (observed, UR-039), or a string of digits (extrapolated from
    /// <c>intents</c>).
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="sequence">The sequence number; infinite for a number too large, beyond every <c>s</c> like any other that was never sent.</param>
    /// <returns><see langword="true"/> when the session can be resumed from it.</returns>
    public static bool TryGetSequence(this JsonElement element, out double sequence)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetDouble(out sequence) && sequence >= 0;
        }

        var read = element.TryGetUnsigned(out var digits);
        sequence = digits;
        return read;
    }
}
