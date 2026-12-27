using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Cli;
using Enx.NetCord.Testing.Probe.Configuration;
using Enx.NetCord.Testing.Probe.Journal;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;
using Microsoft.Extensions.Time.Testing;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Snowflake-shaped IDs of the offline tests: they are not real accounts.</summary>
internal static class Ids
{
    public const string G1 = "100000000000000001";
    public const string G2 = "100000000000000002";
    public const string CH1 = "200000000000000001";
    public const string CH2 = "200000000000000002";
    public const string Operator = "300000000000000001";
    public const string Second = "300000000000000002";
    public const string OtherBot = "300000000000000003";
    public const string App = "400000000000000001";
    public const string Bot = "400000000000000002";
    public const string TempChannel = "500000000000000001";
    public const string Dm = "500000000000000002";
    public const string VoiceChannel = "500000000000000003";

    /// <summary>The configuration of the offline tests.</summary>
    public static ProbeConfiguration Configuration() =>
        ProbeConfiguration.FromPairs([
            new("ApplicationId", App),
            new("Guilds:G1", G1),
            new("Guilds:G2", G2),
            new("Channels:CH1", CH1),
            new("Channels:CH2", CH2),
            new("Users:Operator", Operator),
            new("Users:Second", Second),
        ]);

    /// <summary>The configuration of the offline tests, plus the other bot some scenarios need.</summary>
    public static ProbeConfiguration ConfigurationWithOtherBot() =>
        ProbeConfiguration.FromPairs([
            .. Configuration().Pairs.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)),
            new("Users:OtherBot", OtherBot),
        ]);
}

/// <summary>A token-shaped string for tests. It is synthetic: no account owns it.</summary>
internal static class FakeTokens
{
    /// <summary>A bot token: base64 of a decimal ID, a short segment and a long one.</summary>
    public static string Bot(string id = "1445001122334455667", string tail = "Gh3kQa-ZxyW1mN8pRt5uVb2cD9eFg1hJ4kL")
    {
        var first = Convert.ToBase64String(Encoding.ASCII.GetBytes(id)).TrimEnd('=');
        return $"{first}.Gh3kQa.{tail}";
    }

    /// <summary>An interaction token: the base64 of <c>interaction:</c> prefix, then random text.</summary>
    public static string Interaction(string suffix = "MTQ0NTAwMTEyMjMzNDQ1NTY2NzpBYmNEZWY") => "aW50ZXJhY3Rpb246" + suffix;
}

/// <summary>Collects journal lines in memory. A test may read it while the threads of the tool write (MP-TEST-05).</summary>
internal sealed class MemoryJournal
{
    private readonly ConcurrentText _writer = new() { NewLine = "\n" };

    public MemoryJournal(Redactor? redactor = null, TimeProvider? time = null)
    {
        Redactor = redactor ?? new Redactor();
        Writer = new JournalWriter(
            _writer,
            Redactor,
            time ?? new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero))
        );
    }

    public Redactor Redactor { get; }

    public JournalWriter Writer { get; }

    public string Text => _writer.ToString();

    public IReadOnlyList<JsonObject> Entries =>
        [.. Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonNode.Parse(line)!.AsObject())];

    public IReadOnlyList<JsonObject> Of(string kind) => [.. Entries.Where(e => e["kind"]!.GetValue<string>() == kind)];

    /// <summary>
    /// A text writer whose writes and reads are exclusive: a <see cref="StringWriter"/> read while another thread appends to it throws, or
    /// gives half a line. A line is appended whole.
    /// </summary>
    private sealed class ConcurrentText : TextWriter
    {
        private readonly StringBuilder _text = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_text)
            {
                _text.Append(value);
            }
        }

        public override void WriteLine(string? value)
        {
            lock (_text)
            {
                _text.Append(value).Append(CoreNewLine);
            }
        }

        public override string ToString()
        {
            lock (_text)
            {
                return _text.ToString();
            }
        }
    }
}

/// <summary>A transport that answers from a script and remembers what it was asked.</summary>
internal sealed class ScriptedTransport(Func<ProbeRestRequest, ProbeRestResponse> script) : IProbeRestTransport
{
    public List<ProbeRestRequest> Requests { get; } = new();

    public Task<ProbeRestResponse> SendAsync(ProbeRestRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(script(request));
    }
}

/// <summary>Builds <see cref="ProbeRestResponse"/> values.</summary>
internal static class Replies
{
    public static ProbeRestResponse Json(int status, string json, long seq = 7) =>
        new(status, new Dictionary<string, string>(), json, JsonNode.Parse(json), 12, 1, JournalSeq: seq);

    public static ProbeRestResponse Empty(int status) => new(status, new Dictionary<string, string>(), string.Empty, null, 12, 1);

    public static ProbeRestResponse FormError(string field, string code, string message) => FormErrors((field, [(code, message)]));

