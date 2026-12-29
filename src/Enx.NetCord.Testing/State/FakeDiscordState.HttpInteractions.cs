using System.Collections.Immutable;
using System.Net;

namespace Enx.NetCord.Testing.State;

// The delivery of an interaction to the HTTP endpoint of the bot (M5-02; ADR 0010, § 3): the PING, the requests to the token routes held until
// the response of the endpoint is settled, and the status it answered with.
internal sealed partial class FakeDiscordState
{
    /// <summary>The ID of the system user of Discord, who a <c>PING</c> comes from (hypothesis, UR-220). It is no user of the fake.</summary>
    internal const ulong DiscordSystemUserId = 643945264868098049;

    // Set once by the disposal of the fake: nothing is held any more, even for an interaction created in the meantime.
    private bool _httpDeliveriesClosed;

    /// <summary>
    /// Creates the interaction of a <c>PING</c>, the check Discord makes of an endpoint: no channel, no guild, no user of the fake. It is an
    /// interaction like the others for the initial response (only a callback 1 is allowed) and for the token routes, but it publishes no fact:
    /// Discord sends it over HTTP only, and the Gateway has nothing to say about it.
    /// </summary>
    /// <returns>The interaction, its delivery in progress.</returns>
    /// <exception cref="InvalidOperationException">The fake has no bot identity, or the generator violates its contract; nothing is committed.</exception>
    internal InteractionSnapshot CreatePingInteraction()
    {
        lock (_gate)
        {
            InteractionBotIdUnderLock();
            var now = ReadClock();
            var id = ResolveNewId(null, now);
            _assigned.Add(id);
            var ordinal = NextOrdinal();
            var snapshot = new InteractionSnapshot(
                id,
                CreateInteractionToken(id, ordinal),
                InteractionKind.Ping,
                CommandType: 0,
                CommandId: 0,
                CommandName: string.Empty,
                GroupName: null,
                SubcommandName: null,
                DiscordSystemUserId,
                ChannelId: 0,
                GuildId: null,
                Locale: string.Empty,
                InteractionDelivery.Http,
                now,
                ordinal
            )
            {
                Context = BotDmInteractionContext,
                Owners = default,
                AppPermissions = BotDmPermissions,
                MaySendTts = false,
            };
            _interactions.Add(id, new InteractionEntity(snapshot, [], []));
            _interactionIdsByToken.Add(snapshot.Token, id);
            return snapshot;
        }
    }

    /// <summary>
    /// Holds a request to a token route of an interaction whose HTTP response is still on its way (ADR 0010, § 3): one that would be refused
    /// with <see cref="InteractionWebhookRefusal.NotAcknowledged"/> while the delivery is in progress. The request enters the trace and wakes the
    /// waiters of the interactions. The caller waits for the returned signal outside any lock, then runs the ordinary operation, which judges
    /// everything again.
    /// </summary>
    /// <param name="webhookId">The <c>webhook_id</c> of the route.</param>
    /// <param name="token">The token of the route.</param>
    /// <param name="operation">The operation, <c>METHOD /template</c>, for the trace.</param>
    /// <returns>
    /// The signal to wait for, or <see langword="null"/> when nothing is held: another webhook, an unknown or expired token, an interaction
    /// already answered, or one that is not being delivered over HTTP.
    /// </returns>
    internal Task? HoldInteractionTokenRequest(ulong webhookId, string token, string operation)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(operation);

        lock (_gate)
        {
            // The delivery first: the other paths leave here, before the clock is read.
            if (
                _httpDeliveriesClosed
                || !_interactionIdsByToken.TryGetValue(token, out var interactionId)
                || _interactions[interactionId].HttpDelivery is not { InProgress: true } delivery
                || ResolveInteractionTokenUnderLock(webhookId, token, ReadClock(), out _) is not InteractionWebhookRefusal.NotAcknowledged
            )
            {
                return null;
            }

            delivery.HeldRequests.Add(operation);
            SignalInteractionsObservedUnderLock();
            return delivery.Released;
        }
    }

    /// <summary>Keeps, with its interaction, the status the endpoint answered with: an observation, which wakes the waiters of the interactions.</summary>
    /// <param name="interactionId">The interaction delivered.</param>
    /// <param name="status">The status.</param>
    internal void RecordInteractionEndpointStatus(ulong interactionId, HttpStatusCode status)
    {
        lock (_gate)
        {
            HttpDeliveryUnderLock(interactionId).EndpointStatusCode = status;
            SignalInteractionsObservedUnderLock();
        }
    }

    /// <summary>
    /// Settles the delivery of an interaction: the requests still held are released, nothing is held any more, and the waiters of the
    /// interactions wake.
    /// </summary>
    /// <param name="interactionId">The interaction delivered.</param>
    /// <returns>The trace: every request held during the delivery (<c>METHOD /template</c>), released or canceled since or not.</returns>
    internal ImmutableArray<string> SettleInteractionDelivery(ulong interactionId)
    {
        lock (_gate)
        {
            var delivery = HttpDeliveryUnderLock(interactionId);
            delivery.Settle();
            SignalInteractionsObservedUnderLock();
            return [.. delivery.HeldRequests];
        }
    }

    /// <summary>Settles every delivery in progress and holds nothing any more; called once, by the disposal of the fake.</summary>
    internal void CloseInteractionDeliveries()
    {
        lock (_gate)
        {
            _httpDeliveriesClosed = true;
            foreach (var interaction in _interactions.Values)
            {
                interaction.HttpDelivery?.Settle();
            }

            SignalInteractionsObservedUnderLock();
        }
    }

    /// <summary>
    /// The requests held so far for an interaction (<c>METHOD /template</c>), with the signal of its next observable change, taken under the
    /// same lock: for tests, which wait for a held request without polling.
    /// </summary>
    /// <param name="interactionId">The interaction delivered.</param>
    /// <param name="changed">Completed by the next observable change of an interaction.</param>
    /// <returns>The trace.</returns>
    internal ImmutableArray<string> GetHeldInteractionRequests(ulong interactionId, out Task changed)
    {
        lock (_gate)
        {
            changed = _interactionsObserved.Task;
            return [.. HttpDeliveryUnderLock(interactionId).HeldRequests];
        }
    }

    private HttpInteractionDelivery HttpDeliveryUnderLock(ulong interactionId) =>
        _interactions.TryGetValue(interactionId, out var interaction) && interaction.HttpDelivery is { } delivery
            ? delivery
            : throw new InvalidOperationException($"The interaction {interactionId} is not delivered over HTTP by this fake.");
}
