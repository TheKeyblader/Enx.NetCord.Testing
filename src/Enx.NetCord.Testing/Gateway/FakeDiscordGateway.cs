using System.Text;
using Enx.NetCord.Testing.Gateway;
using NetCord;
using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Synchronizes a test with the in-memory Gateway of a fake.</summary>
/// <remarks>
/// The test acts on the world through the state (seed, REST), then calls <see cref="FlushAsync"/>, the only barrier. Always
/// pass the test's cancellation token, such as <c>TestContext.Current.CancellationToken</c> with xUnit v3: the fake has no
/// timeout of its own.
/// </remarks>
public sealed class FakeDiscordGateway
{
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
    /// reconnection that NetCord owes after a close of the fake is pending. NetCord has then updated its cache and invoked the
    /// handlers; a handler that only awaits this fake (its REST calls) has completed, and the dispatches born from its own calls
    /// have been processed too. A handler that really suspends (<c>Task.Delay</c>, <c>Task.Run</c>, I/O) continues afterwards:
    /// wait for its own signal.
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
    /// </remarks>
    /// <param name="client">A client created by <see cref="FakeDiscord.CreateGatewayClient"/>, or a shard of a sharded client of this fake.</param>
    /// <param name="cancellationToken">The test's cancellation token.</param>
    /// <returns>A task that completes when the client is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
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
    /// <param name="client">A client created by <see cref="FakeDiscord.CreateShardedGatewayClient"/>.</param>
    /// <param name="cancellationToken">The test's cancellation token.</param>
    /// <returns>A task that completes when every shard is ready.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The client was not created by this fake.</exception>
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

    private void EnsureOwned(IEntityToken token, string parameterName)
    {
        if (!ReferenceEquals(token, _token))
        {
            throw new ArgumentException(
                "The client was not created by this fake: use FakeDiscord.CreateGatewayClient or CreateShardedGatewayClient of the same fake.",
                parameterName);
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
