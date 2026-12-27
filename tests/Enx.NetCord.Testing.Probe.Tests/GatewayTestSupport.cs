using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Gateways;
using NetCord.Gateway.Compression;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Frames of a Gateway, as JSON text. Synthetic: no account owns the IDs.</summary>
internal static class Wire
{
    public static string Hello(int interval = 41250) =>
        new JsonObject
        {
            ["op"] = 10,
            ["d"] = new JsonObject { ["heartbeat_interval"] = interval },
        }.ToJsonString();

    public static string Ready(string session = "session-1", int sequence = 1, params string[] guilds)
    {
        var list = new JsonArray();
        foreach (var guild in guilds)
        {
            list.Add(new JsonObject { ["id"] = guild, ["unavailable"] = true });
        }

        var data = new JsonObject
        {
            ["session_id"] = session,
            ["resume_gateway_url"] = "wss://resume.discord.gg",
            ["guilds"] = list,
        };
        return new JsonObject
        {
            ["op"] = 0,
            ["s"] = sequence,
            ["t"] = "READY",
            ["d"] = data,
        }.ToJsonString();
    }

    public static string Dispatch(string type, int sequence, string dataJson) =>
        new JsonObject
        {
            ["op"] = 0,
            ["s"] = sequence,
            ["t"] = type,
            ["d"] = JsonNode.Parse(dataJson),
        }.ToJsonString();

    public static string GuildCreate(string id, int sequence = 2) =>
        Dispatch("GUILD_CREATE", sequence, new JsonObject { ["id"] = id, ["name"] = "x" }.ToJsonString());

    public static string HeartbeatAck() => """{"op":11,"d":null}""";
}

/// <summary>A NetCord WebSocket connection that plays the server from a script: what is pushed is received, what is sent is kept.</summary>
internal sealed class ScriptedWebSocketConnection : IWebSocketConnection
{
    private readonly ScriptedOutbox _outbox = new();

    internal sealed record Item(WebSocketMessageType Type, byte[] Data, bool EndOfMessage, int? Code, string? Description);

    public ScriptedInbox<Item> Inbox { get; } = new();

    public IReadOnlyList<string> Sent => _outbox.Sent;

    public Uri? Opened { get; private set; }

    public bool Aborted { get; private set; }

    public int? CloseStatus { get; private set; }

    public string? CloseStatusDescription { get; private set; }

    public List<int> ClosedByClient { get; } = new();

    /// <summary>Pushes a text message, split in <paramref name="fragments"/> pieces.</summary>
    public void Push(string text, int fragments = 1)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var size = (bytes.Length + fragments - 1) / fragments;
        for (var i = 0; i < fragments; i++)
        {
            var part = bytes.Skip(i * size).Take(size).ToArray();
            Inbox.Push(new Item(WebSocketMessageType.Text, part, i == fragments - 1, null, null));
        }
    }

    /// <summary>Pushes the closing of the connection by the server.</summary>
    public void PushClose(int code, string? description = null) =>
        Inbox.Push(new Item(WebSocketMessageType.Close, [], true, code, description));

    /// <summary>The server does <paramref name="react"/> when the client has sent <paramref name="count"/> messages.</summary>
    public void WhenSent(int count, Action react) => _outbox.When(count, react);

    public ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        Opened = uri;
        Inbox.Start();
        return ValueTask.CompletedTask;
    }

    public void Abort()
    {
        Aborted = true;
        Inbox.End();
    }

    public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default)
    {
        ClosedByClient.Add(closeStatus);
        Inbox.End();
        return ValueTask.CompletedTask;
    }

    public async ValueTask<WebSocketConnectionReceiveResult> ReceiveAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var item = await Inbox.ReadAsync(cancellationToken);
        if (item.Type == WebSocketMessageType.Close)
        {
            CloseStatus = item.Code;
            CloseStatusDescription = item.Description;
            return new WebSocketConnectionReceiveResult(0, WebSocketMessageType.Close, true);
        }

        item.Data.CopyTo(buffer);
        return new WebSocketConnectionReceiveResult(item.Data.Length, item.Type, item.EndOfMessage);
    }

    public ValueTask SendAsync(
        ReadOnlyMemory<byte> buffer,
        WebSocketMessageType messageType,
        WebSocketMessageFlags messageFlags,
        CancellationToken cancellationToken = default
    )
    {
        if (messageType == WebSocketMessageType.Text && messageFlags.HasFlag(WebSocketMessageFlags.EndOfMessage))
        {
            // Past its wait for a slot, if it had one: what the server answers is on its way again.
            Inbox.Unpark();
            _outbox.Add(Encoding.UTF8.GetString(buffer.Span));
        }

        return ValueTask.CompletedTask;
    }

    public void Dispose() { }
}

