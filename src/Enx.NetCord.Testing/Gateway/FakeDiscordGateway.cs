using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Gateway;
using NetCord;
using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Synchronizes a test with the in-memory Gateway of a fake, and simulates what only the Gateway can do.</summary>
/// <remarks>
/// <para>
/// The test acts on the world through the state (seed, REST), then calls <see cref="FlushAsync"/>, the only barrier. Always
/// pass the test's cancellation token, such as <c>TestContext.Current.CancellationToken</c> with xUnit v3: the fake has no
/// timeout of its own.
/// </para>
/// <para>
/// <see cref="Disconnect"/>, <see cref="RequestReconnect"/>, <see cref="InvalidateSession"/> and <see cref="Dispatch"/> say what the state cannot:
/// they dispatch what was committed before them, act, and return without waiting for the client. Await <see cref="FlushAsync"/> afterwards, before
/// asserting and, except between two calls of <see cref="Dispatch"/>, before another command.
/// </para>
/// <para>
/// A client may be closed with <c>CloseAsync</c> at any time, even while NetCord handles a disconnection and from its own <c>Disconnect</c> or
/// <c>Close</c> handler: NetCord gives up reconnecting, and <see cref="FlushAsync"/> does not wait for it. This does not hold for a client created
/// with a <c>ReconnectStrategy</c> of the caller, which cannot tell the fake that NetCord gave up: <see cref="FlushAsync"/> then blocks until its
/// token is canceled.
/// </para>
/// <para>
/// Close a client before disposing it. After a command, disposing or aborting it from the test without awaiting <see cref="FlushAsync"/> first may
/// block the next one; and NetCord still reconnects a client that a handler disposes without closing it.
/// </para>
/// </remarks>
public sealed class FakeDiscordGateway
{
    /// <summary>One level less than the 64 a JSON reader accepts by default, NetCord's included: the envelope of the frame takes one.</summary>
    private const int MaxDataDepth = 63;

    private readonly FakeGatewayServer _server;
    private readonly IEntityToken _token;

    internal FakeDiscordGateway(FakeGatewayServer server, IEntityToken token)
    {
        _server = server;
        _token = token;
    }

    /// <summary>Completes when the Gateway is idle: every committed change dispatched and read by its clients.</summary>
    /// <remarks>
    /// <para>
    /// Idle means: every committed state change is translated, every open connection has an empty queue, its client has come
    /// back to wait for the next frame and it is bound to a session (or lost it to another client that resumed it), and no
    /// reconnection that NetCord owes after a close or a Reconnect of the fake is pending. NetCord has then updated its cache and invoked the
    /// handlers; a handler that only awaits this fake (its REST calls) has completed, and the dispatches born from its own calls
    /// have been processed too. A handler that really suspends (<c>Task.Delay</c>, <c>Task.Run</c>, I/O) continues afterwards:
    /// wait for its own signal.
    /// </para>
    /// <para>
    /// Advancing the clock of the fake changes nothing by itself. A thread whose <c>auto_archive_duration</c> has elapsed is archived, and its
    /// <c>THREAD_UPDATE</c> sent, by the next operation on its guild's channels or threads: read the thread
    /// (<c>GET /channels/{channel_id}</c>), then flush. Discord archives it, and sends the event, on its own.
    /// </para>
    /// <para>
    /// Do not call it from a gateway handler: blocking on it (<c>.Result</c>, <c>.Wait()</c>) before the handler first suspends never
    /// returns, unless the token is canceled, since NetCord runs that part of the handler in its read loop and reads nothing more
    /// meanwhile; awaiting it does not hang, but suspends the handler, which a barrier in progress then no longer waits for.
    /// </para>
    /// <para>
    /// Always pass the test's cancellation token: without it, a Gateway that never settles blocks the test with no diagnostic.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">The test's cancellation token.</param>
    /// <returns>A task that completes when the Gateway is idle.</returns>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="InvalidOperationException">
    /// The Gateway does not settle: more than 10 000 changes were committed meanwhile. Also thrown, with the cause as inner
    /// exception, once translating a change has failed: the Gateway then stops delivering.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public Task FlushAsync(CancellationToken cancellationToken = default) => _server.FlushAsync(cancellationToken);

