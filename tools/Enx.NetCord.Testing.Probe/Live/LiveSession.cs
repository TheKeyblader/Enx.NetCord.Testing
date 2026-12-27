// The single factory of real transports (ADR 0015 section 7.6). This is the only file that names the HTTP client, the
// WebSocket types, the NetCord clients and the configuration sources; an architecture test reads the sources to keep it so.
// Every entry point first calls SessionGuard.Require, so that no real transport exists outside an interactive terminal
// that is not an OpenCode agent shell.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;
using NetCord;
using NetCord.Gateway;
using NetCord.Gateway.Compression;
using NetCord.Gateway.WebSockets;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Probe.Live;

/// <summary>Reads and writes the IDs: the user-secrets file and the <c>ENX_PROBE_*</c> variables. Never a token.</summary>
internal sealed class LiveConfigurationStore : IConfigurationStore
{
    private const string EnvironmentPrefix = "ENX_PROBE_";

    /// <inheritdoc />
    public ProbeConfiguration Load()
    {
        SessionGuard.Require(Environment.GetEnvironmentVariable, Console.IsInputRedirected);
        var root = new ConfigurationBuilder()
            .AddUserSecrets(typeof(LiveSession).Assembly, optional: true)
            .AddEnvironmentVariables(EnvironmentPrefix)
            .Build();
        return ProbeConfiguration.FromPairs(root.AsEnumerable().Where(pair => pair.Value is not null));
    }

    /// <inheritdoc />
    public void Save(IReadOnlyDictionary<string, string> values)
    {
        SessionGuard.Require(Environment.GetEnvironmentVariable, Console.IsInputRedirected);
        var path = SecretsPath();
        var document = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
        foreach (var (key, value) in values)
        {
            document[key] = value;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string SecretsPath()
    {
        var id = typeof(LiveSession).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()?.UserSecretsId
            ?? throw new InvalidOperationException("The tool has no UserSecretsId.");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return OperatingSystem.IsWindows()
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft",
                "UserSecrets",
                id,
                "secrets.json"
            )
            : Path.Combine(home, ".microsoft", "usersecrets", id, "secrets.json");
    }
}

/// <summary>
/// A live session: the configuration, the token typed without echo, and the REST transport built around the guarded
/// handler. The token lives in memory only and is registered for masking the moment it is typed.
/// </summary>
internal sealed class LiveSession : IProbeSession
{
    private readonly HttpClient _client;

    private LiveSession(
        ProbeConfiguration configuration,
        IProbeRestTransport rest,
        RestRuntime runtime,
        HttpClient client,
        IProbeGatewayTransports gateway
    )
    {
        Configuration = configuration;
        Rest = rest;
        Runtime = runtime;
        _client = client;
        Gateway = gateway;
    }

    /// <inheritdoc />
    public ProbeConfiguration Configuration { get; }

    /// <inheritdoc />
    public IProbeRestTransport Rest { get; }

    /// <inheritdoc />
    public RestRuntime Runtime { get; }

    /// <inheritdoc />
    public IProbeGatewayTransports? Gateway { get; }

    /// <inheritdoc />
    public IProbeNetCordRest? NetCordRest { get; } = new LiveNetCordRest();

    /// <summary>
    /// Opens a session: refuses in an agent shell or with a redirected input, reads the configuration (refusing a token key),
    /// asks for the token, and builds the transports. Without a typed token, no transport exists.
    /// </summary>
    public static Task<IProbeSession> OpenAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        SessionGuard.Require(Environment.GetEnvironmentVariable, Console.IsInputRedirected);
        cancellationToken.ThrowIfCancellationRequested();

        var configuration = new LiveConfigurationStore().Load();
        var botToken = ReadSecret("Bot token (typed, not echoed, never stored): ");
        var secondToken = request.NeedsSecondBot ? ReadSecret("Second bot token (typed, not echoed, never stored): ") : null;

        var redactor = new Redactor();
        var credentials = new ProbeCredentials(redactor, botToken, secondToken);
        var policy = TargetPolicy.From(configuration);
        var version = typeof(LiveSession).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var runtime = new RestRuntime(redactor, credentials, policy, $"DiscordBot ({configuration.UserAgentUrl}, {version})");

