namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// One dispatch translated from a committed fact (ADR 0009, § 5): the event name, the guild used for membership and shard
/// routing (<see langword="null"/> for an event without guild, which goes to shard 0), and the serialized <c>d</c>.
/// </summary>
/// <param name="EventName">The event name, <c>t</c>.</param>
/// <param name="GuildId">The guild of the event, or <see langword="null"/>.</param>
/// <param name="Data">The UTF-8 JSON of <c>d</c>, shared by every session that receives it.</param>
internal sealed record GatewayDispatch(string EventName, ulong? GuildId, ReadOnlyMemory<byte> Data);
