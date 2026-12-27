using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Rest;

/// <summary>A request the tool wants to send; the transport adds the credentials and the host.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">
/// The path after <c>/api/v10</c>, IDs and tokens resolved, no query. With the method it makes the key of the quota bucket: the channel,
/// guild and webhook IDs are kept, the other IDs erased.
/// </param>
/// <param name="RouteTemplate">The path with aliases (<c>/channels/{channel}</c>), for the journal and the messages.</param>
/// <param name="Query">Query parameters.</param>
/// <param name="Headers">Extra headers from the inclusion list.</param>
/// <param name="Body">The JSON body text, or <see langword="null"/>.</param>
/// <param name="Auth">Who authenticates it.</param>
/// <param name="Step">The step number, or <c>setup</c>, <c>cleanup</c>, <c>preflight</c>.</param>
/// <param name="Expect429">True when the step expects a 429: it is then a result, never replayed.</param>
/// <param name="ExpectedStatuses">Every status the step anticipates; an unexpected 401 stops the run.</param>
/// <param name="IsCleanup">True for a cleanup request, which still runs after the run was stopped.</param>
internal sealed record ProbeRestRequest(
    HttpMethod Method,
    string Path,
    string RouteTemplate,
    IReadOnlyList<KeyValuePair<string, string>> Query,
    IReadOnlyList<KeyValuePair<string, string>> Headers,
    string? Body,
    ProbeAuth Auth,
    string Step,
    bool Expect429 = false,
    IReadOnlySet<int>? ExpectedStatuses = null,
    bool IsCleanup = false
)
{
    /// <summary>
    /// Called with a 2xx response <b>before</b> its <c>rest</c> entry is journaled, so that the caller records what the request
    /// created (and how to remove it) even when the entry cannot be written (the redaction fuse, a full disk). A transport that
    /// does not journal may ignore it: the caller applies the response again when it gets it, and records it once.
    /// </summary>
    public Action<ProbeRestResponse>? OnSuccess { get; init; }

    /// <summary>Told by the transport how far the request went, for a caller whose send throws.</summary>
    public SendTrace? Trace { get; init; }

    /// <summary>Files sent with the request, as <c>files[n]</c> beside <see cref="Body"/> as <c>payload_json</c>.</summary>
    public IReadOnlyList<ProbeFile> Files { get; init; } = [];

    /// <summary>A body given as bytes, instead of <see cref="Body"/>.</summary>
    public ProbeRawBytes? RawBytes { get; init; }

    /// <summary>A form of named fields and one file, instead of <see cref="Body"/> and <see cref="Files"/>.</summary>
    public ProbeForm? Form { get; init; }

    /// <summary>The named exception of the step, which the guard checks against the values that leave.</summary>
    public SendExemption? Exemption { get; init; }

    /// <summary>Who wrote the request: <c>raw</c> (the tool) or <c>netcord</c> (NetCord's own client).</summary>
    public string Via { get; init; } = "raw";

    /// <summary>
    /// When the interaction whose token the route carries came in (a timestamp of the clock of the run): the entry then says
    /// <c>since_interaction_ms</c>, for the rule of the 3 s.
    /// </summary>
    public long? InteractionReceivedAt { get; init; }
}

/// <summary>
/// How far one request went: held by the transport, left, or answered. A transport that tells nothing leaves the doubt, and so
/// does a request that left and got no answer.
/// </summary>
internal sealed class SendTrace
{
    private enum State
    {
        Untold,
        Held,
        Left,
        Answered,
    }

    private State _state;
    private int _status;

    /// <summary>The transport has the request (or its next attempt) and has not sent it.</summary>
    public void Held() => _state = State.Held;

    /// <summary>An attempt is leaving.</summary>
    public void Left() => _state = State.Left;

    /// <summary>The attempt got this status.</summary>
    public void Answered(int status) => (_state, _status) = (State.Answered, status);

    /// <summary>
    /// False only when the request surely changed nothing: the run stopped on it (<see cref="ProbeAbortException"/>: a 401, a
    /// spent budget), it never left, or Discord refused it (a 3xx or a 4xx).
    /// </summary>
    public bool MayHaveTakenEffect(Exception exception) =>
        exception is not ProbeAbortException
        && _state switch
        {
            State.Held => false,
            State.Answered => _status is < 300 or >= 500,
            _ => true,
        };
}

/// <summary>Why a request did not produce a response.</summary>
internal enum RestFailure
{
    /// <summary>It did: there is a response.</summary>
    None,

    /// <summary>A guard refused the request; it was not sent.</summary>
    Refused,

    /// <summary>The network failed; the request is not replayed.</summary>
    Network,

    /// <summary>A 429 that is not replayed any further, or a quota wait longer than the run sits through.</summary>
    RateLimited,
}

/// <summary>A request held by a quota for longer than the run waits: it was not sent.</summary>
internal sealed class ProbeQuotaException(string message) : Exception(message);

/// <summary>What came back.</summary>
/// <param name="Status">The HTTP status (0 when there is none).</param>
/// <param name="Headers">Every response header, names in lower case.</param>
/// <param name="BodyText">The raw body.</param>
/// <param name="Json">The parsed body, or <see langword="null"/> when it is not JSON.</param>
/// <param name="ElapsedMs">Duration of the last attempt.</param>
/// <param name="Attempts">How many times the request was sent.</param>
/// <param name="Failure">Why there is no usable response.</param>
/// <param name="FailureReason">A sentence for the journal.</param>
/// <param name="JournalSeq">The <c>seq</c> of the journal entry of the last attempt, the evidence of an expectation.</param>
internal sealed record ProbeRestResponse(
    int Status,
    IReadOnlyDictionary<string, string> Headers,
    string BodyText,
    JsonNode? Json,
    long ElapsedMs,
    int Attempts,
    RestFailure Failure = RestFailure.None,
    string? FailureReason = null,
    long JournalSeq = 0
)
{
    /// <summary>The body as a document, or <see langword="null"/> when it is empty or not JSON.</summary>
    public static JsonNode? ParseBody(string text)
    {
        try
        {
            return text.Length == 0 ? null : JsonNode.Parse(Journal.LoneSurrogates.Readable(text));
        }
        catch (System.Text.Json.JsonException)
        {
            return null; // Not JSON: the raw text stays available.
        }
    }

    /// <summary>A response that is a failure.</summary>
    public static ProbeRestResponse Failed(RestFailure failure, string reason, int attempts = 0, int status = 0) =>
        new(status, new Dictionary<string, string>(), string.Empty, null, 0, attempts, failure, reason);
}

/// <summary>The one way the tool sends REST requests; tests replace it.</summary>
internal interface IProbeRestTransport
{
    /// <summary>Sends a request. Throws <see cref="ProbeAbortException"/> when the run must stop.</summary>
    Task<ProbeRestResponse> SendAsync(ProbeRestRequest request, CancellationToken cancellationToken);
}

/// <summary>A guard refused a request before it left.</summary>
internal sealed class ProbeGuardException(string message) : Exception(message);

/// <summary>The run must stop (invalid-response budget, an unexpected 401, a redaction failure…).</summary>
internal sealed class ProbeAbortException(string message) : Exception(message);