        var socketHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        var client = new HttpClient(new ProbeHttpHandler(socketHandler, runtime, TimeProvider.System), disposeHandler: true)
        {
            // No client timeout: it would also cover the waits for a 429 and the pacing. Each attempt has its own (RestRuntime.AttemptTimeout).
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
        return Task.FromResult<IProbeSession>(
            new LiveSession(configuration, new HandlerRestTransport(client), runtime, client, new LiveGatewayTransports(botToken))
        );
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The real Gateway transports (ADR 0015 section 3), built only after the session guard ran: NetCord clients whose provider is the
    /// capturing decorator of NetCord's own, and the BCL WebSocket of the raw route. They hold the bot token to build the clients;
    /// it is never written anywhere.
    /// </summary>
    private sealed class LiveGatewayTransports(string botToken) : IProbeGatewayTransports
    {
        public IGatewayClientHandle CreateClient(GatewayClientSpec spec, HandleCapture capture)
        {
            var token = new BotToken(botToken);
            var logger = new HandleLogger(capture);
            var rest = new RestClientConfiguration { RequestHandler = new RefusingRestRequestHandler() };
            var uncompressed = spec.Compression == GatewayCompressionMode.Uncompressed;

            IWebSocketConnectionProvider Provider(int shard) =>
                new CapturingWebSocketConnectionProvider(new WebSocketConnectionProvider(), capture, shard, logReceived: uncompressed);

            IGatewayCompression Compression(int shard) =>
                uncompressed
                    ? new UncompressedGatewayCompression()
                    : new CapturingGatewayCompression(new ZLibGatewayCompression(), capture, shard);

            if (spec.Shards == 1)
            {
                return new SingleClient(
                    new GatewayClient(
                        token,
                        new GatewayClientConfiguration
                        {
                            Intents = spec.Intents,
                            WebSocketConnectionProvider = Provider(0),
                            Compression = Compression(0),
                            RestClientConfiguration = rest,
                            Logger = logger,
                        }
                    )
                );
            }

            return new ShardedClient(
                new ShardedGatewayClient(
                    token,
                    new ShardedGatewayClientConfiguration
                    {
                        TotalShardCount = spec.Shards,
                        MaxConcurrency = spec.MaxConcurrency,
                        IntentsFactory = _ => spec.Intents,
                        WebSocketConnectionProviderFactory = shard => Provider(shard.Id),
                        CompressionFactory = shard => Compression(shard.Id),
                        RestClientConfiguration = rest,
                        LoggerFactory = _ => logger,
                    }
                )
            );
        }

        public IRawSocket CreateRawSocket() => new RawClientSocket();
    }

    /// <summary>
    /// NetCord's REST client for the calls a step makes through NetCord: it has no token and no transport of its own, only the handler
    /// it is given, which goes through the probe transport.
    /// </summary>
    private sealed class LiveNetCordRest : IProbeNetCordRest
    {
        public IProbeNetCordCalls Create(IRestRequestHandler handler) =>
            new LiveNetCordCalls(new RestClient(new RestClientConfiguration { RequestHandler = handler }));
    }

    private sealed class LiveNetCordCalls(RestClient client) : IProbeNetCordCalls
    {
        public Task<InteractionCallbackResponse?> SendInteractionResponseAsync(
            ulong interactionId,
            string interactionToken,
            InteractionCallbackProperties callback,
            bool withResponse,
            CancellationToken cancellationToken
        ) =>
            client.SendInteractionResponseAsync(
                interactionId,
                interactionToken,
                callback,
                withResponse,
                cancellationToken: cancellationToken
            );

        public void Dispose() => client.Dispose();
    }

    private sealed class SingleClient(GatewayClient client) : IGatewayClientHandle
    {
        public ValueTask StartAsync(CancellationToken cancellationToken) => client.StartAsync(cancellationToken: cancellationToken);

        public ValueTask CloseAsync(CancellationToken cancellationToken) => client.CloseAsync(cancellationToken: cancellationToken);

        public ValueTask DisposeAsync()
        {
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ShardedClient(ShardedGatewayClient client) : IGatewayClientHandle
    {
        public ValueTask StartAsync(CancellationToken cancellationToken) => client.StartAsync(cancellationToken: cancellationToken);

        public ValueTask CloseAsync(CancellationToken cancellationToken) => client.CloseAsync(cancellationToken: cancellationToken);

        public ValueTask DisposeAsync()
        {
            client.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>The BCL WebSocket behind <see cref="IRawSocket"/>: text frames are reassembled, a closing is reported with its code.</summary>
    private sealed class RawClientSocket : IRawSocket
    {
        private readonly System.Net.WebSockets.ClientWebSocket _socket = new();
        private readonly byte[] _buffer = new byte[16 * 1024];

        public Task OpenAsync(Uri uri, CancellationToken cancellationToken) => _socket.ConnectAsync(uri, cancellationToken);

        public Task SendTextAsync(string text, CancellationToken cancellationToken) =>
            SendAsync(text, System.Net.WebSockets.WebSocketMessageType.Text, cancellationToken);

        public Task SendBinaryAsync(string text, CancellationToken cancellationToken) =>
            SendAsync(text, System.Net.WebSockets.WebSocketMessageType.Binary, cancellationToken);

        private async Task SendAsync(string text, System.Net.WebSockets.WebSocketMessageType type, CancellationToken cancellationToken) =>
            await _socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(text), type, true, cancellationToken).ConfigureAwait(false);

        public async Task<RawSocketMessage> ReceiveAsync(CancellationToken cancellationToken)
        {
            using var message = new MemoryStream();
            while (true)
            {
                var result = await _socket.ReceiveAsync(_buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == System.Net.WebSockets.WebSocketMessageType.Close)
                {
                    return new RawSocketMessage(true, null, (int?)_socket.CloseStatus, _socket.CloseStatusDescription);
                }

                message.Write(_buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return new RawSocketMessage(
                        false,
                        System.Text.Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length),
                        null,
                        null
                    );
                }
            }
        }

        public Task CloseAsync(int code, string? description, CancellationToken cancellationToken) =>
            _socket.CloseOutputAsync((System.Net.WebSockets.WebSocketCloseStatus)code, description, cancellationToken);

        public void Abort() => _socket.Abort();

        public ValueTask DisposeAsync()
        {
            _socket.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static string ReadSecret(string prompt)
    {
        Console.Write(prompt);
        var buffer = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        var token = buffer.ToString().Trim();
        if (token.Length < 20 || token.Any(char.IsWhiteSpace))
        {
            throw new ProbeRefusalException("that does not look like a token: nothing was sent.");
        }

        return token;
    }
}
