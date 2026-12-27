using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Enx.NetCord.Testing.Gateway.Dispatch;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.State;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The fake's passive Gateway server (ADR 0009, option B): sessions, connections, the pump of committed facts and the idle
/// signal of <c>FlushAsync</c>, all guarded by one Gateway lock.
/// </summary>
/// <remarks>
/// <para>
/// Lock order: the Gateway lock, then the state lock (subscription, projection), never the reverse; the state only writes
/// into the subscription channel. Under the Gateway lock there is no await, no I/O and no call into NetCord or the test:
/// every task completed for another party runs its continuation asynchronously. The connection queues share this lock; the
/// journal of the frames has its own leaf lock, taken last.
/// </para>
/// <para>
/// The pump reads facts under the lock, from the background task woken by the channel, from IDENTIFY, RESUME and the test
/// commands (<c>Dispatch</c> included) before they touch a session, from opcode 8 before its answer and opcode 4 after its effect, from
/// <c>EnsureInteractionReceiver</c> and from <c>FlushAsync</c>. It translates facts with <see cref="GatewayDispatches"/> (M3-02: the
/// arrival of the bot in a guild) and keeps the bot's guild set up to date with every fact read.
/// </para>
/// </remarks>
internal sealed class FakeGatewayServer
{
    /// <summary>The largest number of facts one <c>FlushAsync</c> may see committed before it gives up (ADR 0009, § 7).</summary>
    public const int MaxFactsPerFlush = 10_000;

    /// <summary>The largest number of guilds a session may hold before 4011 (<c>gateway.mdx</c>: 2 500 per shard).</summary>
    public const int MaxGuildsPerShard = 2_500;

    /// <summary>The default and smallest <c>large_threshold</c> (<c>gateway-events.mdx</c>, « Identify Structure »).</summary>
    public const int DefaultLargeThreshold = 50;

    /// <summary>The largest <c>large_threshold</c>.</summary>
    public const int MaxLargeThreshold = 250;

    private const string BotTokenPrefix = "Bot ";

    private readonly FakeDiscordState _state;
    private readonly string _rawToken;
    private readonly ulong _botId;
    private readonly string _hostname;
    private readonly long _heartbeatInterval;
    private readonly GatewayIntents _enabledPrivilegedIntents;
    private readonly Func<StateChange, IReadOnlyList<GatewayDispatch>> _translate;

    private readonly Dictionary<string, FakeGatewaySession> _sessions = new(StringComparer.Ordinal);
    private readonly List<FakeWebSocketConnection> _connections = [];
    private readonly List<FakeWebSocketConnectionProvider> _providers = [];
    private readonly HashSet<ulong> _botGuilds = [];
    private readonly List<FlushWaiter> _waiters = [];
    private readonly List<int> _closes = [];

    private ChangeSubscription? _subscription;
    private long _sessionCount;
    private int _connectionCount;
    private long _factsRead;
    private int _closeMarkAtIdle;
    private bool _disposed;
    private Exception? _pumpFailure;

    /// <summary>Initializes a new instance of the <see cref="FakeGatewayServer"/> class.</summary>
    /// <param name="state">The fake's state.</param>
    /// <param name="rawToken">The bot token IDENTIFY and RESUME must carry.</param>
    /// <param name="botId">The bot user ID.</param>
    /// <param name="hostname">The sentinel hostname, for <c>resume_gateway_url</c>.</param>
    /// <param name="heartbeatInterval">The interval announced in Hello.</param>
    /// <param name="enabledPrivilegedIntents">The privileged intents enabled for the application.</param>
    /// <param name="translate">
    /// The translation of a fact into dispatches; <see langword="null"/> for <see cref="GatewayDispatches.Translate"/> with this bot. An
    /// internal seam, so that tests can make the pump fail.
    /// </param>
    public FakeGatewayServer(
        FakeDiscordState state,
        string rawToken,
        ulong botId,
        string hostname,
        TimeSpan heartbeatInterval,
        GatewayIntents enabledPrivilegedIntents,
        Func<StateChange, IReadOnlyList<GatewayDispatch>>? translate = null
    )
    {
        _state = state;
        _rawToken = rawToken;
        _botId = botId;
        _hostname = hostname;
        _heartbeatInterval = (long)heartbeatInterval.TotalMilliseconds;
        _enabledPrivilegedIntents = enabledPrivilegedIntents;
        _translate = translate ?? (change => GatewayDispatches.Translate(change, botId));
    }

    /// <summary>Gets the Gateway lock.</summary>
    internal Lock Gate { get; } = new();

    /// <summary>Gets the journal of the frames, both directions (ADR 0009, § 10). Written under the Gateway lock, read without it.</summary>
    internal GatewayFrameJournal Frames { get; } = new();

    /// <summary>Writes the WebSocket URL of a sentinel host: <c>resume_gateway_url</c> of READY and <c>url</c> of <c>GET /gateway</c>.</summary>
    /// <param name="hostname">The sentinel hostname.</param>
    /// <returns>The URL.</returns>
    internal static string UrlOf(string hostname) => $"wss://{hostname}";

    // ----- Providers and connections --------------------------------------------------------

    /// <summary>Creates the provider of one client or one shard.</summary>
    /// <returns>A new provider.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public FakeWebSocketConnectionProvider CreateProvider()
    {
        lock (Gate)
        {
            ThrowIfDisposedUnderLock();
            var provider = new FakeWebSocketConnectionProvider(this, _providers.Count + 1);
            _providers.Add(provider);
            return provider;
        }
    }

    /// <summary>Creates a new connection of a provider.</summary>
    /// <param name="provider">The provider.</param>
    /// <returns>A new, unopened connection.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public FakeWebSocketConnection CreateConnection(FakeWebSocketConnectionProvider provider)
    {
        lock (Gate)
        {
            ThrowIfDisposedUnderLock();
            return new FakeWebSocketConnection(this, provider, ++_connectionCount);
        }
    }

