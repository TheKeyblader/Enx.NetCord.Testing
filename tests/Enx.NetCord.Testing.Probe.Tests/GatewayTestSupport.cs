using System.Collections.Concurrent;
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

/// <summary>
/// What a scripted server pushed and its client has not finished with. While something is left, the virtual clock does not move
/// (<see cref="VirtualTimeTask.CompleteRealAsync"/>): a timeout never overtakes a frame that is on its way, however late the thread that
/// reads it is scheduled.
/// </summary>
internal sealed class Delivery
{
    private long _pushed;
    private long _taken;
    private volatile bool _over;

    /// <summary>True when the client has finished with everything, or reads nothing any more.</summary>
    public bool AtRest => _over || Interlocked.Read(ref _taken) >= Interlocked.Read(ref _pushed);

    public void Pushed() => Interlocked.Increment(ref _pushed);

    public void Taken() => Interlocked.Increment(ref _taken);

    public void Over() => _over = true;
}

/// <summary>
/// What a scripted server answers to the n-th message it receives. The answer runs <b>inside</b> the send of the client, so that it is
/// pushed before the client goes on: no thread of the pool stands between a message and its answer.
/// </summary>
internal sealed class Reactions
{
    private readonly List<(int Count, Action Action)> _reactions = new();

    public void On(int count, Action action)
    {
        lock (_reactions)
        {
            _reactions.Add((count, action));
        }
    }

    public void Run(int count)
    {
        Action[] due;
        lock (_reactions)
        {
            due = [.. _reactions.Where(r => r.Count == count).Select(r => r.Action)];
        }

        foreach (var action in due)
        {
            action();
        }
    }
}

/// <summary>A NetCord WebSocket connection that plays the server from a script: what is pushed is received, what is sent is kept.</summary>
internal sealed class ScriptedWebSocketConnection : IWebSocketConnection
{
    private readonly Channel<Item> _incoming = Channel.CreateUnbounded<Item>();
    private readonly object _lock = new();
    private readonly Reactions _reactions = new();

    private sealed record Item(WebSocketMessageType Type, byte[] Data, bool EndOfMessage, int? Code, string? Description);

    public Delivery Delivery { get; } = new();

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
            Delivery.Pushed();
            _incoming.Writer.TryWrite(new Item(WebSocketMessageType.Text, part, i == fragments - 1, null, null));
        }
    }

    /// <summary>Pushes the closing of the connection by the server.</summary>
    public void PushClose(int code, string? description = null)
    {
        Delivery.Pushed();
        _incoming.Writer.TryWrite(new Item(WebSocketMessageType.Close, [], true, code, description));
    }

    /// <summary>Runs <paramref name="action"/> when the client sends its <paramref name="count"/>-th message.</summary>
    public void OnSent(int count, Action action) => _reactions.On(count, action);

    public ValueTask OpenAsync(Uri uri, CancellationToken cancellationToken = default)
    {
        Opened = uri;
        return ValueTask.CompletedTask;
    }

    public void Abort()
    {
        Aborted = true;
        Delivery.Over();
    }

    public ValueTask CloseAsync(int closeStatus, string? closeStatusDescription, CancellationToken cancellationToken = default)
    {
        ClosedByClient.Add(closeStatus);
        Delivery.Over();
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
            int count;
            lock (_lock)
            {
                Sent.Add(Encoding.UTF8.GetString(buffer.Span));
                count = Sent.Count;
            }

            _reactions.Run(count);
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
internal sealed class ScriptedGatewayClient(HandleCapture capture, GatewayClientSpec spec, Action<ScriptedWebSocketConnection, int> serverScript) : IGatewayClientHandle
{
    private readonly List<Task> _pumps = new();
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Told of every server the client opens, before anything is pushed to it.</summary>
    public Action<ScriptedWebSocketConnection>? ServerCreated { get; set; }

    public List<ScriptedWebSocketConnection> Servers { get; } = new();

    public List<IWebSocketConnection> Connections { get; } = new();

    public bool Disposed { get; private set; }

    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        for (var shard = 0; shard < spec.Shards; shard++)
        {
            var server = new ScriptedWebSocketConnection();
            Servers.Add(server);
            ServerCreated?.Invoke(server);
            var provider = new CapturingWebSocketConnectionProvider(new ScriptedWebSocketProvider(() => server), capture, shard, spec.Compression == GatewayCompressionMode.Uncompressed);
            var connection = provider.CreateConnection();
            Connections.Add(connection);
            await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed"), cancellationToken);
            var index = shard;
            _pumps.Add(Task.Run(() => PumpAsync(connection, server, index), CancellationToken.None));
            serverScript(server, index);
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

                var send = Task.CompletedTask;
                if (result.EndOfMessage && Encoding.UTF8.GetString(buffer, 0, result.Count).Contains("\"op\":10", StringComparison.Ordinal))
                {
                    var identify = new JsonObject { ["op"] = 2, ["d"] = new JsonObject { ["token"] = "placeholder", ["intents"] = (int)spec.Intents, ["shard"] = new JsonArray(shard, spec.Shards) } }.ToJsonString();
                    send = connection.SendAsync(Encoding.UTF8.GetBytes(identify), WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, _stop.Token).AsTask();
                }

                // The frame is journaled and captured, and an IDENTIFY has either left or waits for its slot on the virtual clock, which
                // must then be free to move.
                server.Delivery.Taken();
                await send;
            }
        }
        catch (OperationCanceledException)
        {
            // Closed by the test.
        }
        finally
        {
            server.Delivery.Over();
        }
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
    private readonly Reactions _reactions = new();
    private TaskCompletionSource _sentSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _handedOut;

    public Delivery Delivery { get; } = new();

    public List<string> Sent { get; } = new();

    public Uri? Opened { get; private set; }

    public bool Aborted { get; private set; }

    public bool Disposed { get; private set; }

    public List<int> ClosedByClient { get; } = new();

    public Exception? FailToOpen { get; set; }

    public void Push(string text) => Enqueue(new RawSocketMessage(false, text, null, null));

    public void PushClose(int? code, string? description = null) => Enqueue(new RawSocketMessage(true, null, code, description));

    /// <summary>Runs <paramref name="action"/> when the client sends its <paramref name="count"/>-th message.</summary>
    public void OnSent(int count, Action action) => _reactions.On(count, action);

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

            // A guard, not a pace: a message that never comes fails the test with its stack instead of hanging the run (MP-TEST-03).
            try
            {
                await signal.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            }
            catch (TimeoutException exception)
            {
                int received;
                lock (_lock)
                {
                    received = Sent.Count;
                }

                throw new TimeoutException($"No message from the client for 20 s: {count} expected, {received} received.", exception);
            }
        }
    }

    public Task OpenAsync(Uri uri, CancellationToken cancellationToken)
    {
        Opened = uri;
        return FailToOpen is null ? Task.CompletedTask : Task.FromException(FailToOpen);
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken)
    {
        int count;
        lock (_lock)
        {
            Sent.Add(text);
            count = Sent.Count;
            _sentSignal.TrySetResult();
            _sentSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        _reactions.Run(count);
        return Task.CompletedTask;
    }

    public async Task<RawSocketMessage> ReceiveAsync(CancellationToken cancellationToken)
    {
        // The reader comes back: it has journaled and queued what it was given.
        if (_handedOut)
        {
            _handedOut = false;
            Delivery.Taken();
        }

        var message = await _incoming.Reader.ReadAsync(cancellationToken);
        _handedOut = true;
        return message;
    }

    public Task CloseAsync(int code, string? description, CancellationToken cancellationToken)
    {
        ClosedByClient.Add(code);
        Enqueue(new RawSocketMessage(true, null, code, description));
        return Task.CompletedTask;
    }

    public void Abort()
    {
        Aborted = true;
        Delivery.Over();
        _incoming.Writer.TryComplete(new OperationCanceledException());
    }

    /// <summary>After a closing or a failure the reader does not come back: this is how that last message is known to be taken in.</summary>
    public void ReadingEnded() => Delivery.Over();

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        Delivery.Over();
        return ValueTask.CompletedTask;
    }

    private void Enqueue(RawSocketMessage message)
    {
        Delivery.Pushed();
        _incoming.Writer.TryWrite(message);
    }
}

