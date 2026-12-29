using System.Net;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The delivery of an interaction to the HTTP endpoint of the bot (ADR 0010, § 3): from the creation of the interaction until its response is
/// settled. Only an interaction of <see cref="InteractionDelivery.Http"/> has one. Read and written under the lock of the state only.
/// </summary>
/// <remarks>
/// While it is in progress and the interaction has no initial response, a request of the bot to a token route of the interaction waits for
/// <see cref="Released"/>: the responder of NetCord hands over to the module before the test has read the HTTP response, so the request would
/// otherwise be refused (<c>10015</c>) for a response the bot already sent.
/// </remarks>
internal sealed class HttpInteractionDelivery
{
    private readonly TaskCompletionSource _released = NewSignal();

    /// <summary>Gets whether the response of the endpoint is not settled yet.</summary>
    internal bool InProgress { get; private set; } = true;

    /// <summary>Gets the signal the held requests wait for: an initial response was accepted, or the delivery is settled. It never faults.</summary>
    internal Task Released => _released.Task;

    /// <summary>
    /// Gets the requests held during the delivery (<c>METHOD /template</c>), in order. A trace for the diagnostics: a request stays in it once
    /// released, or once the bot canceled it.
    /// </summary>
    internal List<string> HeldRequests { get; } = [];

    /// <summary>Gets or sets the status the endpoint answered with, or <see langword="null"/> as long as (or when) it did not answer.</summary>
    internal HttpStatusCode? EndpointStatusCode { get; set; }

    /// <summary>Lets the held requests go: they are judged again, once the lock is released.</summary>
    internal void Release() => _released.TrySetResult();

    /// <summary>Ends the delivery and lets the held requests go; without effect the second time.</summary>
    internal void Settle()
    {
        InProgress = false;
        Release();
    }

    // The only factory of the signal: completed under the lock of the state, it must never run a held request there
    // (Architecture/AsynchronousContinuationsTests checks the option).
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
