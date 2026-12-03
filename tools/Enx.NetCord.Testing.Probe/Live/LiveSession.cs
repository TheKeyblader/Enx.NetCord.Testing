// The single factory of real transports (ADR 0015 section 7.6). This is the only file that names the HTTP client, the
// WebSocket types, the NetCord clients and the configuration sources; an architecture test reads the sources to keep it so.
// Every entry point first calls SessionGuard.Require, so that no real transport exists outside an interactive terminal
// that is not an OpenCode agent shell.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.UserSecrets;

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
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "UserSecrets", id, "secrets.json")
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

    private LiveSession(ProbeConfiguration configuration, IProbeRestTransport rest, RestRuntime runtime, HttpClient client)
    {
        Configuration = configuration;
        Rest = rest;
        Runtime = runtime;
        _client = client;
    }

    /// <inheritdoc />
    public ProbeConfiguration Configuration { get; }

    /// <inheritdoc />
    public IProbeRestTransport Rest { get; }

    /// <inheritdoc />
    public RestRuntime Runtime { get; }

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
        return Task.FromResult<IProbeSession>(new LiveSession(configuration, new HandlerRestTransport(client), runtime, client));
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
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
