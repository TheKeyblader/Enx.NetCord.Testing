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

    /// <summary>
    /// Gets whether the dispatch is about the bot's own user, which some events filter by other intents, or none (<c>GUILD_MEMBER_UPDATE</c>,
    /// <c>THREAD_MEMBERS_UPDATE</c>; <c>gateway.mdx</c>, « Caveats »). Set by the translation, read only by <see cref="EventIntents"/>.
    /// </summary>
    public bool ConcernsCurrentUser { get; init; }

    /// <summary>
    /// Gets whether the dispatch reaches the bot even in a guild it is not a member of: an event addressed to the application, not to the
    /// members of the guild (<c>INTERACTION_CREATE</c>; ADR 0007, amendment 07D, § 4). <see cref="GuildId"/> then only routes it to its shard.
    /// Set by the translation, read only by the pump.
    /// </summary>
    public bool IgnoresMembership { get; init; }

    /// <summary>
    /// Gets the interaction the dispatch delivers (<c>INTERACTION_CREATE</c> of a created interaction), or <see langword="null"/>: its frame carries
    /// it, so that the exception of a handler is attributed to it (ADR 0009, amendment 09D). Set by the translation, never read from <c>d</c>.
    /// </summary>
    public ulong? InteractionId { get; init; }

    /// <summary>Creates a dispatch whose <c>d</c> depends on the receiving session.</summary>
    /// <param name="eventName">The event name.</param>
    /// <param name="guildId">The guild of the event, or <see langword="null"/>.</param>
    /// <param name="shape">The shaping of <c>d</c> for one session.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch Shaped(string eventName, ulong? guildId, Func<GatewaySessionShape, ReadOnlyMemory<byte>> shape) =>
        new(eventName, guildId, ReadOnlyMemory<byte>.Empty) { Shape = shape };

    /// <summary>Gets <c>d</c> as one session receives it.</summary>
    /// <param name="shape">The session's parameters.</param>
    /// <returns>The UTF-8 JSON of <c>d</c>.</returns>
    public ReadOnlyMemory<byte> DataFor(GatewaySessionShape shape) => Shape is { } f ? f(shape) : Data;
}

/// <summary>
/// What a session sent in IDENTIFY that changes the payload it receives. The pump computes a shaped <c>d</c> once per distinct value, so
/// it keeps only what shapes a payload: build it with <see cref="Of"/>.
/// </summary>
/// <param name="Intents">The session's intents that shape a payload (<see cref="ShapingIntents"/>).</param>
/// <param name="LargeThreshold">The session's <c>large_threshold</c>, 50 to 250.</param>
internal readonly record struct GatewaySessionShape(GatewayIntents Intents, int LargeThreshold)
{
    /// <summary>
    /// The intents that change a payload: <c>GUILD_PRESENCES</c> decides the <c>members</c> of <c>GUILD_CREATE</c> and so its <c>presences</c>,
    /// <c>MESSAGE_CONTENT</c> the content of the messages (<see cref="State.MessageContentAccess"/>) and of
    /// <c>AUTO_MODERATION_ACTION_EXECUTION</c> (<see cref="AutoModerationDispatches"/>), <c>GUILD_MEMBERS</c> the members
    /// <c>THREAD_MEMBERS_UPDATE</c> names (<see cref="ThreadDispatches"/>).
    /// </summary>
    public const GatewayIntents ShapingIntents = GatewayIntents.GuildPresences | GatewayIntents.MessageContent | GatewayIntents.GuildUsers;

    /// <summary>Creates the shape of a session, keeping only the intents that change a payload.</summary>
    /// <param name="intents">The intents of IDENTIFY.</param>
    /// <param name="largeThreshold">The <c>large_threshold</c>, 50 to 250.</param>
    /// <returns>The shape.</returns>
    public static GatewaySessionShape Of(GatewayIntents intents, int largeThreshold) => new(intents & ShapingIntents, largeThreshold);
}
