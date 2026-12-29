using System.Globalization;
using System.Text;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Interactions.Http;
using Enx.NetCord.Testing.Rest;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Hosts one isolated in-memory Discord for a test.</summary>
/// <remarks>
/// Each fake owns its state, ID reservations, transports and journal; two fakes never share an object.
/// Dispose it after the requests of the test have completed.
/// </remarks>
public sealed class FakeDiscord : IAsyncDisposable
{
    private const string BotUsername = "FakeBot";
    private const string SyntheticTokenSuffix = ".fake.test";

    /// <summary>The largest heartbeat interval a .NET periodic timer accepts, in milliseconds.</summary>
    private const double MaxHeartbeatIntervalMilliseconds = 4_294_967_294;

    private readonly RestPipelineContext _context;
    private readonly FakeGatewayServer _gateway;
    private int _disposed;

    private FakeDiscord(
        FakeDiscordState state,
        RestJournal journal,
        RestPipelineContext context,
        FakeGatewayServer gateway,
        BotToken token,
        ulong applicationId
    )
    {
        State = state;
        ApplicationId = applicationId;
        Journal = journal;
        _context = context;
        _gateway = gateway;
        Token = token;
        SigningKey = InteractionSigningKey.ForApplication(applicationId);
        Seed = new DiscordSeed(this);
        Rest = new FakeDiscordRest(context.Interceptions);
        Recorded = new DiscordRecording(this, journal, context.Routes, gateway.Frames);
        Interactions = new FakeDiscordInteractions(this);
        Messages = new FakeDiscordMessages(this);
        Gateway = new FakeDiscordGateway(gateway, token);
    }

    /// <summary>Gets the ID shared by the bot user and its application.</summary>
    /// <remarks>Remains readable after the fake has been disposed.</remarks>
    public ulong ApplicationId { get; }

    /// <summary>Gets the token the bot authenticates with; a client built with this instance belongs to this fake.</summary>
    /// <remarks>
    /// <para>
    /// The same instance every time, the one the clients created by this fake carry. It is only needed to build a client yourself, with
    /// <see cref="CreateRestClientConfiguration"/>, <see cref="CreateGatewayClientConfiguration"/> or
    /// <see cref="CreateShardedGatewayClientConfiguration"/>.
    /// </para>
    /// <para>
    /// A gateway client is recognized by this instance, not by its text: one built with another token of the same text identifies, but
    /// <see cref="FakeDiscordGateway.WaitForReadyAsync(GatewayClient, CancellationToken)"/> and the commands that target a client refuse it with
    /// an <see cref="ArgumentException"/>. Remains readable after the fake has been disposed.
    /// </para>
    /// <para>
    /// Use it with the configurations of the same fake: the fake cannot detect a mix. Two default fakes have tokens of the same text, so a client
    /// built with the token of one and the configuration of the other connects to the other, and the first may take it for its own.
    /// </para>
    /// </remarks>
    public IEntityToken Token { get; }

    /// <summary>Gets the hex-encoded Ed25519 public key that verifies the HTTP interactions signed by this fake.</summary>
    /// <remarks>
    /// 64 lowercase hexadecimal characters, as the developer portal shows the key of an application: give it to the bot in place of its own. It is
    /// derived from <see cref="ApplicationId"/>, without randomness, so two fakes of the same application have the same key. Remains readable after
    /// the fake has been disposed.
    /// </remarks>
    public string PublicKey => SigningKey.PublicKey;

    /// <summary>Gets the fixture builder bound to this fake.</summary>
    public DiscordSeed Seed { get; }

    /// <summary>Gets the REST controls bound to this fake.</summary>
    public FakeDiscordRest Rest { get; }

    /// <summary>Gets the observations collected by this fake.</summary>
    public DiscordRecording Recorded { get; }

    /// <summary>Gets the interaction controls bound to this fake.</summary>
    public FakeDiscordInteractions Interactions { get; }

    /// <summary>Gets the reader of the messages of a channel, as a user would see them.</summary>
    public FakeDiscordMessages Messages { get; }

    /// <summary>Gets the Gateway of this fake: its barriers, and the commands that disconnect a client or invalidate its session.</summary>
    public FakeDiscordGateway Gateway { get; }

    /// <summary>Gets the state shared by every transport of this fake.</summary>
    internal FakeDiscordState State { get; }

    /// <summary>Gets the journal of terminal REST attempts.</summary>
    internal RestJournal Journal { get; }

    /// <summary>Gets the in-memory Gateway server.</summary>
    internal FakeGatewayServer GatewayServer => _gateway;

    /// <summary>Gets the configuration shared by the REST clients of this fake.</summary>
    internal RestPipelineContext RestContext => _context;