/// <summary>A NetCord provider that gives the scripted connections it was given, in order.</summary>
internal sealed class ScriptedWebSocketProvider(Func<ScriptedWebSocketConnection> create) : IWebSocketConnectionProvider
{
    public List<ScriptedWebSocketConnection> Created { get; } = new();

    public IWebSocketConnection CreateConnection()
    {
        var connection = create();
        Created.Add(connection);
        return connection;
    }
}

/// <summary>
/// A stand-in for the NetCord client: it opens the connection through the capturing provider, reads like NetCord does (a loop of
/// receives), answers <c>HELLO</c> with an <c>IDENTIFY</c>, and lets the test play the server through <paramref name="serverScript"/>, which
/// runs before the client reads: what it pushes and what it registers with <c>WhenSent</c> are there from the start.
/// </summary>
internal sealed class ScriptedGatewayClient(
    HandleCapture capture,
    GatewayClientSpec spec,
    Action<ScriptedWebSocketConnection, int> serverScript,
    ScriptedWorld world
) : IGatewayClientHandle
{
    private readonly List<Task> _pumps = new();
    private readonly CancellationTokenSource _stop = new();

    public List<ScriptedWebSocketConnection> Servers { get; } = new();

    public List<IWebSocketConnection> Connections { get; } = new();

    public bool Disposed { get; private set; }

    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        for (var shard = 0; shard < spec.Shards; shard++)
        {
            var server = new ScriptedWebSocketConnection();
            Servers.Add(server);
            var provider = new CapturingWebSocketConnectionProvider(
                new ScriptedWebSocketProvider(() => server),
                capture,
                shard,
                spec.Compression == GatewayCompressionMode.Uncompressed
            );
            var connection = provider.CreateConnection();
            Connections.Add(connection);
            await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed"), cancellationToken);
            var index = shard;
            world.Add($"shard {index} of '{spec.Label}'", server.Inbox);
            serverScript(server, index);
            _pumps.Add(Task.Run(() => PumpAsync(connection, server, index), CancellationToken.None));
        }
    }

    public async ValueTask CloseAsync(CancellationToken cancellationToken)
    {
        foreach (var connection in Connections)
        {
            await connection.CloseAsync(1000, "bye", cancellationToken);
        }

        _stop.Cancel();
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _stop.Cancel();
        return ValueTask.CompletedTask;
    }

    private async Task PumpAsync(IWebSocketConnection connection, ScriptedWebSocketConnection server, int shard)
    {
        var buffer = new byte[8192];

        // As NetCord does with a compressed stream: the decorator of the compression sees each whole message.
        using var compression = new CapturingGatewayCompression(new PassThroughCompression(), capture, shard);
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var result = await connection.ReceiveAsync(buffer, _stop.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                if (result.EndOfMessage && spec.Compression == GatewayCompressionMode.ZLibStream)
                {
                    _ = compression.Decompress(buffer.AsSpan(0, result.Count)).Length;
                }

                if (result.EndOfMessage && Encoding.UTF8.GetString(buffer, 0, result.Count).Contains("\"op\":10", StringComparison.Ordinal))
                {
                    var identify = new JsonObject
                    {
                        ["op"] = 2,
                        ["d"] = new JsonObject
                        {
                            ["token"] = "placeholder",
                            ["intents"] = (int)spec.Intents,
                            ["shard"] = new JsonArray(shard, spec.Shards),
                        },
                    }.ToJsonString();
                    var send = connection.SendAsync(
                        Encoding.UTF8.GetBytes(identify),
                        WebSocketMessageType.Text,
                        WebSocketMessageFlags.EndOfMessage,
                        _stop.Token
                    );
                    if (!send.IsCompleted)
                    {
                        // Held by the spacing of the IDENTIFY, a wait on the virtual clock: the clock must be able to move.
                        server.Inbox.Park();
                    }

                    await send;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed by the test.
        }
        finally
        {
            // Closed, cancelled or refused: this connection is read no more.
            server.Inbox.End();
        }
    }
}

/// <summary>A compression that does nothing: the scripted server sends text.</summary>
internal sealed class PassThroughCompression : IGatewayCompression
{
    public string Name => "zlib-stream";

    public ReadOnlySpan<byte> Decompress(ReadOnlySpan<byte> payload) => payload.ToArray();

    public void Initialize() { }

    public void Dispose() { }
}

/// <summary>A raw socket that plays the server from a script.</summary>
internal sealed class ScriptedRawSocket : IRawSocket
{
    private readonly ScriptedOutbox _outbox = new();
    private int _receiveCalls;