    /// <summary>Throws when the fake has been disposed. Call under the Gateway lock.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    internal void ThrowIfDisposedUnderLock()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(RestPipelineContext.DisposedObjectName);
        }
    }

    /// <summary>Registers an opened connection and greets it: Hello, or the 4012 close. Call under the Gateway lock.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="versionSupported">Whether the URI asked for version 9 or 10, or for none.</param>
    internal void OnOpenedUnderLock(FakeWebSocketConnection connection, bool versionSupported)
    {
        _connections.Add(connection);
        if (versionSupported)
        {
            connection.EnqueueUnderLock(GatewayFrames.WriteHello(_heartbeatInterval));
        }
        else
        {
            // Discord accepts v9 and v10 (UR-073; ADR 0009, amendment 09C). No Hello for any other version; the close is handed out
            // after the client's first message (NetCord's IDENTIFY), which it ignores: StartAsync then never races the close.
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.InvalidApiVersion, holdUntilClientMessage: true);
        }

        SignalUnderLock();
    }

    /// <summary>Handles the end of a connection by its client. Call under the Gateway lock.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="end">How the client left it.</param>
    /// <param name="closeStatus">The client's close code, or <see langword="null"/> for an abort or a disposal.</param>
    internal void OnClientEndedUnderLock(FakeWebSocketConnection connection, ClientEnd end, int? closeStatus)
    {
        _connections.Remove(connection);
        if (connection.Session is { } session)
        {
            connection.Session = null;
            session.Connection = null;

            // A 1000 or 1001 close from the client invalidates the session; any other end leaves it resumable (gateway.mdx:242-244).
            if (closeStatus is 1000 or 1001)
            {
                EndSessionUnderLock(session);
            }
        }

        // The client reconnects because of what it read only: NetCord disposes a connection whose close it has read, and aborts one on which it
        // read a Reconnect. If it leaves that connection otherwise, no reconnection will come. NetCord closes a connection only to stop: a close
        // forgets the expected reconnection even from a later connection, opened but not bound yet (a Connect handler that closes the client).
        // So does any end of the last connection NetCord opened before it stopped trying (EndReconnect).
        var provider = connection.Provider;
        if (provider.ExpectedReconnect is { } expected)
        {
            var ownsExpectation = expected.AfterConnection == connection.Number;
            var stops =
                ReferenceEquals(expected.LastAttempt, connection)
                || end switch
                {
                    ClientEnd.Closed => true,
                    ClientEnd.Aborted => ownsExpectation && !connection.ReconnectDelivered,
                    _ => ownsExpectation && !connection.CloseDelivered,
                };
            if (stops)
            {
                provider.ClearReconnect();
            }
        }

        SignalUnderLock();
    }

    /// <summary>
    /// Notes that NetCord starts to reconnect: <see cref="ImmediateReconnectStrategy"/> calls it when NetCord enumerates the delays, on NetCord's
    /// thread, without any lock.
    /// </summary>
    /// <param name="provider">The provider of the client.</param>
    /// <returns>
    /// The reconnection the attempt answers. <see langword="null"/> when none is due, or when the client still holds the connection that caused it:
    /// that one was opened after a restart of the client, and another attempt will answer it.
    /// </returns>
    internal ExpectedReconnect? BeginReconnect(FakeWebSocketConnectionProvider provider)
    {
        lock (Gate)
        {
            return provider.ExpectedReconnect is { } expected && !_connections.Exists(c => c.Number == expected.AfterConnection)
                ? expected
                : null;
        }
    }

    /// <summary>
    /// Notes that NetCord stops trying to reconnect. Without open connection, nothing will come: the client was closed meanwhile, or the attempt
    /// failed. An open one not bound yet is still awaited: the expectation lasts until it is bound or the client leaves it. An expectation born
    /// since <see cref="BeginReconnect"/> belongs to another attempt and is left alone.
    /// </summary>
    /// <param name="provider">The provider of the client.</param>
    /// <param name="expected">The reconnection the attempt answered.</param>
    internal void EndReconnect(FakeWebSocketConnectionProvider provider, ExpectedReconnect expected)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(provider.ExpectedReconnect, expected))
            {
                return;
            }

            expected.LastAttempt = _connections.FindLast(c => ReferenceEquals(c.Provider, provider));
            if (expected.LastAttempt is null)
            {
                provider.ClearReconnect();
                SignalUnderLock();
            }
        }
    }

    // ----- Messages from the client ---------------------------------------------------------

    /// <summary>
    /// Records a complete message from the client, then processes it (ADR 0009, § 2 and § 3), or ignores it when a close is already queued: the
    /// client has not seen it yet (§ 1). Call under the Gateway lock.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="message">The message bytes.</param>
    /// <param name="tooLarge">Whether the message exceeded <see cref="FakeWebSocketConnection.MaxClientMessageSize"/>.</param>
    internal void OnMessageUnderLock(FakeWebSocketConnection connection, byte[] message, bool tooLarge)
    {
        using (var document = Decode(message, tooLarge))
        {
            var root = document?.RootElement ?? default;
            int? opcode =
                root.ValueKind == JsonValueKind.Object && root.TryGetMember("op", out var op) && op.TryGetInt32Strict(out var value)
                    ? value
                    : null;
            Frames.Record(
                new GatewayFrameEntry
                {
                    ConnectionNumber = connection.Number,
                    SessionId = connection.Session?.Id,
                    Direction = GatewayFrameDirection.FromClient,
                    Opcode = opcode,
                    Json = document is null ? null : GatewayFrameRedaction.MaskTokens(message),
                }
            );

            if (connection.QueuedCloseCode is not null)
            {
                connection.ReleaseHeldCloseUnderLock();
                return;
            }

            if (opcode is null)
            {
                CloseUnderLock(connection, (int)DiscordGatewayCloseCode.DecodeError);
                return;
            }

            var data = root.TryGetMember("d", out var d) ? d : default;
            switch (opcode)
            {
                case GatewayFrames.Heartbeat:
                    // Accepted at any time; its d has no effect.
                    connection.EnqueueUnderLock(GatewayFrames.WriteHeartbeatAck());
                    break;
                case GatewayFrames.Identify when connection.Session is not null:
                    CloseUnderLock(connection, (int)DiscordGatewayCloseCode.AlreadyAuthenticated);
                    break;
                case GatewayFrames.Identify:
                    connection.Dispossessed = false;
                    Identify(connection, data);
                    break;
                case GatewayFrames.Resume:
                    connection.Dispossessed = false;
                    Resume(connection, data);
                    break;
                case GatewayFrames.PresenceUpdate
                or GatewayFrames.VoiceStateUpdate
                or GatewayFrames.RequestGuildMembers
                or GatewayFrames.RequestSoundboardSounds
                or GatewayFrames.RequestChannelInfo:
                    if (connection.Session is null && !connection.Dispossessed)
                    {
                        CloseUnderLock(connection, (int)DiscordGatewayCloseCode.NotAuthenticated);
                    }
                    else if (!ProcessSessionCommand(connection.Session, opcode.Value, data))
                    {
                        // « or an invalid payload for an opcode » (4001), like a malformed presence of IDENTIFY (hypothesis, UR-144).
                        CloseUnderLock(connection, (int)DiscordGatewayCloseCode.UnknownOpcode);
                    }

                    break;
                default:
                    // Unknown, or reserved to the server (0, 7, 9, 10, 11).
                    CloseUnderLock(connection, (int)DiscordGatewayCloseCode.UnknownOpcode);
                    break;
            }
        }

        SignalUnderLock();
    }

    // ----- Commands of an identified client (M3-07) -----------------------------------------

    /// <summary>
    /// Processes a presence, voice state or members message of a session. A well-formed request the fake cannot serve is ignored, as nothing tells
    /// the client about it (hypotheses, UR-144). No rate limit is simulated (M6-02).
    /// </summary>
    /// <param name="session">
    /// The session bound to the connection, or <see langword="null"/> when another connection resumed it: a well-formed command is then accepted
    /// without effect (observed for opcode 3, UR-039; extrapolated to the others).
    /// </param>
    /// <param name="opcode">The opcode.</param>
    /// <param name="data">The <c>d</c>.</param>
    /// <returns><see langword="false"/> when the <c>d</c> is malformed.</returns>
    private bool ProcessSessionCommand(FakeGatewaySession? session, int opcode, JsonElement data)
    {
        switch (opcode)
        {
            case GatewayFrames.PresenceUpdate:
                // Without effect: the bot is not told about its own presence (hypothesis, UR-144), and it is the only client of the fake.
                return PresenceUpdateRequest.IsValid(data);
            case GatewayFrames.VoiceStateUpdate when VoiceStateRequest.Read(data) is { } voice:
                if (session is not null)
                {
                    UpdateVoiceState(session, voice);
                }

                return true;
            case GatewayFrames.RequestGuildMembers when GuildMembersRequest.Read(data) is { } members:
                if (session is not null)
                {
                    SendGuildMembers(session, members);
                }

                return true;
            default:
                // 31 and 43 are ignored whatever their d (out of scope: NetCord has neither).
                return opcode is GatewayFrames.RequestSoundboardSounds or GatewayFrames.RequestChannelInfo;
        }
    }

    /// <summary>
    /// Joins, moves in or leaves a voice channel of a guild of the session's shard; the state refuses the others. The change is dispatched like any
    /// fact, before the next message of the client is read.
    /// </summary>
    private void UpdateVoiceState(FakeGatewaySession session, VoiceStateRequest request)
    {
        if (!session.OwnsGuild(request.GuildId))
        {
            return;
        }

        // A refusal (unknown guild, guild without the bot, channel that is not a voice channel of the guild) is dropped: nothing answers opcode 4.
        _ = _state.SetVoiceState(
            StateCaller.Bot,
            new SetVoiceStateInput(request.GuildId, _botId, request.ChannelId, request.SelfMute, request.SelfDeaf, session.Id)
        );
        PumpUnderLock();
    }

    /// <summary>
    /// Answers a Request Guild Members with <c>GUILD_MEMBERS_CHUNK</c>, to the session that asked only, numbered and retained like any dispatch.
    /// Nothing is sent for a guild the bot is not in or of another shard, nor for the member list without <c>GUILD_MEMBERS</c>.
    /// </summary>
    private void SendGuildMembers(FakeGatewaySession session, GuildMembersRequest request)
    {
        // What was committed before the request is dispatched before its answer.
        PumpUnderLock();
        if (!session.OwnsGuild(request.GuildId) || (request.IsMemberList && (session.Intents & GatewayIntents.GuildUsers) == 0))
        {
            return;
        }

        MembersById? answer;
        if (request.UserIds is { } userIds)
        {
            // The first 100 IDs count (hypothesis, UR-144); the docs only bound the answer.
            _state
                .FindGuildMembers(StateCaller.Bot, request.GuildId, [.. userIds.Distinct().Take(GuildMembersRequest.MaxFilteredMembers)])
                .TryGetValue(out answer);
        }
        else
        {
            var max = request.IsMemberList ? int.MaxValue : GuildMembersRequest.MaxFilteredMembers;
            var limit = request.Limit == 0 ? max : Math.Min(request.Limit, max);
            _state.RequestGuildMembers(StateCaller.Bot, request.GuildId, request.Query!, limit).TryGetValue(out answer);
        }

        if (answer is null)
        {
            return;
        }

        var withPresences = request.Presences && (session.Intents & GatewayIntents.GuildPresences) != 0;
        foreach (var chunk in MemberDispatches.ChunksOf(request, answer, withPresences))
        {
            DispatchUnderLock(session, MemberDispatches.GuildMembersChunk, chunk);
        }
    }

    /// <summary>
    /// Numbers a dispatch for a session, retains it for a RESUME and queues it on the connection, if any. Call under the Gateway lock.
    /// <paramref name="interactionId"/> is the interaction it delivers, passed by the translation of facts only: the frame then also carries the
    /// number of the session, which the connection may have lost by the time the client reads it.
    /// </summary>
    private static void DispatchUnderLock(
        FakeGatewaySession session,
        string eventName,
        ReadOnlySpan<byte> data,
        ulong? interactionId = null
    )
    {
        var frame = GatewayFrames.WriteDispatch(eventName, session.NextSequence(), data);
        if (interactionId is not null)
        {
            frame = frame with { InteractionId = interactionId, SessionNumber = session.Number };
        }

        session.Retain(frame);
        session.Connection?.EnqueueUnderLock(frame);
    }

    /// <summary>Ends a session, whose user leaves the voice channels it joined with it. Call under the Gateway lock.</summary>
    private void EndSessionUnderLock(FakeGatewaySession session)
    {
        session.End();
        _state.EndVoiceStatesOfSession(session.Id);
    }

    /// <summary>
    /// Parses a client message, text or binary alike (observed, UR-133), or returns <see langword="null"/> for one the fake cannot decode: too large
    /// or invalid JSON.
    /// </summary>
    private static JsonDocument? Decode(byte[] message, bool tooLarge)
    {
        if (tooLarge)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(message);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Processes an IDENTIFY on a connection without session: the first refusal wins, in the order of amendment 09C of ADR 0009 (§ 2), where the
    /// shard comes before the token (observed, UR-039).
    /// </summary>
    private void Identify(FakeWebSocketConnection connection, JsonElement data)
    {
        // 1. Not an object: Invalid Session, like a missing token (observed for a number, UR-039; extrapolated to the other kinds and to an absent
        // d). The numbers are those of docs/technical/gateway.md, « IDENTIFY ».
        if (data.ValueKind != JsonValueKind.Object)
        {
            connection.EnqueueUnderLock(GatewayFrames.WriteInvalidSession(false));
            return;
        }

        // 2. Shard: [shard_id, num_shards], [0, 1] when absent. Malformed or out of range, the same close.
        var (shardId, shardCount, shardSent) = (0, 1, false);
        if (data.TryGetMember("shard", out var shard) && shard.ValueKind != JsonValueKind.Null)
        {
            if (
                shard.ValueKind != JsonValueKind.Array
                || shard.GetArrayLength() != 2
                || !shard[0].TryGetInt32Strict(out shardId)
                || !shard[1].TryGetInt32Strict(out shardCount)
                || shardCount < 1
                || shardId < 0
                || shardId >= shardCount
            )
            {
                CloseUnderLock(connection, (int)DiscordGatewayCloseCode.InvalidShard);
                return;
            }

            shardSent = true;
        }

        // 3. A token that is not a string: Invalid Session, and the connection stays open (observed for a number, UR-039, and for an absent or null
        // one, UR-095; extrapolated to the other kinds). A string that cannot be read is a wrong token.
        if (!data.TryGetMember("token", out var token) || token.ValueKind != JsonValueKind.String)
        {
            connection.EnqueueUnderLock(GatewayFrames.WriteInvalidSession(false));
            return;
        }

        // 4. Wrong token, before the intents (observed, UR-039).
        if (!IsBotToken(token.GetStringOrNull()))
        {
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.AuthenticationFailed);
            return;
        }

        // 5. Intents: required since v8 (absent ⇒ 4013), a number or a string of digits (both observed, UR-039), and only documented bits. Any other
        // value is refused like an absent one (extrapolated).
        if (
            !data.TryGetMember("intents", out var intentsElement)
            || !intentsElement.TryGetUnsigned(out var intentBits)
            || (intentBits & ~GatewayIntentRules.Documented) != 0
        )
        {
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.InvalidIntents);
            return;
        }

        var intents = (GatewayIntents)intentBits;

        // 6. Privileged intents enabled for the application.
        if ((intents & GatewayIntentRules.Privileged & ~_enabledPrivilegedIntents) != 0)
        {
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.DisallowedIntents);
            return;
        }

        // 7. presence: the d of opcode 3, checked and without effect like it (hypothesis, UR-144).
        if (data.TryGetValue("presence", out var presence) && !PresenceUpdateRequest.IsValid(presence))
        {
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.UnknownOpcode);
            return;
        }

        // large_threshold: 50 to 250, 50 when absent. An integer out of range is accepted (observed, UR-083) and clamped; anything else is ignored
        // (extrapolated).
        var largeThreshold = DefaultLargeThreshold;
        if (data.TryGetMember("large_threshold", out var threshold) && threshold.TryGetInt32Strict(out var requested))
        {
            largeThreshold = Math.Clamp(requested, DefaultLargeThreshold, MaxLargeThreshold);
        }

        // Initialization barrier (ADR 0009, § 5): pump, then take the projection and its bound together.
        EnsureSubscribedUnderLock();
        PumpUnderLock();
        var projection = _state.TakeProjection();
        var guilds = projection.BotGuilds.Where(g => FakeGatewaySession.IsOnShard(g.Guild.Id, shardId, shardCount)).ToList();

        // 8. Too many guilds on this shard.
        if (guilds.Count > MaxGuildsPerShard)
        {
            CloseUnderLock(connection, (int)DiscordGatewayCloseCode.ShardingRequired);
            return;
        }

        // One live session per client and per shard: the detached session this provider left for the shard ends.
        foreach (var stale in _sessions.Values)
        {
            if (
                !stale.Ended
                && stale.Connection is null
                && ReferenceEquals(stale.Provider, connection.Provider)
                && stale.ShardId == shardId
                && stale.ShardCount == shardCount
            )
            {
                EndSessionUnderLock(stale);
            }
        }

        var session = new FakeGatewaySession(
            ++_sessionCount,
            connection.Provider,
            shardId,
            shardCount,
            intents,
            projection.LastChangeNumber,
            largeThreshold
        );
        _sessions.Add(session.Id, session);
        BindUnderLock(connection, session);

        var bot = projection.Bot ?? throw new InvalidOperationException("The bot identity does not exist.");
        var ready = new ReadyPayload
        {
            Version = connection.ApiVersion,
            User = UserWire.ToCurrentUser(bot.User),
            // Every guild of the bot on the shard, whatever the intents (ADR 0009, § 2; observed shape, UR-002).
            Guilds =
            [
                .. guilds.Select(g => new UnavailableGuildPayload
                {
                    Id = g.Guild.Id.ToString(CultureInfo.InvariantCulture),
                    Unavailable = true,
                }),
            ],
            SessionId = session.Id,
            ResumeGatewayUrl = UrlOf(_hostname),
            Shard = shardSent ? [shardId, shardCount] : null,
            Application = new ReadyApplicationPayload { Id = bot.Application.Id.ToString(CultureInfo.InvariantCulture), Flags = 0 },
        };
        var readyData = GatewayFrames.Serialize(ready, GatewayJsonContext.Default.ReadyPayload);
        connection.EnqueueUnderLock(GatewayFrames.WriteDispatch("READY", session.NextSequence(), readyData));

        // The initial GUILD_CREATE of each guild, with GUILDS only, numbered and retained like any dispatch: a RESUME replays them
        // (observed, UR-039). READY is not retained.
        if (!EventIntents.Allows(GuildDispatches.GuildCreate, inGuild: true, intents))
        {
            return;
        }

        foreach (var guild in guilds)
        {
            DispatchUnderLock(session, GuildDispatches.GuildCreate, GuildDispatches.WriteGuildCreate(guild, session.Shape));
        }
    }

    /// <summary>
    /// Processes a RESUME (ADR 0009, § 2, amendment 09C; observed, UR-039): a live session is resumed whether it is detached, bound to another
    /// connection (it is transferred) or bound to this one (its dispatches are replayed), and whether this connection holds another session or none.
    /// <c>seq</c> is not compared to the last <c>s</c>: beyond it, nothing is replayed. Every refusal is an Invalid Session, never a close.
    /// </summary>
    private void Resume(FakeWebSocketConnection connection, JsonElement data)
    {
        PumpUnderLock();
        var session = FindResumedSession(data, out var sequence);

        // The session the connection held, unless it is the one resumed, is left detached, so resumable (extrapolated: UR-039 does not tell what
        // becomes of it). After a refusal, the connection has no session, like after any opcode 9: it accepts an IDENTIFY.
        if (connection.Session is { } held && !ReferenceEquals(held, session))
        {
            held.Connection = null;
            connection.Session = null;
        }

        if (session is null)
        {
            connection.EnqueueUnderLock(GatewayFrames.WriteInvalidSession(false));
            return;
        }

        if (session.Connection is { } previous && !ReferenceEquals(previous, connection))
        {
            // Transfer: the previous connection stays open, is told nothing and receives nothing more.
            previous.Session = null;
            previous.Dispossessed = true;
        }

        BindUnderLock(connection, session);
        foreach (var frame in session.RetainedAfter(sequence))
        {
            connection.EnqueueUnderLock(frame, replay: true);
        }

        connection.EnqueueUnderLock(GatewayFrames.WriteDispatch("RESUMED", session.NextSequence(), "{}"u8));
    }

    /// <summary>
    /// Finds the live session a RESUME names, or <see langword="null"/> when the RESUME is refused: wrong token, unknown or ended session, negative
    /// <c>seq</c> (observed, UR-039), and any malformed <c>d</c>, <c>seq</c> absent included (extrapolated).
    /// </summary>
    private FakeGatewaySession? FindResumedSession(JsonElement data, out double sequence)
    {
        sequence = 0;
        return
            data.ValueKind == JsonValueKind.Object
            && data.TryGetMember("token", out var token)
            && IsBotToken(token.GetStringOrNull())
            && data.TryGetMember("seq", out var seq)
            && seq.TryGetSequence(out sequence)
            && data.TryGetMember("session_id", out var id)
            && id.GetStringOrNull() is { } sessionId
            && _sessions.TryGetValue(sessionId, out var session)
            && !session.Ended
            ? session
            : null;
    }

    private bool IsBotToken(string? token)
    {
        if (token is null)
        {
            return false;
        }

        var raw = token.StartsWith(BotTokenPrefix, StringComparison.Ordinal) ? token[BotTokenPrefix.Length..] : token;
        return string.Equals(raw, _rawToken, StringComparison.Ordinal);
    }

    private void BindUnderLock(FakeWebSocketConnection connection, FakeGatewaySession session)
    {
        connection.Session = session;
        session.Connection = connection;
        session.Provider = connection.Provider;

        // The handshake that follows a close is done: no reconnection is due any more for this provider.
        connection.Provider.ClearReconnect();
    }

    /// <summary>Queues a close from the server and applies its effect on the session (ADR 0009, § 3). Call under the Gateway lock.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="code">The close code.</param>
    /// <param name="holdUntilClientMessage">Whether the close frame waits for the client's first message.</param>
    internal void CloseUnderLock(FakeWebSocketConnection connection, int code, bool holdUntilClientMessage = false)
    {
        if (connection.QueuedCloseCode is not null || connection.ClientEnded || connection.ServerCut)
        {
            return;
        }

        connection.QueueCloseUnderLock(code, GatewayCloseCodes.Describe(code), holdUntilClientMessage);
        _closes.Add(code);
        if (connection.Session is { } session)
        {
            connection.Session = null;
            session.Connection = null;
            if (GatewayCloseCodes.FateOf(code) == SessionFate.End)
            {
                EndSessionUnderLock(session);
            }
        }

        if (GatewayCloseCodes.NetCordReconnects(code))
        {
            connection.Provider.ExpectReconnect($"the close {GatewayCloseCodes.Label(code)}", connection.Number);
        }

        SignalUnderLock();
    }

    // ----- Test commands --------------------------------------------------------------------

    /// <summary>Closes the targeted connections from the server side (ADR 0009, § 8); the code decides the fate of the session (§ 3).</summary>
    /// <param name="closeCode">The close code.</param>
    /// <param name="target">The client, or <see langword="null"/> for every ready session.</param>
    /// <exception cref="InvalidOperationException">No session is targeted; or translating a change failed earlier.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Disconnect(int closeCode, GatewayCommandTarget? target) =>
        ForEachTargetedSession(target, (_, connection) => CloseUnderLock(connection, closeCode));

    /// <summary>Sends a Reconnect (opcode 7): the session stays bound until the client leaves, then resumable.</summary>
    /// <param name="target">The client, or <see langword="null"/> for every ready session.</param>
    /// <exception cref="InvalidOperationException">No session is targeted; or translating a change failed earlier.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void RequestReconnect(GatewayCommandTarget? target) => ForEachTargetedSession(target, static (_, connection) =>
        {
            // Without it, a barrier would see an idle Gateway between NetCord's abort and its new connection.
            connection.Provider.ExpectReconnect("the Reconnect (opcode 7)", connection.Number);
            connection.EnqueueUnderLock(GatewayFrames.WriteReconnect());
        });

    /// <summary>
    /// Sends an Invalid Session (opcode 9). The connection stays open, without session, and accepts an IDENTIFY or a RESUME; the session ends, or
    /// stays detached when it is resumable.
    /// </summary>
    /// <param name="resumable">The value of <c>d</c>.</param>
    /// <param name="target">The client, or <see langword="null"/> for every ready session.</param>
    /// <exception cref="InvalidOperationException">No session is targeted; or translating a change failed earlier.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void InvalidateSession(bool resumable, GatewayCommandTarget? target) => ForEachTargetedSession(target, (session, connection) =>
        {
            connection.EnqueueUnderLock(GatewayFrames.WriteInvalidSession(resumable));
            connection.Session = null;
            session.Connection = null;
            if (!resumable)
            {
                EndSessionUnderLock(session);
            }
        });

    /// <summary>
    /// Pumps, so that what the test committed before a command is dispatched before it (ADR 0009, § 5), then runs the command on each targeted
    /// session, under the Gateway lock. A client is found by its session: after a transfer, the command reaches the connection that resumed it.
    /// </summary>
    private void ForEachTargetedSession(GatewayCommandTarget? target, Action<FakeGatewaySession, FakeWebSocketConnection> command)
    {
        lock (Gate)
        {
            PrepareCommandUnderLock();

            var sessions = _sessions
                .Values.Where(session => session.IsReady && (target is null || session.Id == target.SessionId))
                .ToList();
            if (sessions.Count == 0)
            {
                throw new InvalidOperationException(
                    (
                        target is null
                            ? "No gateway client is ready. Connect a client with CreateGatewayClient() (or CreateShardedGatewayClient()) and call StartAsync, then await "
                            : $"The gateway client has no ready session (status {target.Status}, session {target.SessionId ?? "none"}). Await "
                    )
                        + "discord.Gateway.WaitForReadyAsync(client) before a command; between two commands, await discord.Gateway.FlushAsync()."
                );
            }

            foreach (var session in sessions)
            {
                command(session, session.Connection!);
            }

            SignalUnderLock();
        }
    }

    /// <summary>
    /// Dispatches an event that does not come from the state (ADR 0009, § 8): numbered, retained and replayed like a translated fact, filtered by
    /// shard and by the intents of its name (<see cref="EventIntents"/>), but by neither the membership of the bot nor <c>MESSAGE_CONTENT</c>. Like
    /// the pump, it reaches the detached sessions too, which receive it when they resume.
    /// </summary>
    /// <param name="eventName">The event name, <c>t</c>.</param>
    /// <param name="data">The UTF-8 JSON of <c>d</c>, already validated: written into the frames as is.</param>
    /// <param name="guildId">The guild that routes the event, or <see langword="null"/> for shard 0.</param>
    /// <exception cref="InvalidOperationException">No live session covers the shard; or translating a change failed earlier.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Dispatch(string eventName, ReadOnlySpan<byte> data, ulong? guildId)
    {
        lock (Gate)
        {
            PrepareCommandUnderLock();

            var live = _sessions.Values.Where(session => !session.Ended).ToList();
            var targets = live.FindAll(session => session.OwnsGuild(guildId));
            if (targets.Count == 0)
            {
                const string Advice =
                    "Connect a client with CreateGatewayClient() (or CreateShardedGatewayClient()), call StartAsync and await "
                    + "discord.Gateway.WaitForReadyAsync(client) before dispatching the event.";
                if (live.Count == 0)
                {
                    throw new InvalidOperationException($"No gateway client has a session to receive the event {eventName}. {Advice}");
                }

                var shard = guildId is { } id ? $"the shard of the guild {id}" : "shard 0, which receives the events without guild";
                throw new InvalidOperationException(
                    $"No gateway client covers {shard}, for the event {eventName}: the connected shards are {DescribeShards(live)}. {Advice}"
                );
            }

            foreach (var session in targets)
            {
                if (EventIntents.Allows(eventName, inGuild: guildId is not null, session.Intents))
                {
                    DispatchUnderLock(session, eventName, data);
                }
            }
        }
    }

    /// <summary>
    /// What every test command does first: refuses a disposed fake, pumps, so that what the test committed before the command is dispatched before
    /// it, and rethrows a failure of the pump. Call under the Gateway lock.
    /// </summary>
    private void PrepareCommandUnderLock()
    {
        ThrowIfDisposedUnderLock();
        PumpUnderLock();
        SignalUnderLock();
        ThrowIfPumpFailedUnderLock();
    }

    private static string DescribeShards(IEnumerable<FakeGatewaySession> sessions) =>
        string.Join(", ", sessions.Select(session => $"{session.ShardId} of {session.ShardCount}").Distinct());

    // ----- Facts ----------------------------------------------------------------------------

    private void EnsureSubscribedUnderLock()
    {
        if (_subscription is not null)
        {
            return;
        }

        var subscription = _state.SubscribeGateway();
        _subscription = subscription;
        foreach (var guild in subscription.Initial.BotGuilds)
        {
            _botGuilds.Add(guild.Guild.Id);
        }

        _ = Task.Run(() => PumpLoopAsync(subscription));
    }

    /// <summary>
    /// The background pump. It is also the one place that unsubscribes after a failure of the pump, wherever the failure
    /// happened (here, or in a barrier or a handshake that pumped): a failed pump leaves facts unread, so the next
    /// <c>WaitToReadAsync</c> returns at once, or at the next commit, and the loop then leaves and disposes the subscription
    /// outside the Gateway lock (unsubscribing takes the state lock). The field <c>_subscription</c> stays set, so that no
    /// later IDENTIFY subscribes again; <c>Close</c> disposing it a second time does nothing.
    /// </summary>
    private async Task PumpLoopAsync(ChangeSubscription subscription)
    {
        try
        {
            while (await subscription.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                lock (Gate)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    if (_pumpFailure is not null)
                    {
                        break;
                    }

                    PumpUnderLock();
                    SignalUnderLock();
                    if (_pumpFailure is not null)
                    {
                        break;
                    }
                }
            }
        }
        catch (Exception exception) when (exception is ObjectDisposedException or ChannelClosedException)
        {
            // The fake was disposed while the pump waited: nothing is left to deliver.
            return;
        }
        catch (Exception exception)
        {
            // Nobody observes this task: keep the failure, fail the pending barriers, and rethrow it from the next barrier.
            lock (Gate)
            {
                FailPumpUnderLock(exception);
            }
        }

        // The pump failed, or the channel completed: stop the state from filling a channel nobody reads any more.
        subscription.Dispose();
    }

    /// <summary>
    /// Reads and processes every available fact, in order. Call under the Gateway lock. A fact whose processing throws stops
    /// the pump for good (<see cref="FailPumpUnderLock"/>): a skipped fact would make every later dispatch unreliable.
    /// </summary>
    private void PumpUnderLock()
    {
        if (_subscription is null || _pumpFailure is not null)
        {
            return;
        }

        while (_subscription.Reader.TryRead(out var change))
        {
            _factsRead++;
            try
            {
                ProcessFactUnderLock(change);
            }
            catch (Exception exception)
            {
                FailPumpUnderLock(exception);
                return;
            }
        }

        foreach (var waiter in _waiters.ToArray())
        {
            if (_factsRead - waiter.StartFacts > MaxFactsPerFlush)
            {
                _waiters.Remove(waiter);
                waiter.Fail(
                    new InvalidOperationException(
                        $"The Gateway does not settle: more than {MaxFactsPerFlush} state changes were committed during one FlushAsync. "
                            + "A handler may be reacting to its own events."
                    )
                );
            }
        }
    }

    private void ProcessFactUnderLock(StateChange change)
    {
        // 1. Membership, before and after the fact; never re-read from the state.
        var membershipGuild = MembershipGuildOf(change);
        var wasMember = membershipGuild is { } before && _botGuilds.Contains(before);
        ApplyMembership(change);
        var isMember = membershipGuild is { } after && _botGuilds.Contains(after);

        // 2. Translation.
        var dispatches = _translate(change);
        if (dispatches.Count == 0)
        {
            return;
        }

        // 3. Per session: bound, membership, shard, intents (EventIntents), then the session's shape of d (GUILD_PRESENCES, MESSAGE_CONTENT).
        foreach (var dispatch in dispatches)
        {
            var member =
                dispatch.IgnoresMembership
                || dispatch.GuildId is not { } guildId
                || (guildId == membershipGuild ? wasMember || isMember : _botGuilds.Contains(guildId));
            if (!member)
            {
                continue;
            }

            Dictionary<GatewaySessionShape, ReadOnlyMemory<byte>>? shaped = null;
            foreach (var session in _sessions.Values)
            {
                if (
                    session.Ended
                    || change.Number <= session.Bound
                    || !session.OwnsGuild(dispatch.GuildId)
                    || !EventIntents.Allows(dispatch, session.Intents)
                )
                {
                    continue;
                }

                var data = dispatch.Data;
                if (dispatch.Shape is not null)
                {
                    shaped ??= [];
                    if (!shaped.TryGetValue(session.Shape, out data))
                    {
                        data = dispatch.DataFor(session.Shape);
                        shaped.Add(session.Shape, data);
                    }
                }

                DispatchUnderLock(session, dispatch.EventName, data.Span, dispatch.InteractionId);
            }
        }
    }

    /// <summary>
    /// Records a failure of the pump, which stops for good, and fails every pending barrier with it. Call under the Gateway
    /// lock. Later barriers rethrow it (<see cref="ThrowIfPumpFailedUnderLock"/>).
    /// </summary>
    private void FailPumpUnderLock(Exception exception)
    {
        _pumpFailure ??= exception;
        foreach (var waiter in _waiters)
        {
            waiter.Fail(CreatePumpFailure());
        }

        _waiters.Clear();
    }

    private void ThrowIfPumpFailedUnderLock()
    {
        if (_pumpFailure is not null)
        {
            throw CreatePumpFailure();
        }
    }

    private InvalidOperationException CreatePumpFailure() =>
        new(
            "The fake Gateway stopped: translating a state change threw. This is a bug of the fake; no further dispatch is delivered.",
            _pumpFailure
        );

    private ulong? MembershipGuildOf(StateChange change) =>
        change switch
        {
            GuildCreated created => created.Guild.Id,
            BotJoinedGuild joined => joined.Guild.Guild.Id,
            MemberAdded added when added.Member.UserId == _botId => added.Member.GuildId,
            MemberRemoved removed when removed.Member.UserId == _botId => removed.Member.GuildId,
            _ => null,
        };

    private void ApplyMembership(StateChange change)
    {
        switch (change)
        {
            case GuildCreated { BotMember: not null } created:
                _botGuilds.Add(created.Guild.Id);
                break;
            case MemberAdded added when added.Member.UserId == _botId:
                _botGuilds.Add(added.Member.GuildId);
                break;
            case BotJoinedGuild joined:
                _botGuilds.Add(joined.Guild.Guild.Id);
                break;
            case MemberRemoved removed when removed.Member.UserId == _botId:
                _botGuilds.Remove(removed.Member.GuildId);
                break;
        }
    }

    // ----- Barriers -------------------------------------------------------------------------

    /// <summary>Waits until the Gateway is idle (ADR 0009, § 7).</summary>
    /// <param name="cancellationToken">The test's token; on cancellation the exception lists what was not idle.</param>
    /// <returns>A task that completes when the Gateway is idle.</returns>
    public Task FlushAsync(CancellationToken cancellationToken)
    {
        FlushWaiter waiter;
        lock (Gate)
        {
            ThrowIfDisposedUnderLock();
            PumpUnderLock();
            ThrowIfPumpFailedUnderLock();
            if (DescribeBusyUnderLock() is not { } busy)
            {
                _closeMarkAtIdle = _closes.Count;
                return Task.CompletedTask;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    $"FlushAsync was canceled before the Gateway became idle. Not idle: {busy}.",
                    cancellationToken
                );
            }

            waiter = new FlushWaiter(_factsRead);
            _waiters.Add(waiter);
        }

        if (cancellationToken.CanBeCanceled)
        {
            // Registered outside the lock: an already canceled token runs the callback inline, and it takes the lock.
            var registration = cancellationToken.UnsafeRegister(
                static (state, token) =>
                {
                    var (server, w) = ((FakeGatewayServer, FlushWaiter))state!;
                    server.CancelWaiter(w, token);
                },
                (this, waiter)
            );
            lock (Gate)
            {
                waiter.Attach(registration);
            }
        }

        return waiter.Task;
    }

    /// <summary>Gets the number of closes the fake has sent; a mark for <see cref="DescribeClosesSince"/>.</summary>
    /// <returns>The mark of the last idle state.</returns>
    public int CloseMarkAtIdle()
    {
        lock (Gate)
        {
            return _closeMarkAtIdle;
        }
    }

    /// <summary>Lists the closes sent since a mark, such as <c>4014 Disallowed intent(s)</c>.</summary>
    /// <param name="mark">The mark.</param>
    /// <returns>The labels, in order.</returns>
    public IReadOnlyList<string> DescribeClosesSince(int mark)
    {
        lock (Gate)
        {
            return [.. _closes.Skip(mark).Select(GatewayCloseCodes.Label)];
        }
    }

    /// <summary>Tells whether a session ID designates a live, bound session of this fake.</summary>
    /// <param name="sessionId">The client's session ID.</param>
    /// <returns><see langword="true"/> when the session is ready.</returns>
    public bool IsSessionReady(string? sessionId)
    {
        lock (Gate)
        {
            return sessionId is not null && _sessions.TryGetValue(sessionId, out var session) && session.IsReady;
        }
    }

    /// <summary>
    /// Verifies that a ready session would receive an interaction now, before it is committed (ADR 0009, § 11): a session that is neither ended nor
    /// detached, on the shard of the guild (shard 0 without guild). No intent and no membership matter.
    /// </summary>
    /// <remarks>
    /// <para>
    /// « Ready » is what <see cref="IsSessionReady"/> tells <c>WaitForReadyAsync</c>, seen from the fake: true once IDENTIFY is accepted, even if
    /// the client has not read READY yet (the dispatch follows it in the queue), and false from the instant a close is queued, before the client
    /// reads it. The facts already committed are pumped first, so a Gateway that stopped is reported here rather than after the commit.
    /// </para>
    /// <para>
    /// The answer holds only under the Gateway lock, released on return: a session may still be lost before the commit that follows. The
    /// interaction then exists without being received, unless its detached session is resumed (the dispatch is retained and replayed).
    /// </para>
    /// </remarks>
    /// <param name="guildId">The guild of the interaction, or <see langword="null"/> in a DM or a group DM.</param>
    /// <exception cref="InvalidOperationException">No ready session covers the shard; or translating a change failed earlier.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void EnsureInteractionReceiver(ulong? guildId)
    {
        lock (Gate)
        {
            PrepareCommandUnderLock();

            var ready = _sessions.Values.Where(session => session.IsReady).ToList();
            if (ready.Exists(session => session.OwnsGuild(guildId)))
            {
                return;
            }

            const string Advice =
                "Connect a client with CreateGatewayClient() (or CreateShardedGatewayClient()), call StartAsync and await "
                + "discord.Gateway.WaitForReadyAsync(client) before dispatching the interaction.";
            if (ready.Count == 0)
            {
                throw new InvalidOperationException($"No gateway client is ready to receive the interaction. {Advice}");
            }

            var target = guildId is { } id
                ? $"the shard of the guild {id}"
                : "shard 0, which receives the interactions of private channels";
            throw new InvalidOperationException(
                $"No ready gateway client covers {target}: the ready shards are {DescribeShards(ready)}. {Advice}"
            );
        }
    }

    /// <summary>Re-evaluates the pending barriers after any change. Call under the Gateway lock.</summary>
    internal void SignalUnderLock()
    {
        if (_waiters.Count == 0 || DescribeBusyUnderLock() is not null)
        {
            return;
        }

        _closeMarkAtIdle = _closes.Count;
        foreach (var waiter in _waiters)
        {
            waiter.Complete();
        }

        _waiters.Clear();
    }

    private void CancelWaiter(FlushWaiter waiter, CancellationToken token)
    {
        lock (Gate)
        {
            if (!_waiters.Remove(waiter))
            {
                return;
            }

            var busy = DescribeBusyUnderLock();
            waiter.Fail(
                new OperationCanceledException(
                    $"FlushAsync was canceled before the Gateway became idle. Not idle: {busy ?? "nothing (it became idle at the same time)"}.",
                    token
                )
            );
        }
    }

    /// <summary>Describes what keeps the Gateway busy, or returns <see langword="null"/> when it is idle (conditions 1 to 5).</summary>
    private string? DescribeBusyUnderLock()
    {
        var reasons = new List<string>();

        // 1. Every committed fact is read (translation happens on read).
        if (_subscription is { } subscription && subscription.Reader.Count > 0)
        {
            reasons.Add($"{subscription.Reader.Count} state change(s) not yet translated");
        }

        foreach (var connection in _connections)
        {
            if (connection.CloseDelivered)
            {
                // The client read the close and has not dropped the connection yet: NetCord is still handling the disconnection.
                reasons.Add(
                    $"connection #{connection.Number}: close {GatewayCloseCodes.Label(connection.CloseStatus ?? 0)} read, the client has not released the connection"
                );
            }
            else if (connection.PendingFrames > 0)
            {
                // 2. Empty queue.
                reasons.Add($"connection #{connection.Number}: {connection.PendingFrames} frame(s) not read");
            }
            else if (!connection.ReaderWaiting)
            {
                // 3. The client came back to wait in ReceiveAsync: it has processed what it read.
                reasons.Add($"connection #{connection.Number}: the client has not come back to read");
            }
            else if (connection.Session is null && !connection.Dispossessed)
            {
                // 4. No handshake in progress. The client of a dispossessed connection knows nothing of the transfer and will send nothing.
                reasons.Add($"connection #{connection.Number}: handshake in progress (no IDENTIFY or RESUME accepted)");
            }
        }

        // 5. No reconnection due.
        foreach (var provider in _providers)
        {
            if (provider.ExpectedReconnect is { } expected)
            {
                reasons.Add($"reconnection expected after {expected.Cause} on connection #{expected.AfterConnection}");
            }
        }

        return reasons.Count == 0 ? null : string.Join("; ", reasons);
    }

    // ----- Lifetime -------------------------------------------------------------------------

    /// <summary>
    /// Closes the Gateway (ADR 0009, § 9): stops the pump, unsubscribes and cuts every connection without close, like a
    /// network failure. A pending <c>FlushAsync</c> throws <see cref="ObjectDisposedException"/>. Idempotent.
    /// </summary>
    public void Close()
    {
        ChangeSubscription? subscription;
        lock (Gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var connection in _connections)
            {
                connection.CutUnderLock();
            }

            _connections.Clear();
            foreach (var session in _sessions.Values)
            {
                session.End();
            }

            foreach (var waiter in _waiters)
            {
                waiter.Fail(new ObjectDisposedException(RestPipelineContext.DisposedObjectName));
            }

            _waiters.Clear();
            subscription = _subscription;
            _subscription = null;
        }

        // Outside the Gateway lock: unsubscribing takes the state lock.
        subscription?.Dispose();
    }

    /// <summary>
    /// A pending <c>FlushAsync</c>. Every member is called under the Gateway lock, so the registration attached after the
    /// waiter was queued is seen by whichever of <see cref="Complete"/> and <see cref="Fail"/> comes first; its completion
    /// runs continuations asynchronously.
    /// </summary>
    private sealed class FlushWaiter(long startFacts)
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private CancellationTokenRegistration _registration;

        public long StartFacts { get; } = startFacts;

        public Task Task => _completion.Task;

        public void Attach(CancellationTokenRegistration registration)
        {
            _registration = registration;
            if (_completion.Task.IsCompleted)
            {
                registration.Unregister();
            }
        }

        public void Complete()
        {
            _registration.Unregister();
            _completion.TrySetResult();
        }

        public void Fail(Exception exception)
        {
            _registration.Unregister();
            _completion.TrySetException(exception);
        }
    }
}