    /// <summary>Gets the key pair that signs the HTTP interactions of this fake; computed at its first use.</summary>
    internal InteractionSigningKey SigningKey { get; }

    /// <summary>Creates a fake with the supplied options or deterministic defaults.</summary>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>A new, isolated fake.</returns>
    /// <exception cref="ArgumentException">
    /// The token is rejected by <c>NetCord.BotToken</c>, encodes a zero ID, or disagrees with <see cref="FakeDiscordOptions.ApplicationId"/>;
    /// or <see cref="FakeDiscordOptions.PrivilegedIntents"/> contains a bit that is not a privileged intent.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The application ID is zero, the unimplemented-route mode is undefined, or <see cref="FakeDiscordOptions.GatewayHeartbeatInterval"/>
    /// is outside 1 ms to 4 294 967 294 ms.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The bot ID cannot be allocated: <see cref="FakeDiscordOptions.TimeProvider"/> reads a date that no snowflake can encode (before
    /// 2015-01-01), or the snowflake generator violates its contract.
    /// </exception>
    public static FakeDiscord Create(FakeDiscordOptions? options = null) => Create(options, RouteTable.Default);

    /// <summary>Creates a fake over an explicit route table (tests register handlers that no real endpoint provides yet).</summary>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="routes">The route table.</param>
    /// <returns>A new, isolated fake.</returns>
    internal static FakeDiscord Create(FakeDiscordOptions? options, RouteTable routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        options ??= new FakeDiscordOptions();

        if (!Enum.IsDefined(options.UnimplementedRoutes))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.UnimplementedRoutes,
                "The unimplemented-route mode is not a defined value."
            );
        }

        if ((options.PrivilegedIntents & ~GatewayIntentRules.Privileged) != 0)
        {
            throw new ArgumentException(
                $"PrivilegedIntents may only contain GuildUsers, GuildPresences and MessageContent; it was {options.PrivilegedIntents}.",
                nameof(options)
            );
        }

        var heartbeat = options.GatewayHeartbeatInterval.TotalMilliseconds;
        if (heartbeat < 1 || heartbeat > MaxHeartbeatIntervalMilliseconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                options.GatewayHeartbeatInterval,
                "GatewayHeartbeatInterval must be between 1 ms and 4 294 967 294 ms."
            );
        }

        var token = options.BotToken is { } raw ? new BotToken(raw) : null;
        var explicitId = ResolveExplicitId(options, token);

        var state = FakeDiscordState.Create(options);

        // One reservation for the pair: the user and the application share this ID (ADR 0004).
        var identity = state.CreateBotIdentity(new CreateBotIdentityInput(BotUsername, Id: explicitId));
        token ??= new BotToken(CreateSyntheticToken(identity.User.Id));

        var journal = new RestJournal();
        var context = new RestPipelineContext(
            routes,
            state,
            new BotIdentityResolver(token.RawToken, token.Id),
            options.UnimplementedRoutes,
            journal
        );
        var gateway = new FakeGatewayServer(
            state,
            token.RawToken,
            identity.User.Id,
            context.Hostname,
            options.GatewayHeartbeatInterval,
            options.PrivilegedIntents
        );
        return new FakeDiscord(state, journal, context, gateway, token, identity.User.Id);
    }

    /// <summary>Creates a caller-owned NetCord client authenticated against this fake.</summary>
    /// <remarks>
    /// Every client has its own in-memory handler and rate limit manager; they share this fake's state and journal.
    /// Disposing a client neither closes the fake nor affects another client.
    /// </remarks>
    /// <returns>A new <see cref="RestClient"/>; the caller disposes it.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public RestClient CreateRestClient() => new(Token, CreateRestClientConfiguration());

    /// <summary>Creates the configuration that connects one NetCord REST client to this fake, for a client you build yourself.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for NetCord's defaults. Its version, default request properties and logger are kept; the
    /// hostname, request handler and rate limit manager are replaced by the fake's. The configuration is not modified.
    /// </param>
    /// <remarks>
    /// Prefer <see cref="CreateRestClient"/>, unless something else builds the client, such as a host. Build the client with <see cref="Token"/>,
    /// or without token for an anonymous one. Use one configuration per client: disposing a client disposes the request handler it was given.
    /// Every call returns new instances.
    /// </remarks>
    /// <returns>A new <see cref="RestClientConfiguration"/>.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public RestClientConfiguration CreateRestClientConfiguration(RestClientConfiguration? configuration = null)
    {
        ThrowIfDisposed();
        return RestClientFactory.CreateConfiguration(_context, configuration);
    }

    /// <summary>Creates a client without token, for the routes that accept anonymous callers (tests only).</summary>
    /// <remarks>Wired like <see cref="CreateRestClient"/> (own in-memory handler and no-wait rate limit manager, this fake's state and journal), minus the <c>Authorization</c> header.</remarks>
    /// <returns>A new <see cref="RestClient"/>; the caller disposes it.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    internal RestClient CreateAnonymousRestClient() => new(CreateRestClientConfiguration());

    /// <summary>Creates a caller-owned NetCord gateway client connected to this fake's in-memory Gateway.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for NetCord's defaults. Intents, shard, presence, cache and
    /// the other settings of the bot are kept; the logger is wrapped: it still receives every call; the WebSocket provider, compression,
    /// hostname and REST transport are replaced by the fake's; the reconnect strategy, rate limiter and latency timer are kept when set,
    /// otherwise replaced by deterministic ones that never wait. The configuration is not modified.
    /// </param>
    /// <remarks>
    /// <para>
    /// Start it with <see cref="GatewayClient.StartAsync"/>, then await
    /// <see cref="FakeDiscordGateway.WaitForReadyAsync(GatewayClient, CancellationToken)"/>. Nothing reaches the network:
    /// every connection is in memory, with uncompressed JSON text frames.
    /// </para>
    /// <para>
    /// <see cref="GatewayClient.Rest"/> is wired like a client from <see cref="CreateRestClient"/>: its own in-memory
    /// handler and rate limit manager, the bot token, this fake's state and journal. Disposing the client also disposes its
    /// REST client, without closing the fake nor another client; its session stays resumable until the fake is disposed.
    /// Dispose the client before the fake: disposing the fake cuts the connection and makes later requests and
    /// <see cref="GatewayClient.StartAsync"/> through it throw <see cref="ObjectDisposedException"/>.
    /// </para>
    /// <para>
    /// Without explicit intents, NetCord requests <see cref="GatewayIntents.AllNonPrivileged"/>: as on Discord, the <c>Content</c> of a guild
    /// message from someone else is then empty, unless it mentions the bot. A bot that reads it requests
    /// <see cref="GatewayIntents.MessageContent"/> in <see cref="GatewayClientConfiguration.Intents"/>.
    /// </para>
    /// <para>
    /// The fake keeps voice states but has no voice server: it never sends <c>VOICE_SERVER_UPDATE</c> by itself. NetCord's
    /// <c>JoinVoiceChannelAsync</c> waits for that event: the method therefore puts the bot in the channel, then throws <see cref="TimeoutException"/>
    /// after its timeout, 5 real seconds by default. Use <see cref="GatewayClient.UpdateVoiceStateAsync"/> instead, pass
    /// <c>JoinVoiceChannelAsync</c> a <see cref="System.TimeProvider"/> that the test advances, or send the event with
    /// <see cref="FakeDiscordGateway.Dispatch"/>: the method then returns a voice client, which has no server to connect to.
    /// </para>
    /// </remarks>
    /// <returns>A new <see cref="GatewayClient"/>; the caller disposes it.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public GatewayClient CreateGatewayClient(GatewayClientConfiguration? configuration = null) =>
        new(Token, CreateGatewayClientConfiguration(configuration));

    /// <summary>Creates the configuration <see cref="CreateGatewayClient"/> gives its client, for a client you build yourself with <see cref="Token"/>.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for NetCord's defaults; kept and replaced as by <see cref="CreateGatewayClient"/>. The
    /// configuration is not modified.
    /// </param>
    /// <remarks>
    /// <para>
    /// Prefer <see cref="CreateGatewayClient"/>, unless something else builds the client, such as a host. The client is then the same: the barriers
    /// and the commands of <see cref="Gateway"/> accept it, provided it was built with the <see cref="Token"/> instance of this fake.
    /// </para>
    /// <para>
    /// Use one configuration per client: disposing a client disposes the compression and the REST handler it was given, and the fake follows the
    /// reconnections of one client per configuration. Every call returns new instances; a configuration that no client ever uses holds no barrier.
    /// </para>
    /// </remarks>
    /// <returns>A new <see cref="GatewayClientConfiguration"/>.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public GatewayClientConfiguration CreateGatewayClientConfiguration(GatewayClientConfiguration? configuration = null)
    {
        ThrowIfDisposed();
        return GatewayClientFactory.CreateConfiguration(_context, _gateway, configuration);
    }

    /// <summary>Creates a caller-owned NetCord sharded gateway client connected to this fake's in-memory Gateway.</summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for one shard. Rewired like <see cref="CreateGatewayClient"/>, per
    /// shard; the logger is wrapped: it still receives every call. Without <c>TotalShardCount</c> and <c>ShardRange</c> the client has
    /// one shard; without <c>MaxConcurrency</c>, every shard starts together. In both cases NetCord sends no
    /// <c>GET /gateway/bot</c>, so <see cref="Recorded"/> shows only the requests of the bot.
    /// </param>
    /// <remarks>
    /// <para>
    /// Start it with <see cref="ShardedGatewayClient.StartAsync"/>, then await
    /// <see cref="FakeDiscordGateway.WaitForReadyAsync(ShardedGatewayClient, CancellationToken)"/>. An explicit
    /// <c>MaxConcurrency</c> below the shard count makes NetCord wait five real seconds per bucket. Dispose the client before the fake.
    /// </para>
    /// <para>
    /// Without explicit intents, NetCord requests <see cref="GatewayIntents.AllNonPrivileged"/> on every shard: as on Discord, the
    /// <c>Content</c> of a guild message from someone else is then empty, unless it mentions the bot. A bot that reads it requests
    /// <see cref="GatewayIntents.MessageContent"/> in <see cref="ShardedGatewayClientConfiguration.IntentsFactory"/>.
    /// </para>
    /// </remarks>
    /// <returns>A new <see cref="ShardedGatewayClient"/>; the caller disposes it.</returns>
    /// <exception cref="InvalidOperationException">
    /// NetCord refuses the configuration, as in production: a <c>ShardRange</c> without <c>TotalShardCount</c> or outside it, or a shard count or
    /// a concurrency that is not positive.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ShardedGatewayClient CreateShardedGatewayClient(ShardedGatewayClientConfiguration? configuration = null) =>
        new(Token, CreateShardedGatewayClientConfiguration(configuration));

    /// <summary>
    /// Creates the configuration <see cref="CreateShardedGatewayClient"/> gives its client, for a client you build yourself with <see cref="Token"/>.
    /// </summary>
    /// <param name="configuration">
    /// The bot's configuration, or <see langword="null"/> for one shard; kept and replaced as by <see cref="CreateShardedGatewayClient"/>. The
    /// configuration is not modified.
    /// </param>
    /// <remarks>
    /// <para>
    /// Prefer <see cref="CreateShardedGatewayClient"/>, unless something else builds the client, such as a host. The barriers and the commands of
    /// <see cref="Gateway"/> accept the client and its shards, provided it was built with the <see cref="Token"/> instance of this fake.
    /// </para>
    /// <para>
    /// Use one configuration per client, which may be started several times. The factories belong together: for each shard, call that of the WebSocket
    /// provider before those of the reconnect strategy and of the logger, as NetCord does. A mistake in the shard counts is reported by the
    /// constructor of <see cref="ShardedGatewayClient"/>, not here.
    /// </para>
    /// </remarks>
    /// <returns>A new <see cref="ShardedGatewayClientConfiguration"/>.</returns>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public ShardedGatewayClientConfiguration CreateShardedGatewayClientConfiguration(
        ShardedGatewayClientConfiguration? configuration = null
    )
    {
        ThrowIfDisposed();
        return GatewayClientFactory.CreateShardedConfiguration(_context, _gateway, configuration);
    }

    /// <summary>Closes the fake and invalidates its transports and builders.</summary>
    /// <remarks>
    /// Idempotent. Later seeding, client creation, interception or request through an older client throws
    /// <see cref="ObjectDisposedException"/>. Gateway connections are cut without close, like a network failure; a pending
    /// <see cref="FakeDiscordGateway.FlushAsync"/> throws <see cref="ObjectDisposedException"/>.
    /// </remarks>
    /// <returns>A completed task.</returns>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _gateway.Close();
            _context.Close();
            Interactions.Close();
            Messages.Close();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Throws when the fake has been disposed.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    internal void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new ObjectDisposedException(RestPipelineContext.DisposedObjectName);
        }
    }

    private static ulong? ResolveExplicitId(FakeDiscordOptions options, BotToken? token)
    {
        if (token is not null)
        {
            if (token.Id == 0)
            {
                throw new ArgumentException("The bot token must encode a nonzero ID.", nameof(options));
            }

            if (options.ApplicationId is { } applicationId && applicationId != token.Id)
            {
                throw new ArgumentException(
                    $"ApplicationId {applicationId} disagrees with the ID {token.Id} encoded in the bot token.",
                    nameof(options)
                );
            }

            return token.Id;
        }

        if (options.ApplicationId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ApplicationId must be nonzero.");
        }

        return options.ApplicationId;
    }

    private static string CreateSyntheticToken(ulong id)
    {
        var digits = Encoding.ASCII.GetBytes(id.ToString(CultureInfo.InvariantCulture));
        return Convert.ToBase64String(digits).TrimEnd('=') + SyntheticTokenSuffix;
    }
}
