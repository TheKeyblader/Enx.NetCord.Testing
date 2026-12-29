using System.Net;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.Rest;

namespace Enx.NetCord.Testing;

/// <summary>Provides read-only observations from one fake.</summary>
/// <remarks>
/// The journals, REST and Gateway, are neither a source of state nor a Gateway barrier: they only report what already happened.
/// They are never reset, so a test may keep a snapshot taken before an action and compare it afterwards.
/// </remarks>
public sealed class DiscordRecording
{
    private readonly FakeDiscord _discord;
    private readonly RestJournal _journal;
    private readonly Lock _gate = new();

    // An attempt never changes once recorded, so its projection is computed once and shared by every snapshot.
    private readonly List<RecordedRestRequest> _projected = [];

    // The projections of the attempts attached to an interaction, by attempt (reference identity): InteractionResult.Requests hands out the
    // very instances of Requests (ADR 0012, "Identité").
    private readonly Dictionary<RestAttempt, RecordedRestRequest> _attached = new(ReferenceEqualityComparer.Instance);

    // Same rule for the Gateway: a frame never changes once recorded.
    private readonly GatewayFrameJournal _frames;
    private readonly List<RecordedGatewayFrame> _projectedFrames = [];

    internal DiscordRecording(FakeDiscord discord, RestJournal journal, RouteTable routes, GatewayFrameJournal frames)
    {
        _discord = discord;
        _journal = journal;
        _frames = frames;
        Routes = routes;
    }

    /// <summary>Gets the route table of the fake, which resolves the route patterns of the assertions.</summary>
    internal RouteTable Routes { get; }

    /// <summary>Throws when the fake has been disposed.</summary>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    internal void ThrowIfDisposed() => _discord.ThrowIfDisposed();

    /// <summary>Gets a detached snapshot of completed REST attempts in recording order.</summary>
    /// <remarks>
    /// Every attempt that reached the in-memory transport and ended is listed once, error responses included.
    /// Two concurrent calls have no predictable relative order. Each read returns a new list, so a snapshot taken earlier never changes; the records themselves are immutable and shared between snapshots.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IReadOnlyList<RecordedRestRequest> Requests
    {
        get
        {
            _discord.ThrowIfDisposed();

            lock (_gate)
            {
                CatchUpUnderLock();
                return [.. _projected];
            }
        }
    }

    /// <summary>Gets a detached snapshot of the Gateway frames, in the order the fake processed them: both directions, closes included.</summary>
    /// <remarks>
    /// <para>
    /// Await <see cref="FakeDiscordGateway.FlushAsync"/> before reading: this property waits for nothing. Each read returns a new list, so a snapshot
    /// taken earlier never changes; the records themselves are immutable and shared between snapshots. It may be read from a gateway handler.
    /// </para>
    /// <para>
    /// These are frames, not events received. A frame to a client is listed once the fake has written it, whether or not the client has read it. An
    /// event delivered to several sessions is one frame per session (<see cref="RecordedGatewayFrame.SessionId"/>), and a dispatch replayed when a
    /// client resumes its session is a frame of its own (<see cref="RecordedGatewayFrame.IsReplay"/>). Nothing is dispatched, hence listed, without
    /// a connected client, nor for an event its intents exclude, nor for the messages, reactions, pins and typing of a channel the bot cannot see,
    /// nor for an event that requires a permission the bot lacks, such as a ban. A client that aborts or disposes its connection sends no close:
    /// neither adds a frame.
    /// </para>
    /// <para>The value of every <c>token</c> property is masked, in both directions.</para>
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The fake has been disposed.</exception>
    public IReadOnlyList<RecordedGatewayFrame> GatewayFrames
    {
        get
        {
            _discord.ThrowIfDisposed();

            // Under this lock, only the leaf lock of the journal is taken, never the Gateway's: a reader does not wait for the Gateway.
            lock (_gate)
            {
                foreach (var entry in _frames.SnapshotFrom(_projectedFrames.Count))
                {
                    _projectedFrames.Add(RecordedGatewayFrame.From(entry));
                }

                return [.. _projectedFrames];
            }
        }
    }

    /// <summary>
    /// Returns the recorded attempts attached to an interaction, in recording order, as the same instances <see cref="Requests"/> lists
    /// (ADR 0007, § 4; ADR 0012). The journal is read once, by <see cref="RestJournal.SnapshotAttachedTo"/>, before anything else: a reader that
    /// reads the state afterwards sees the effect of every request returned here.
    /// </summary>
    /// <param name="interactionId">The interaction.</param>
    /// <returns>A new read-only list (empty when no attempt is attached).</returns>
    internal IReadOnlyList<RecordedRestRequest> AttachedTo(ulong interactionId)
    {
        var attempts = _journal.SnapshotAttachedTo(interactionId);
        if (attempts.Count == 0)
        {
            return [];
        }

        lock (_gate)
        {
            // The journal only grows: catching up projects every attempt read above, and later ones, which are not returned.
            CatchUpUnderLock();
            return Array.AsReadOnly(attempts.Select(attempt => _attached[attempt]).ToArray());
        }
    }

    /// <summary>
    /// Returns the recorded attempts without a successful response (no response, or a status of 400 and above), in recording order, as the same
    /// instances <see cref="Requests"/> lists (ADR 0012, amendment 12E).
    /// </summary>
    /// <returns>A new read-only list.</returns>
    internal IReadOnlyList<RecordedRestRequest> RefusedRequests()
    {
        lock (_gate)
        {
            CatchUpUnderLock();
            return Array.AsReadOnly(
                _projected.Where(static request => request.StatusCode is null or >= HttpStatusCode.BadRequest).ToArray()
            );
        }
    }

    private void CatchUpUnderLock()
    {
        foreach (var attempt in _journal.SnapshotFrom(_projected.Count))
        {
            var projected = RecordedRestRequest.From(attempt);
            _projected.Add(projected);
            if (attempt.InteractionId is not null)
            {
                _attached.Add(attempt, projected);
            }
        }
    }
}
