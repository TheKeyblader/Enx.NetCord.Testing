using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Enx.NetCord.Testing.Probe.Gateways;
using Microsoft.Extensions.Time.Testing;
using NetCord.Gateway.Compression;
using NetCord.Gateway.WebSockets;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>Frames of a Gateway, as JSON text. Synthetic: no account owns the IDs.</summary>
internal static class Wire
{
    public static string Hello(int interval = 41250) =>
        new JsonObject { ["op"] = 10, ["d"] = new JsonObject { ["heartbeat_interval"] = interval } }.ToJsonString();

    public static string Ready(string session = "session-1", int sequence = 1, params string[] guilds)
    {
        var list = new JsonArray();
        foreach (var guild in guilds)
        {
            list.Add(new JsonObject { ["id"] = guild, ["unavailable"] = true });
        }

        var data = new JsonObject { ["session_id"] = session, ["resume_gateway_url"] = "wss://resume.discord.gg", ["guilds"] = list };
        return new JsonObject { ["op"] = 0, ["s"] = sequence, ["t"] = "READY", ["d"] = data }.ToJsonString();
    }

    public static string Dispatch(string type, int sequence, string dataJson) =>
        new JsonObject { ["op"] = 0, ["s"] = sequence, ["t"] = type, ["d"] = JsonNode.Parse(dataJson) }.ToJsonString();

    public static string GuildCreate(string id, int sequence = 2) =>
        Dispatch("GUILD_CREATE", sequence, new JsonObject { ["id"] = id, ["name"] = "x" }.ToJsonString());

    public static string HeartbeatAck() => """{"op":11,"d":null}""";
}

/// <summary>A NetCord WebSocket connection that plays the server from a script: what is pushed is received, what is sent is kept.</summary>
internal sealed class ScriptedWebSocketConnection : IWebSocketConnection
{
    private readonly Channel<Item> _incoming = Channel.CreateUnbounded<Item>();
    private readonly object _lock = new();
    private TaskCompletionSource _sentSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed record Item(WebSocketMessageType Type, byte[] Data, bool EndOfMessage, int? Code, string? Description);

    public List<string> Sent { get; } = new();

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
            _incoming.Writer.TryWrite(new Item(WebSocketMessageType.Text, part, i == fragments - 1, null, null));
        }
    }

    /// <summary>Pushes the closing of the connection by the server.</summary>
    public void PushClose(int code, string? description = null) =>
        _incoming.Writer.TryWrite(new Item(WebSocketMessageType.Close, [], true, code, description));

    /// <summary>Waits until the client has sent <paramref name="count"/> messages.</summary>
    public async Task WaitForSentAsync(int count, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task signal;
            lock (_lock)
            {
                if (Sent.Count >= count)
                {
                    return;
                }

                signal = _sentSignal.Task;
            }

            await signal.WaitAsync(cancellationToken);
        }
    }

    public ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        Opened = uri;
        return ValueTask.CompletedTask;
    }

    public void Abort() => Aborted = true;

    public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default)
    {
        ClosedByClient.Add(closeStatus);
        return ValueTask.CompletedTask;
    }

    public async ValueTask<WebSocketConnectionReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var item = await _incoming.Reader.ReadAsync(cancellationToken);
        if (item.Type == WebSocketMessageType.Close)
        {
            CloseStatus = item.Code;
            CloseStatusDescription = item.Description;
            return new WebSocketConnectionReceiveResult(0, WebSocketMessageType.Close, true);
        }

        item.Data.CopyTo(buffer);
        return new WebSocketConnectionReceiveResult(item.Data.Length, item.Type, item.EndOfMessage);
    }

    public ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, WebSocketMessageFlags messageFlags, CancellationToken cancellationToken = default)
    {
        if (messageType == WebSocketMessageType.Text && messageFlags.HasFlag(WebSocketMessageFlags.EndOfMessage))
        {
            lock (_lock)
            {
                Sent.Add(Encoding.UTF8.GetString(buffer.Span));
                _sentSignal.TrySetResult();
                _sentSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
    }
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
/// receives), answers <c>HELLO</c> with an <c>IDENTIFY</c>, and lets the test play the server through <see cref="Server"/>.
/// </summary>
internal sealed class ScriptedGatewayClient(HandleCapture capture, GatewayClientSpec spec, Func<ScriptedWebSocketConnection, int, Task> serverScript) : IGatewayClientHandle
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
            var provider = new CapturingWebSocketConnectionProvider(new ScriptedWebSocketProvider(() => server), capture, shard, spec.Compression == GatewayCompressionMode.Uncompressed);
            var connection = provider.CreateConnection();
            Connections.Add(connection);
            await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed"), cancellationToken);
            var index = shard;
            _pumps.Add(Task.Run(() => PumpAsync(connection, server, index), CancellationToken.None));
            _ = Task.Run(() => serverScript(server, index), CancellationToken.None);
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
                    var identify = new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["token"] = "placeholder", ["intents"] = (int)spec.Intents, ["shard"] = new JsonArray(shard, spec.Shards) } }.ToJsonString();
                    await connection.SendAsync(Encoding.UTF8.GetBytes(identify), WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, _stop.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed by the test.
        }

        _ = server;
    }
}

