using System.Text;
using System.Text.RegularExpressions;
using Enx.NetCord.Testing.Tests.Architecture;

namespace Enx.NetCord.Testing.Probe.Tests.Architecture;

/// <summary>
/// ADR 0015 section 7.6: one file builds the real transports and the configuration sources, and nothing offline names them.
/// The test reads the sources (comments and string contents are blanked first) and never builds a transport itself.
/// </summary>
public sealed class LiveSessionIsolationTests
{
    private const string LiveFile = "tools/Enx.NetCord.Testing.Probe/Live/LiveSession.cs";
    private const string ProgramFile = "tools/Enx.NetCord.Testing.Probe/Program.cs";

    // Names of the real transports and of the configuration sources. Spelled in strings: the sanitizer blanks them here.
    private static readonly string[] RealTransportNames =
    [
        "HttpClient",
        "HttpClientHandler",
        "SocketsHttpHandler",
        "ClientWebSocket",
        "WebSocketConnectionProvider",
        "GatewayClient",
        "ShardedGatewayClient",
        "RestClient",
        "WebRequest",
        "HttpWebRequest",
        "WebClient",
        "TcpClient",
        "Socket",
        "SslStream",
        // Other ways to reach a network, a process or a type by name, which would sidestep the names above.
        "Type.GetType",
        "Activator",
        "Assembly.Load",
        "Process",
    ];

    private static readonly string[] ConfigurationSourceNames = ["ConfigurationBuilder", "AddUserSecrets", "AddEnvironmentVariables"];

    private static readonly string[] FactoryNames = ["LiveSession", "LiveConfigurationStore"];

    [Fact]
    public void ToolSources_RealTransportsAndConfigurationSources_AreNamedOnlyInTheFactoryFile()
    {
        var offenders = new List<string>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            if (file == LiveFile)
            {
                continue;
            }

            offenders.AddRange(Find(file, code, [.. RealTransportNames, .. ConfigurationSourceNames, "ReadKey"]));
        }