/// <summary>The Gateway transports of the tests: the test decides what the client and the raw sockets do.</summary>
internal sealed class ScriptedGatewayTransports : IProbeGatewayTransports
{
    public Func<GatewayClientSpec, HandleCapture, IGatewayClientHandle>? Client { get; set; }

    public Action<int, ScriptedRawSocket>? OnSocket { get; set; }

    public List<GatewayClientSpec> Specs { get; } = new();

    public List<ScriptedRawSocket> Sockets { get; } = new();

    private readonly ConcurrentQueue<Delivery> _deliveries = new();

    /// <summary>True when the clients have finished with everything their scripted servers pushed.</summary>
    public bool AtRest => _deliveries.All(delivery => delivery.AtRest);

    public IGatewayClientHandle CreateClient(GatewayClientSpec spec, HandleCapture capture)
    {
        Specs.Add(spec);
        var client = Client?.Invoke(spec, capture) ?? throw new InvalidOperationException("This test did not script a client.");
        if (client is ScriptedGatewayClient scripted)
        {
            scripted.ServerCreated = server => _deliveries.Enqueue(server.Delivery);
        }

        return client;
    }

    public IRawSocket CreateRawSocket()
    {
        var socket = new ScriptedRawSocket();
        Sockets.Add(socket);
        _deliveries.Enqueue(socket.Delivery);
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
/// other threads (the readers of the scripted sockets) a real millisecond between two advances, and advances only while
/// <paramref name="mayAdvance"/> holds: a real millisecond says nothing of what the thread pool has run, so what a test needs to have
/// happened before the clock moves is a condition, never a delay.
/// </summary>
internal static class VirtualTimeTask
{
    public static async Task<T> CompleteRealAsync<T>(this FakeTimeProvider time, Task<T> task, Func<bool>? mayAdvance = null, int turns = 20_000)
    {
        var advances = 0;
        var clockHeld = false;
        for (var i = 0; !task.IsCompleted; i++)
        {
            if (i > turns)
            {
                throw new TimeoutException(clockHeld
                    ? $"The task did not complete and the clock was held: a scripted transport is not at rest or `mayAdvance` does not hold ({advances} advances in {i} turns)."
                    : $"The task did not complete while virtual time advanced ({advances} advances in {i} turns).");
            }

            // Away from the synchronization context of the test: what a timer wakes then runs inside Advance, before the next one.
            await Task.Delay(1, CancellationToken.None).ConfigureAwait(false);
            clockHeld = !(mayAdvance?.Invoke() ?? true);
            if (!clockHeld)
            {
                time.Advance(TimeSpan.FromMilliseconds(250));
                advances++;
            }
        }

        return await task.ConfigureAwait(false);
    }
}

/// <summary>A virtual clock that remembers the delays it was asked to time, so that a test knows a wait has started before it moves.</summary>
internal sealed class ObservedTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly ConcurrentQueue<TimeSpan> _timers = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _timers.Enqueue(dueTime);
        return timer;
    }

    /// <summary>How many timers of this due time were started.</summary>
    public int Started(TimeSpan dueTime) => _timers.Count(t => t == dueTime);
}