/// <summary>A compression that does nothing: the scripted server sends text.</summary>
internal sealed class PassThroughCompression : IGatewayCompression
{
    public string Name => "zlib-stream";

    public ReadOnlySpan<byte> Decompress(ReadOnlySpan<byte> payload) => payload.ToArray();

    public void Initialize()
    {
    }

    public void Dispose()
    {
    }
}

/// <summary>A raw socket that plays the server from a script.</summary>
internal sealed class ScriptedRawSocket : IRawSocket
{
    private readonly Channel<RawSocketMessage> _incoming = Channel.CreateUnbounded<RawSocketMessage>();
    private readonly object _lock = new();
    private TaskCompletionSource _sentSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<string> Sent { get; } = new();

    public Uri? Opened { get; private set; }

    public bool Aborted { get; private set; }

    public bool Disposed { get; private set; }

    public List<int> ClosedByClient { get; } = new();

    public Exception? FailToOpen { get; set; }

    public void Push(string text) => _incoming.Writer.TryWrite(new RawSocketMessage(false, text, null, null));

    public void PushClose(int? code, string? description = null) => _incoming.Writer.TryWrite(new RawSocketMessage(true, null, code, description));

    public async Task WaitForSentAsync(int count, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task signal;
            lock (_lock)
            {
                if (Sent.Count >= count)
                {
                    return;
                }

                signal = _sentSignal.Task;
            }

            await signal.WaitAsync(cancellationToken);
        }
    }

    public Task OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        Opened = uri;
        return FailToOpen is null ? Task.CompletedTask : Task.FromException(FailToOpen);
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Sent.Add(text);
            _sentSignal.TrySetResult();
            _sentSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        return Task.CompletedTask;
    }

    public async Task<RawSocketMessage> ReceiveAsync(CancellationToken cancellationToken) => await _incoming.Reader.ReadAsync(cancellationToken);

    public Task CloseAsync(int code, string? description, CancellationToken cancellationToken)
    {
        ClosedByClient.Add(code);
        _incoming.Writer.TryWrite(new RawSocketMessage(true, null, code, description));
        return Task.CompletedTask;
    }

    public void Abort()
    {
        Aborted = true;
        _incoming.Writer.TryComplete(new OperationCanceledException());
    }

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

    public IGatewayClientHandle CreateClient(GatewayClientSpec spec, HandleCapture capture)
    {
        Specs.Add(spec);
        return Client?.Invoke(spec, capture) ?? throw new InvalidOperationException("This test did not script a client.");
    }

    public IRawSocket CreateRawSocket()
    {
        var socket = new ScriptedRawSocket();
        Sockets.Add(socket);
        OnSocket?.Invoke(Sockets.Count - 1, socket);
        return socket;
    }
}

/// <summary>Real-time polling of a condition another thread makes true (a journal entry written from a task the test does not hold).</summary>
internal static class TestWait
{
    public static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(5, CancellationToken.None);
        }

        Assert.True(condition(), "the condition did not become true");
    }
}

/// <summary>
/// Lets virtual time run while a task that waits on a <see cref="FakeTimeProvider"/> completes. Unlike <c>VirtualTime</c>, it gives the
/// real threads (the readers of the scripted sockets) a real millisecond between two advances, so that a frame that is already on its
/// way is not overtaken by a virtual timeout.
/// </summary>
internal static class VirtualTimeTask
{
    public static async Task<T> CompleteRealAsync<T>(this FakeTimeProvider time, Task<T> task, int turns = 20_000)
    {
        for (var i = 0; !task.IsCompleted; i++)
        {
            if (i > turns)
            {
                throw new TimeoutException("The task did not complete while virtual time advanced.");
            }

            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1, CancellationToken.None);
        }

        return await task;
    }
}