    /// <summary>Waits for the Gateway to be idle, then verifies that the client has a ready session on this fake.</summary>
    /// <remarks>
    /// <para>
    /// Call it once after <c>StartAsync</c>: a refused IDENTIFY fails here, with its close code. Calling it from a gateway handler is not
    /// supported, for the reasons given by <see cref="FlushAsync"/>.
    /// </para>
    /// <para>
    /// The check follows the session, not the connection. When a second client resumes the session of a connected client
    /// (<see cref="GatewayClient.ResumeAsync"/>), Discord transfers it: both clients then name the same session, and this method succeeds for
    /// both, although only the client that resumed it last receives its events.
    /// </para>
    /// <para>
    /// Conversely, when an already connected client resumes another session with a RESUME written by the test (<c>SendMessageAsync</c>), it
    /// receives the events of that session, but NetCord still names the one it left: this method then throws
    /// <see cref="InvalidOperationException"/>. Use <see cref="FlushAsync"/> instead.
    /// </para>
    /// </remarks>
    /// <param name="client">
    /// A client created by <see cref="FakeDiscord.CreateGatewayClient"/>, or built with <see cref="FakeDiscord.Token"/> and
    /// <see cref="FakeDiscord.CreateGatewayClientConfiguration"/>; or a shard of a sharded client of this fake.
    /// </param>
    /// <param name="cancellationToken">The test's cancellation token.</param>
    /// <returns>A task that completes when the client is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client was not built with the <see cref="FakeDiscord.Token"/> instance of this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// The client is not ready; the message lists the close codes sent. Also thrown when the Gateway does not settle.
    /// </exception>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public async Task WaitForReadyAsync(GatewayClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        EnsureOwned(client.Token, nameof(client));
        var mark = _server.CloseMarkAtIdle();
        await _server.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (DescribeNotReady(client, "The gateway client") is { } problem)
        {
            throw new InvalidOperationException(problem + DescribeCloses(mark));
        }
    }

    /// <summary>Waits for the Gateway to be idle, then verifies that every shard has a ready session on this fake.</summary>
    /// <remarks>
    /// Calling it from a gateway handler is not supported, for the reasons given by <see cref="FlushAsync"/>. The check follows the session of
    /// each shard, as described by <see cref="WaitForReadyAsync(GatewayClient, CancellationToken)"/>.
    /// </remarks>
    /// <param name="client">
    /// A client created by <see cref="FakeDiscord.CreateShardedGatewayClient"/>, or built with <see cref="FakeDiscord.Token"/> and
    /// <see cref="FakeDiscord.CreateShardedGatewayClientConfiguration"/>.
    /// </param>
    /// <param name="cancellationToken">The test's cancellation token.</param>
    /// <returns>A task that completes when every shard is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client was not built with the <see cref="FakeDiscord.Token"/> instance of this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// A shard is not ready, or the client has no shard because it was not started. Also thrown when the Gateway does not settle.
    /// </exception>
    /// <exception cref="OperationCanceledException">Canceled; the message lists what was not idle.</exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public async Task WaitForReadyAsync(ShardedGatewayClient client, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        EnsureOwned(client.Token, nameof(client));
        var mark = _server.CloseMarkAtIdle();
        await _server.FlushAsync(cancellationToken).ConfigureAwait(false);

        if (client.Count == 0)
        {
            throw new InvalidOperationException("The sharded gateway client has no shard: start it with StartAsync before waiting for it.");
        }

        var problems = new StringBuilder();
        foreach (var shard in client)
        {
            if (DescribeNotReady(shard, $"Shard {shard.Shard?.Id}") is { } problem)
            {
                problems.Append(problem).Append(' ');
            }
        }

        if (problems.Length > 0)
        {
            throw new InvalidOperationException(problems.ToString().TrimEnd() + DescribeCloses(mark));
        }
    }

    /// <summary>Closes the connection of a client, or of every ready client, from the server side.</summary>
    /// <remarks>
    /// <para>
    /// The code decides what NetCord does. After 4004 and 4010 to 4014, it raises <c>Disconnect</c> with <c>Reconnect</c> false and stops. After any
    /// other code, it reconnects and asks to resume: the session is resumed and the events missed meanwhile are replayed, except after 4005, 4007
    /// and 4009, which end the session: NetCord then identifies again and gets a new one.
    /// </para>
    /// <para>
    /// The close follows the frames the client has not read yet; what the client sends before reading it is ignored. Synchronous, without barrier:
    /// await <see cref="FlushAsync"/> to see the client reconnected. It may be called from a gateway handler. The <c>Disconnect</c> event of a close
    /// without reconnection is raised by NetCord on its own time: wait for it with a signal of the test.
    /// </para>
    /// </remarks>
    /// <param name="closeCode">
    /// The close code. A code Discord does not document, such as <c>(DiscordGatewayCloseCode)1001</c>, is sent without reason and leaves the session
    /// resumable.
    /// </param>
    /// <param name="client">
    /// A client of this fake, or a shard of a sharded client; <see langword="null"/> for every ready session. A client is found by its session: when
    /// another client has resumed that session, the connection of the other client is closed.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="closeCode"/> is not a WebSocket close code (1000 to 4999).</exception>
    /// <exception cref="ArgumentException">The client was not built with the <see cref="FakeDiscord.Token"/> instance of this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// The client has no ready session, or no client is ready. Also thrown, with the cause as inner exception, once translating a change has failed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Disconnect(DiscordGatewayCloseCode closeCode, GatewayClient? client = null)
    {
        if ((int)closeCode is < 1000 or > 4999)
        {
            throw new ArgumentOutOfRangeException(nameof(closeCode), closeCode, "A WebSocket close code is between 1000 and 4999.");
        }

        _server.Disconnect((int)closeCode, TargetOf(client));
    }

    /// <summary>Asks a client, or every ready client, to reconnect: Reconnect, opcode 7.</summary>
    /// <remarks>
    /// NetCord drops the connection without close, connects again and resumes its session: the events missed meanwhile are replayed. It raises
    /// <c>Close</c>, then <c>Resume</c>, but not <c>Disconnect</c>. The fake never closes the connection by itself afterwards, unlike Discord, which
    /// may do it after a few seconds. Synchronous, without barrier: await <see cref="FlushAsync"/>. It may be called from a gateway handler.
    /// </remarks>
    /// <param name="client">
    /// A client of this fake, or a shard of a sharded client; <see langword="null"/> for every ready session. A client is found by its session: when
    /// another client has resumed that session, the other client is asked to reconnect.
    /// </param>
    /// <exception cref="ArgumentException">The client was not built with the <see cref="FakeDiscord.Token"/> instance of this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// The client has no ready session, or no client is ready. Also thrown, with the cause as inner exception, once translating a change has failed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void RequestReconnect(GatewayClient? client = null) => _server.RequestReconnect(TargetOf(client));

    /// <summary>Invalidates the session of a client, or every ready session: Invalid Session, opcode 9.</summary>
    /// <remarks>
    /// The connection stays open, without session. NetCord does not read whether the session is resumable: it identifies again on the same
    /// connection either way, gets a new session and does not receive the events of the time between the two. Synchronous, without barrier: await
    /// <see cref="FlushAsync"/>. It may be called from a gateway handler.
    /// </remarks>
    /// <param name="resumable">
    /// What Discord tells the client: <see langword="true"/> leaves the session resumable until the client identifies again,
    /// <see langword="false"/> ends it.
    /// </param>
    /// <param name="client">
    /// A client of this fake, or a shard of a sharded client; <see langword="null"/> for every ready session. A client is found by its session: when
    /// another client has resumed that session, the other client is told.
    /// </param>
    /// <exception cref="ArgumentException">The client was not built with the <see cref="FakeDiscord.Token"/> instance of this fake.</exception>
    /// <exception cref="InvalidOperationException">
    /// The client has no ready session, or no client is ready. Also thrown, with the cause as inner exception, once translating a change has failed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void InvalidateSession(bool resumable = false, GatewayClient? client = null) =>
        _server.InvalidateSession(resumable, TargetOf(client));

    /// <summary>Dispatches an event that does not come from the fake's state; the state is not changed.</summary>
    /// <remarks>
    /// <para>
    /// For the events the fake does not produce, such as <c>VOICE_SERVER_UPDATE</c> or <c>GUILD_INTEGRATIONS_UPDATE</c>: NetCord raises the matching
    /// event, or <c>UnknownEvent</c> for a name it does not know. Prefer the seed and the REST client whenever they can cause the event: REST knows
    /// nothing of what is dispatched here, while NetCord updates its cache with it, so the two may disagree.
    /// </para>
    /// <para>
    /// The event goes to every session of the shard that has one of the intents Discord requires for its name, whether or not the bot is a member
    /// of the guild; an event Discord ties to no intent, or does not document, goes to all of them. A session without the intent receives nothing,
    /// silently, as with Discord. The payload is sent as written: nothing is checked against the event, completed, or hidden from a client without
    /// <c>MESSAGE_CONTENT</c>. NetCord logs a payload it cannot read, to the logger of the client, and raises no event; an event it does not cache,
    /// such as <c>GUILD_INTEGRATIONS_UPDATE</c>, is read only when a handler is subscribed, so that without one nothing is logged either.
    /// </para>
    /// <para>
    /// It is numbered like any dispatch, after what was committed before the call. A client that lost its connection and resumes its session
    /// receives it once, live or replayed. After a command that invalidates or ends the session (<see cref="InvalidateSession"/>, or
    /// <see cref="Disconnect"/> with 4005, 4007 or 4009), await <see cref="FlushAsync"/> first: until the client has identified again, the event is
    /// lost or the call throws. Synchronous, without barrier: await <see cref="FlushAsync"/> before asserting. It may be called from a gateway
    /// handler.
    /// </para>
    /// <para>
    /// In <see cref="DiscordRecording.GatewayFrames"/>, the value of every <c>token</c> property of the payload is masked; the client receives it
    /// intact.
    /// </para>
    /// </remarks>
    /// <param name="eventName">The exact name of the event, such as <c>GUILD_INTEGRATIONS_UPDATE</c>. <c>READY</c> and <c>RESUMED</c> belong to the handshake.</param>
    /// <param name="dataJson">The JSON object of the event, its <c>d</c>.</param>
    /// <param name="guildId">
    /// The guild of the event, which chooses the shard, and the guild intent of an event that also exists in private channels;
    /// <see langword="null"/> for an event without guild, which goes to shard 0. It is neither read from <paramref name="dataJson"/> nor added to
    /// it: when the payload has a <c>guild_id</c>, give both.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="eventName"/> or <paramref name="dataJson"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="eventName"/> is empty, <c>READY</c> or <c>RESUMED</c>; or <paramref name="dataJson"/> is not a valid JSON object, or nests
    /// more than 63 levels.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// No client has a session on the shard. Also thrown, with the cause as inner exception, once translating a change has failed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public void Dispatch(string eventName, [StringSyntax(StringSyntaxAttribute.Json)] string dataJson, ulong? guildId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventName);
        ArgumentNullException.ThrowIfNull(dataJson);
        if (eventName is "READY" or "RESUMED")
        {
            throw new ArgumentException(
                $"{eventName} belongs to the handshake of a session, which the fake conducts: connect a client, or use Disconnect, RequestReconnect or InvalidateSession.",
                nameof(eventName)
            );
        }

        EnsureJsonObject(dataJson);
        _server.Dispatch(eventName, Encoding.UTF8.GetBytes(dataJson), guildId);
    }

    private static void EnsureJsonObject(string dataJson)
    {
        JsonValueKind kind;
        try
        {
            using var document = JsonDocument.Parse(dataJson, new JsonDocumentOptions { MaxDepth = MaxDataDepth });
            kind = document.RootElement.ValueKind;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            // ArgumentException: text that is not valid UTF-16, which cannot be written as UTF-8.
            throw new ArgumentException($"The data of a dispatch must be valid JSON: {exception.Message}", nameof(dataJson), exception);
        }

        if (kind != JsonValueKind.Object)
        {
            throw new ArgumentException($"The data of a dispatch must be a JSON object, not a JSON {kind}.", nameof(dataJson));
        }
    }

    private GatewayCommandTarget? TargetOf(GatewayClient? client)
    {
        if (client is null)
        {
            return null;
        }

        EnsureOwned(client.Token, nameof(client));
        return new GatewayCommandTarget(client.SessionId, client.Status);
    }

    private void EnsureOwned(IEntityToken token, string parameterName)
    {
        if (!ReferenceEquals(token, _token))
        {
            throw new ArgumentException(
                "The client was not built with the token of this fake: use CreateGatewayClient or CreateShardedGatewayClient of the same FakeDiscord, "
                    + "or give the client the instance its Token property returns (a token with the same text is not enough).",
                parameterName
            );
        }
    }

    private string? DescribeNotReady(GatewayClient client, string name)
    {
        var status = client.Status;
        var sessionId = client.SessionId;
        if (status == WebSocketStatus.Ready && _server.IsSessionReady(sessionId))
        {
            return null;
        }

        return $"{name} is not ready (status {status}, session {sessionId ?? "none"}).";
    }

    private string DescribeCloses(int mark)
    {
        var closes = _server.DescribeClosesSince(mark);
        return closes.Count == 0
            ? " The fake sent no close code since the Gateway was last idle."
            : $" Close codes sent since the Gateway was last idle: {string.Join(", ", closes)}.";
    }
}