    /// <summary>A 400 <c>50035</c> with several fields, each with its list of <c>(code, message)</c> errors, in order.</summary>
    public static ProbeRestResponse FormErrors(params (string Field, (string Code, string Message)[] Errors)[] fields)
    {
        var errors = new JsonObject();
        foreach (var (field, list) in fields)
        {
            var array = new JsonArray();
            foreach (var (code, message) in list)
            {
                array.Add(new JsonObject { ["code"] = code, ["message"] = message });
            }

            errors[field] = new JsonObject { ["_errors"] = array };
        }

        var body = new JsonObject
        {
            ["message"] = "Invalid Form Body",
            ["code"] = 50035,
            ["errors"] = errors,
        };
        return Json(400, body.ToJsonString());
    }
}

/// <summary>A message handler that answers from a function, for the handler tests: it never touches a network.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Seen { get; } = new();

    public int InFlight { get; private set; }

    public int MaxInFlight { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        InFlight++;
        MaxInFlight = Math.Max(MaxInFlight, InFlight);
        Seen.Add(request);
        await Task.Yield();
        InFlight--;
        return respond(request);
    }

    public static HttpResponseMessage Reply(HttpStatusCode status, string body, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }

        return response;
    }
}

/// <summary>Lets virtual time run while a task that waits on a <see cref="FakeTimeProvider"/> completes.</summary>
internal static class VirtualTime
{
    public static async Task<T> CompleteAsync<T>(this FakeTimeProvider time, Task<T> task)
    {
        for (var turns = 0; !task.IsCompleted; turns++)
        {
            if (turns > 200_000)
            {
                throw new TimeoutException("The task did not complete while virtual time advanced.");
            }

            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Yield();
        }

        return await task;
    }
}

/// <summary>A journal that fails for some entries, like a full disk would.</summary>
internal sealed class FlakyJournal(IJournal inner, Func<string, string?, bool> fails) : IJournal
{
    public long Write(string kind, string? step, System.Text.Json.Nodes.JsonObject? fields = null) =>
        fails(kind, step) ? throw new IOException("disk full") : inner.Write(kind, step, fields);
}

/// <summary>The console of a runner under test, which only reads what the user types during a human step.</summary>
internal sealed class TypedInput(Func<CancellationToken, Task<string?>> next, Action? discard) : IProbeConsole
{
    public void WriteLine(string text) { }

    public string? ReadLine(string prompt) => null;

    public Task<string?> WaitLineAsync(CancellationToken cancellationToken) => next(cancellationToken);

    public void DiscardTypedLines() => discard?.Invoke();
}

/// <summary>A scripted console: answers are given in order, every line is kept.</summary>
internal sealed class ScriptedConsole(params string[] answers) : IProbeConsole
{
    private readonly Queue<string> _answers = new(answers);

    public List<string> Lines { get; } = new();

    public List<string> Prompts { get; } = new();

    public string Text => string.Join('\n', Lines);

    public void WriteLine(string text) => Lines.Add(text);

    public string? ReadLine(string prompt)
    {
        Prompts.Add(prompt);
        return _answers.Count > 0 ? _answers.Dequeue() : null;
    }
}

/// <summary>A session over a scripted transport.</summary>
internal sealed class FakeSession : IProbeSession
{
    public FakeSession(IProbeRestTransport rest, ProbeConfiguration? configuration = null, Redactor? redactor = null)
    {
        Rest = rest;
        Configuration = configuration ?? Ids.Configuration();
        var secrets = redactor ?? new Redactor();
        Runtime = new RestRuntime(
            secrets,
            new ProbeCredentials(secrets, FakeTokens.Bot()),
            TargetPolicy.From(Configuration),
            "DiscordBot (https://example.com, 1.0.0)"
        );
    }

    public ProbeConfiguration Configuration { get; }

    public IProbeRestTransport Rest { get; }

    public RestRuntime Runtime { get; }

    public bool Disposed { get; private set; }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Services for the command tests, with an in-memory console.</summary>
internal static class TestServices
{
    public static ProbeServices Create(
        ScriptedConsole console,
        IEnumerable<Enx.NetCord.Testing.Probe.Scenarios.IProbeScenario>? scenarios = null,
        Func<SessionRequest, CancellationToken, Task<IProbeSession>>? open = null,
        string? logDirectory = null,
        IConfigurationStore? store = null,
        TimeProvider? time = null
    ) =>
        new()
        {
            Console = console,
            Time = time ?? new FakeTimeProvider(new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero)),
            Catalog = scenarios is null
                ? Enx.NetCord.Testing.Probe.Scenarios.ScenarioCatalog.Default
                : new Enx.NetCord.Testing.Probe.Scenarios.ScenarioCatalog(scenarios),
            ToolVersion = "1.0.0+test",
            LogDirectory = () => logDirectory ?? throw new InvalidOperationException("this test must not need a log directory"),
            OpenSession = open,
            ConfigurationStore = store,
        };
}

/// <summary>A temporary directory deleted at the end of the test.</summary>
internal sealed class TempDirectory : IDisposable
{
    /// <summary>
    /// The name is made of letters only: a console line or a summary that shows the path must not hold a run of 17 digits, which the
    /// tests that look for a leaked ID would take for one (a hexadecimal GUID has such a run about once in 450).
    /// </summary>
    public string Path { get; } =
        System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "probe-tests-"
                + string.Concat(Guid.NewGuid().ToByteArray().Select(b => new string([(char)('a' + (b >> 4)), (char)('a' + (b & 0xF))])))
        );

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
