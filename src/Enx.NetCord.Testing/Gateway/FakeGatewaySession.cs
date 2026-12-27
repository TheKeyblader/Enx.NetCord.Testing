using System.Globalization;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// One Gateway session (ADR 0009, § 2): ready while bound to a connection, detached (resumable) otherwise, until it ends.
/// Every member is read and written under the Gateway lock of <see cref="FakeGatewayServer"/>.
/// </summary>
internal sealed class FakeGatewaySession
{
    private readonly List<GatewayFrame> _retained = [];

    /// <summary>Initializes a new instance of the <see cref="FakeGatewaySession"/> class.</summary>
    /// <param name="number">The order of the session in the fake, from 1.</param>
    /// <param name="provider">The provider whose connection identified.</param>
    /// <param name="shardId">The shard ID.</param>
    /// <param name="shardCount">The shard count.</param>
    /// <param name="intents">The intents sent in IDENTIFY.</param>
    /// <param name="bound">The last change number already reflected in the projection taken at IDENTIFY.</param>
    /// <param name="largeThreshold">The <c>large_threshold</c> of IDENTIFY, 50 to 250.</param>
    public FakeGatewaySession(
        long number,
        FakeWebSocketConnectionProvider provider,
        int shardId,
        int shardCount,
        GatewayIntents intents,
        long bound,
        int largeThreshold
    )
    {
        Number = number;
        Id = number.ToString("x32", CultureInfo.InvariantCulture);
        Provider = provider;
        ShardId = shardId;
        ShardCount = shardCount;
        Intents = intents;
        Bound = bound;
        Shape = Dispatch.GatewaySessionShape.Of(intents, largeThreshold);
    }

    /// <summary>Gets the order of the session in the fake.</summary>
    public long Number { get; }

    /// <summary>Gets the <c>session_id</c>: 32 hexadecimal digits of <see cref="Number"/>, deterministic per fake.</summary>
    public string Id { get; }

    /// <summary>
    /// Gets or sets the provider (one per client and per shard) of the connection that holds the session, or held it last while detached: it
    /// follows a RESUME from another client.
    /// </summary>
    public FakeWebSocketConnectionProvider Provider { get; set; }

    /// <summary>Gets the shard ID.</summary>
    public int ShardId { get; }

    /// <summary>Gets the shard count.</summary>
    public int ShardCount { get; }

    /// <summary>Gets the intents sent in IDENTIFY.</summary>
    public GatewayIntents Intents { get; }

    /// <summary>Gets what changes the payloads this session receives: the intents that shape a payload and its <c>large_threshold</c>.</summary>
    public Dispatch.GatewaySessionShape Shape { get; }

    /// <summary>Gets the barrier of IDENTIFY: facts numbered at or below it are already in the projection and are ignored for this session.</summary>
    public long Bound { get; }

    /// <summary>Gets the last sequence number sent, <c>s</c>; 0 before READY.</summary>
    public int Sequence { get; private set; }

    /// <summary>Gets or sets the connection the session is bound to; <see langword="null"/> while detached or ended.</summary>
    public FakeWebSocketConnection? Connection { get; set; }

    /// <summary>Gets a value indicating whether the session is over.</summary>
    public bool Ended { get; private set; }

    /// <summary>Gets a value indicating whether the session is bound to a connection.</summary>
    public bool IsReady => !Ended && Connection is not null;

    /// <summary>Numbers a dispatch: the next <c>s</c>.</summary>
    /// <returns>The sequence number.</returns>
    public int NextSequence() => ++Sequence;

    /// <summary>Retains a serialized dispatch for a later RESUME.</summary>
    /// <param name="frame">The frame, which carries its sequence number.</param>
    public void Retain(GatewayFrame frame) => _retained.Add(frame);

    /// <summary>Gets the retained dispatches numbered after <paramref name="sequence"/>, in order.</summary>
    /// <param name="sequence">The last sequence the client says it received; Discord accepts one that is not whole (UR-039).</param>
    /// <returns>The frames to replay.</returns>
    public IEnumerable<GatewayFrame> RetainedAfter(double sequence) => _retained.Where(frame => frame.Sequence > sequence);

    /// <summary>Ends the session: it is detached and can no longer be resumed.</summary>
    public void End()
    {
        Ended = true;
        Connection = null;
        _retained.Clear();
    }

    /// <summary>Tells whether a guild event belongs to this session's shard (ADR 0009, § 6).</summary>
    /// <param name="guildId">The guild, or <see langword="null"/> for an event without guild (shard 0 only).</param>
    /// <returns><see langword="true"/> when the session receives it.</returns>
    public bool OwnsGuild(ulong? guildId) => IsOnShard(guildId, ShardId, ShardCount);

    /// <summary>
    /// The sharding formula (<c>gateway.mdx</c>, « Sharding Formula »), in one place: <c>(guild_id >> 22) % num_shards</c>, and shard 0 for what has
    /// no guild.
    /// </summary>
    /// <param name="guildId">The guild, or <see langword="null"/>.</param>
    /// <param name="shardId">The shard ID.</param>
    /// <param name="shardCount">The shard count, at least 1.</param>
    /// <returns><see langword="true"/> when the shard receives the events of the guild.</returns>
    public static bool IsOnShard(ulong? guildId, int shardId, int shardCount) =>
        guildId is { } id ? (id >> 22) % (ulong)shardCount == (ulong)shardId : shardId == 0;
}
