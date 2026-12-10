using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// One dispatch translated from a committed fact (ADR 0009, § 5): the event name, the guild used for membership and shard
/// routing (<see langword="null"/> for an event without guild, which goes to shard 0), and the serialized <c>d</c>.
/// </summary>
/// <param name="EventName">The event name, <c>t</c>.</param>
/// <param name="GuildId">The guild of the event, or <see langword="null"/>.</param>
/// <param name="Data">The UTF-8 JSON of <c>d</c>, shared by every session that receives it; ignored when <see cref="Shape"/> is set.</param>
internal sealed record GatewayDispatch(string EventName, ulong? GuildId, ReadOnlyMemory<byte> Data)
{
    /// <summary>
    /// Gets the per-session shaping of <c>d</c> (ADR 0009, § 5, step 3), or <see langword="null"/> when every session receives
    /// <see cref="Data"/>. A pure function of the fact and the session's parameters, called under the Gateway lock.
    /// </summary>
    public Func<GatewaySessionShape, ReadOnlyMemory<byte>>? Shape { get; init; }

    /// <summary>Creates a dispatch whose <c>d</c> depends on the receiving session.</summary>
    /// <param name="eventName">The event name.</param>
    /// <param name="guildId">The guild of the event, or <see langword="null"/>.</param>
    /// <param name="shape">The shaping of <c>d</c> for one session.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch Shaped(string eventName, ulong? guildId, Func<GatewaySessionShape, ReadOnlyMemory<byte>> shape)
        => new(eventName, guildId, ReadOnlyMemory<byte>.Empty) { Shape = shape };

    /// <summary>Gets <c>d</c> as one session receives it.</summary>
    /// <param name="shape">The session's parameters.</param>
    /// <returns>The UTF-8 JSON of <c>d</c>.</returns>
    public ReadOnlyMemory<byte> DataFor(GatewaySessionShape shape) => Shape is { } f ? f(shape) : Data;
}

/// <summary>What a session sent in IDENTIFY that changes the payload it receives.</summary>
/// <param name="Intents">The session's intents (<c>GUILD_PRESENCES</c> decides the <c>members</c> of <c>GUILD_CREATE</c>).</param>
/// <param name="LargeThreshold">The session's <c>large_threshold</c>, 50 to 250.</param>
internal readonly record struct GatewaySessionShape(GatewayIntents Intents, int LargeThreshold);