/// <summary>
/// The client a test command targets (ADR 0009, § 8), read from NetCord before the Gateway lock is taken: no call into NetCord happens under it.
/// </summary>
/// <param name="SessionId">The session the client names, or <see langword="null"/> when it never had one.</param>
/// <param name="Status">Its status, for the diagnostics only.</param>
internal sealed record GatewayCommandTarget(string? SessionId, WebSocketStatus Status);

/// <summary>Reads of client messages that never throw, whatever the JSON: an exception would leave through NetCord's send, which retries it.</summary>
internal static class GatewayJsonElementExtensions
{
    /// <summary>
    /// Finds a property like <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/> (the last one wins), skipping the names that
    /// cannot be read: the parser accepts a lone surrogate, but comparing the name throws.
    /// </summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the property exists.</returns>
    public static bool TryGetMember(this JsonElement element, string name, out JsonElement value)
    {
        try
        {
            return element.TryGetProperty(name, out value);
        }
        catch (InvalidOperationException) when (element.ValueKind == JsonValueKind.Object)
        {
            value = default;
            var found = false;
            foreach (var property in element.EnumerateObject())
            {
                try
                {
                    if (property.NameEquals(name))
                    {
                        value = property.Value;
                        found = true;
                    }
                }
                catch (InvalidOperationException)
                {
                    // An unreadable name is not the one looked for.
                }
            }

            return found;
        }
    }

    /// <summary>Reads a string, or <see langword="null"/> for any other kind and for a string that is not valid Unicode text.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The string, or <see langword="null"/>.</returns>
    public static string? GetStringOrNull(this JsonElement element)
    {
        try
        {
            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Reads a JSON number as an <see cref="int"/>, refusing any other kind.</summary>
    /// <param name="element">The element.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the element is an integer in range.</returns>
    public static bool TryGetInt32Strict(this JsonElement element, out int value)
    {
        value = 0;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}