        Assert.True(offenders.Count == 0, "These names may only appear in " + LiveFile + ":\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void ToolSources_TheNetCordTokenAndRestHandlerTypes_AreNamedOnlyInTheFactoryFile()
    {
        var offenders = new List<string>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            if (file != LiveFile)
            {
                offenders.AddRange(
                    Find(file, code, ["BotToken", "RestRequestHandler", "UncompressedGatewayCompression", "ZLibGatewayCompression"])
                );
            }
        }

        Assert.True(offenders.Count == 0, "These names may only appear in " + LiveFile + ":\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void ToolSources_FactoryTypes_AreNamedOnlyByTheFactoryFileAndTheProgram()
    {
        var offenders = new List<string>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            if (file is LiveFile or ProgramFile)
            {
                continue;
            }

            offenders.AddRange(Find(file, code, FactoryNames));
        }

        Assert.True(
            offenders.Count == 0,
            "The factory types may only be named in the factory file and Program.cs:\n" + string.Join('\n', offenders)
        );
    }

    [Fact]
    public void TestProject_NamesNeitherARealTransportNorAConfigurationSourceNorTheFactory()
    {
        var offenders = new List<string>();
        foreach (var (file, code) in Sources("tests/Enx.NetCord.Testing.Probe.Tests"))
        {
            offenders.AddRange(Find(file, code, [.. RealTransportNames, .. ConfigurationSourceNames, .. FactoryNames]));
        }

        Assert.True(offenders.Count == 0, "The offline tests must not name these:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void ProjectFiles_DoNotAliasOrStaticallyImportAnythingNorNameARealTransport()
    {
        var offenders = new List<string>();
        foreach (var (file, text) in ProjectFiles())
        {
            // An MSBuild <Using ... Alias="..."> (or Static) would hide a type name from the source scan.
            if (Regex.IsMatch(text, @"<Using\b[^>]*\b(Alias|Static)\s*="))
            {
                offenders.Add($"{file}: a <Using> with Alias or Static");
            }

            foreach (var name in (string[])[.. RealTransportNames, .. ConfigurationSourceNames, .. FactoryNames])
            {
                if (Regex.IsMatch(text, @"\b" + Regex.Escape(name) + @"\b"))
                {
                    offenders.Add($"{file}: names {name}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Project files must not hide or name these:\n" + string.Join('\n', offenders));
    }

    [Fact]
    public void LiveSession_EachOfTheThreeEntryPoints_StartsWithTheGuardCall()
    {
        var code = Sources("tools/Enx.NetCord.Testing.Probe").Single(s => s.File == LiveFile).Code;

        var entries = Regex
            .Matches(code, @"\b(?<name>Load|Save|OpenAsync)\s*\([^)]*\)\s*\{\s*SessionGuard\s*\.\s*Require\(")
            .Select(m => m.Groups["name"].Value)
            .Order()
            .ToList();

        Assert.Equal(["Load", "OpenAsync", "Save"], entries);
    }

    [Fact]
    public void LiveSession_EveryEntryPoint_CallsTheGuardBeforeAnyTransportExists()
    {
        var code = Sources("tools/Enx.NetCord.Testing.Probe").Single(s => s.File == LiveFile).Code;

        Assert.Equal(3, Regex.Matches(code, @"SessionGuard\s*\.\s*Require\(").Count);
        var guard = code.IndexOf("SessionGuard.Require(", StringComparison.Ordinal);
        Assert.True(guard >= 0);
        foreach (
            var transport in new[]
            {
                "new SocketsHttpHandler",
                "new HttpClient",
                "ReadKey",
                "new ConfigurationBuilder",
                "new LiveGatewayTransports",
                "new GatewayClient(",
                "new ShardedGatewayClient(",
                "new WebSocketConnectionProvider(",
                "new BotToken(",
                "new RestClient(",
            }
        )
        {
            var at = code.IndexOf(transport, StringComparison.Ordinal);
            Assert.True(at < 0 || at > guard, $"'{transport}' appears before the first guard call");
        }

        // The raw socket is built by a field initializer (`ClientWebSocket _socket = new();`) or a `new ClientWebSocket(`.
        var socket = Regex.Match(code, @"ClientWebSocket\s+\w+\s*=\s*new\s*\(|new\s+(System\.Net\.WebSockets\.)?ClientWebSocket\s*\(");
        Assert.True(socket.Success, "the pattern of the raw socket construction no longer matches: update this test");
        Assert.True(socket.Index > guard, "the raw socket is built before the first guard call");
    }

    [Fact]
    public void ToolSources_TheGatewayTransports_AreImplementedOnlyByTheFactoryFile()
    {
        var implementers = new List<string>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            foreach (
                Match match in Regex.Matches(
                    code,
                    @"\b(class|record|struct)\s+(?<name>\w+)[^{;=]*:[^{;=]*\b(IProbeGatewayTransports|IRawSocket|IGatewayClientHandle)\b"
                )
            )
            {
                implementers.Add($"{file}: {match.Groups["name"].Value}");
            }
        }

        Assert.All(implementers, entry => Assert.StartsWith(LiveFile + ":", entry, StringComparison.Ordinal));
        Assert.Contains(implementers, entry => entry.EndsWith("LiveGatewayTransports", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolSources_TheNetCordRestClient_IsBuiltOnlyByTheFactoryFile()
    {
        var implementers = new List<string>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            foreach (
                Match match in Regex.Matches(
                    code,
                    @"\b(class|record|struct)\s+(?<name>\w+)[^{;=]*:[^{;=]*\b(IProbeNetCordRest|IProbeNetCordCalls)\b"
                )
            )
            {
                implementers.Add($"{file}: {match.Groups["name"].Value}");
            }
        }

        Assert.All(implementers, entry => Assert.StartsWith(LiveFile + ":", entry, StringComparison.Ordinal));
        Assert.Equal(2, implementers.Count);
    }

    [Fact]
    public void LiveSession_TheGatewayTransports_AreBuiltOnceAndOnlyWhereTheSessionIsOpened()
    {
        var code = Sources("tools/Enx.NetCord.Testing.Probe").Single(s => s.File == LiveFile).Code;

        Assert.Single(Regex.Matches(code, @"new\s+LiveGatewayTransports\s*\("));
        Assert.True(
            code.IndexOf("new LiveGatewayTransports", StringComparison.Ordinal)
                > code.IndexOf("SessionGuard.Require(", StringComparison.Ordinal)
        );
        Assert.Single(Regex.Matches(code, @"new\s+RawClientSocket\s*\("));
    }

    [Fact]
    public void ToolSources_TheCapturingTransport_WrapsAProviderItIsGiven_AndNeverBuildsOne()
    {
        var capturing = Sources("tools/Enx.NetCord.Testing.Probe")
            .Single(s => s.File.EndsWith("Gateways/CapturingWebSocket.cs", StringComparison.Ordinal))
            .Code;

        Assert.DoesNotContain("new WebSocketConnectionProvider", capturing, StringComparison.Ordinal);
        Assert.DoesNotContain("new ClientWebSocket", capturing, StringComparison.Ordinal);
        Assert.Contains("IWebSocketConnectionProvider inner", capturing, StringComparison.Ordinal);
    }

    /// <summary>
    /// MP-TEST-02: a wait that reads the version of a capture after testing its condition loses a change that lands in between. Only
    /// <c>WaitUntilAsync</c> (version, then condition) and <c>CollectWindowAsync</c> (version, then frames) may call the raw wait.
    /// </summary>
    [Fact]
    public void ToolSources_TheRawWaitOnACapture_IsCalledOnlyByWaitUntilAndTheWindowCollector()
    {
        var occurrences = new Dictionary<string, int>();
        foreach (var (file, code) in Sources("tools/Enx.NetCord.Testing.Probe"))
        {
            var count = Regex.Matches(code, @"\bWaitForChangeAsync\s*\(").Count;
            if (count > 0)
            {
                occurrences[file] = count;
            }
        }

        // HandleCapture: its declaration and the call of WaitUntilAsync. GatewaySession: the call of CollectWindowAsync, nothing else.
        Assert.Equal(
            [
                "tools/Enx.NetCord.Testing.Probe/Execution/GatewaySession.cs:1",
                "tools/Enx.NetCord.Testing.Probe/Gateways/HandleCapture.cs:2",
            ],
            occurrences.Select(entry => $"{entry.Key}:{entry.Value}").Order(StringComparer.Ordinal)
        );

        var capture = Sources("tools/Enx.NetCord.Testing.Probe")
            .Single(s => s.File.EndsWith("Gateways/HandleCapture.cs", StringComparison.Ordinal))
            .Code;
        var until = capture.IndexOf("Task<bool> WaitUntilAsync(", StringComparison.Ordinal);
        var declaration = capture.IndexOf("Task WaitForChangeAsync(", StringComparison.Ordinal);
        var call = capture.IndexOf("WaitForChangeAsync(version", StringComparison.Ordinal);
        Assert.True(
            until >= 0 && until < call && call < declaration,
            "the call of the raw wait must be the one of WaitUntilAsync, reading the version it took first"
        );

        var session = Sources("tools/Enx.NetCord.Testing.Probe")
            .Single(s => s.File.EndsWith("Execution/GatewaySession.cs", StringComparison.Ordinal))
            .Code;
        var collector = session.IndexOf("Task<List<CapturedFrame>> CollectWindowAsync(", StringComparison.Ordinal);
        var rawWait = session.IndexOf("WaitForChangeAsync(version", StringComparison.Ordinal);
        Assert.True(
            collector >= 0 && collector < rawWait,
            "the only other call must be in CollectWindowAsync, with a version read before the frames"
        );
        Assert.True(
            session.IndexOf("var version = capture.Version;", collector, StringComparison.Ordinal) is var read
                && read > collector
                && read < rawWait
        );
    }

    [Fact]
    public void LiveSession_Source_ChecksTheOpenCodeVariableAndTheRedirectedInputThroughTheGuard()
    {
        var code = Sources("tools/Enx.NetCord.Testing.Probe").Single(s => s.File == LiveFile).Code;

        Assert.Contains("Console.IsInputRedirected", code);
        Assert.Contains("Environment.GetEnvironmentVariable", code);
    }

    [Fact]
    public void SessionGuard_Source_NamesTheOpenCodeVariable()
    {
        var path = Path.Combine(Root, "tools/Enx.NetCord.Testing.Probe/Live/SessionGuard.cs");

        Assert.Contains("OPENCODE_SESSION_ID", File.ReadAllText(path));
    }

    private static string Root { get; } = RestIsolationScanner.FindRepositoryRoot();

    private static List<(string File, string Code)> Sources(string directory)
    {
        var folder = Path.Combine(Root, directory);
        var result = new List<(string, string)>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if (relative.Split('/').Any(segment => segment is "bin" or "obj"))
            {
                continue;
            }

            result.Add((relative, RestIsolationScanner.Sanitize(File.ReadAllText(path, Encoding.UTF8))));
        }

        Assert.NotEmpty(result);
        return result;
    }

    /// <summary>Every MSBuild file that can inject usings, references or sources into the tool or its tests.</summary>
    private static List<(string File, string Text)> ProjectFiles()
    {
        var result = new List<(string, string)>();
        var roots = new[] { "tools/Enx.NetCord.Testing.Probe", "tests/Enx.NetCord.Testing.Probe.Tests" };
        var files = roots
            .SelectMany(root => Directory.EnumerateFiles(Path.Combine(Root, root), "*.*", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, "tests"), "*.props"))
            .Concat(Directory.EnumerateFiles(Root, "Directory.*"))
            .Where(path => Path.GetExtension(path) is ".csproj" or ".props" or ".targets")
            .Distinct()
            .Order(StringComparer.Ordinal);
        foreach (var path in files)
        {
            var relative = Path.GetRelativePath(Root, path).Replace('\\', '/');
            if (relative.Split('/').Any(segment => segment is "bin" or "obj"))
            {
                continue;
            }

            result.Add((relative, File.ReadAllText(path, Encoding.UTF8)));
        }

        Assert.Contains(result, f => f.Item1.EndsWith("Enx.NetCord.Testing.Probe.csproj", StringComparison.Ordinal));
        return result;
    }

    private static IEnumerable<string> Find(string file, string code, IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            foreach (Match match in Regex.Matches(code, @"\b" + Regex.Escape(name) + @"\b"))
            {
                var line = code.AsSpan(0, match.Index).Count('\n') + 1;
                yield return $"{file}:{line} names {name}";
            }
        }
    }
}