    public ScriptedInbox<RawSocketMessage> Inbox { get; } = new();

    public IReadOnlyList<string> Sent => _outbox.Sent;

    /// <summary>How many messages the reader asked for: it asks for the next one once it is done with the one it had.</summary>
    public int ReceiveCalls => Volatile.Read(ref _receiveCalls);

    /// <summary>The thread the last message was handed to: the one the reader handles it on.</summary>
    public int ReadThread { get; private set; }

    public Uri? Opened { get; private set; }

    public bool Aborted { get; private set; }

    public bool Disposed { get; private set; }

    public List<int> ClosedByClient { get; } = new();

    public Exception? FailToOpen { get; set; }

    public void Push(string text) => Inbox.Push(new RawSocketMessage(false, text, null, null));

    public void PushClose(int? code, string? description = null) => Inbox.Push(new RawSocketMessage(true, null, code, description));

    /// <summary>The server does <paramref name="react"/> when the client has sent <paramref name="count"/> messages.</summary>
    public void WhenSent(int count, Action react) => _outbox.When(count, react);

    /// <summary>Waits for a message the tool sends from another thread.</summary>
    public Task WaitForSentAsync(int count, CancellationToken cancellationToken) => _outbox.WaitAsync(count, cancellationToken);

    public Task OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        Opened = uri;
        if (FailToOpen is not null)
        {
            return Task.FromException(FailToOpen);
        }

        Inbox.Start();
        return Task.CompletedTask;
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
    {
        _outbox.Add(text);
        return Task.CompletedTask;
    }

    /// <summary>The texts that left in a binary message; they are in <see cref="Sent"/> too.</summary>
    public List<string> Binaries { get; } = new();

    public Task SendBinaryAsync(string text, CancellationToken cancellationToken)
    {
        Binaries.Add(text);
        _outbox.Add(text);
        return Task.CompletedTask;
    }

    public async Task<RawSocketMessage> ReceiveAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _receiveCalls);
        var message = await Inbox.ReadAsync(cancellationToken);
        ReadThread = Environment.CurrentManagedThreadId;
        return message;
    }

    public Task CloseAsync(int code, string? description, CancellationToken cancellationToken)
    {
        ClosedByClient.Add(code);
        Inbox.Push(new RawSocketMessage(true, null, code, description));
        return Task.CompletedTask;
    }

    public void Abort()
    {
        Aborted = true;
        Inbox.Complete(new OperationCanceledException());
    }

    public void OnReadingEnded() => Inbox.End();

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>The Gateway transports of the tests: the test decides what the client and the raw sockets do.</summary>
internal sealed class ScriptedGatewayTransports : IProbeGatewayTransports
{
    public Func<GatewayClientSpec, HandleCapture, IGatewayClientHandle>? Client { get; set; }

    public Action<int, ScriptedRawSocket>? OnSocket { get; set; }

    public List<GatewayClientSpec> Specs { get; } = new();

    public List<ScriptedRawSocket> Sockets { get; } = new();

    /// <summary>What the servers said and the tool has not handled yet, over every connection of the test.</summary>
    public ScriptedWorld World { get; } = new();

    public IGatewayClientHandle CreateClient(GatewayClientSpec spec, HandleCapture capture)
    {
        Specs.Add(spec);
        return Client?.Invoke(spec, capture) ?? throw new InvalidOperationException("This test did not script a client.");
    }

    public IRawSocket CreateRawSocket()
    {
        var socket = new ScriptedRawSocket();
        Sockets.Add(socket);
        World.Add($"raw socket #{Sockets.Count}", socket.Inbox);
        OnSocket?.Invoke(Sockets.Count - 1, socket);
        return socket;
    }
}

/// <summary>Real-time polling of a condition another thread makes true (a journal entry written from a task the test does not hold).</summary>
internal static class TestWait
{
    /// <summary>The longest a test waits, in real time, for something another thread must do; past it the wait fails with what is missing.</summary>
    public static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    /// <summary>The next event of a raw connection, awaited without moving the virtual clock: fails instead of hanging.</summary>
    public static async Task<RawEvent?> ReceivedAsync(this RawGatewayConnection connection) =>
        await connection
            .NextAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)
            .WaitAsync(Guard, TestContext.Current.CancellationToken);

    public static async Task UntilAsync(Func<bool> condition)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition() && Stopwatch.GetElapsedTime(started) < Guard)
        {
            // A real millisecond, as in CompleteRealAsync: a busy loop would hold a core and read the journal again at every turn.
            await Task.Delay(1, CancellationToken.None);
        }

        Assert.True(condition(), $"the condition did not become true within {Guard.TotalSeconds} s");
    }
}
