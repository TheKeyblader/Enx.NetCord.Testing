using System.Net;

namespace Enx.NetCord.Testing.Rest;

/// <summary>Handles one implemented REST operation after authentication, structural reading and interception.</summary>
/// <param name="request">The detached request, including decoded route parameters.</param>
/// <param name="cancellationToken">The token of the transport attempt.</param>
/// <returns>A business success or a <see cref="DiscordError"/>; handlers never build raw HTTP responses.</returns>
internal delegate ValueTask<RestResult> RestRouteHandler(FakeRestRequest request, CancellationToken cancellationToken);

/// <summary>
/// Notes, with the resource it concerns, an attempt the pipeline answered itself because the handler was not called: a body the structural
/// validation rejected, or an attempt an interception rule answered with an error or a 429. Called at the recording step (step 6 of ADR 0005),
/// once per attempt, after the instant of the journal entry is read and before the entry is added; never for an attempt the handler saw.
/// </summary>
/// <param name="request">The detached request; its payload is the validated one only when the attempt was intercepted.</param>
/// <param name="status">The HTTP status that was answered.</param>
/// <param name="code">The Discord JSON code that was answered, or zero (a 429 has none).</param>
/// <param name="at">The instant read for the journal entry.</param>
internal delegate void RestRefusalRecorder(FakeRestRequest request, HttpStatusCode status, int code, DateTimeOffset at);

/// <summary>Binds a handler, and its optional structural validator, to the exact <c>METHOD /template</c> key of one inventoried operation.</summary>
/// <param name="Key">The operation key, as in <see cref="RouteOperation.Key"/>.</param>
/// <param name="Handler">The handler.</param>
/// <param name="Validator">
/// The structural validator, run after the body is read and before an interception rule is taken
/// (see <see cref="RestRequestValidator"/>); <see langword="null"/> when the operation has nothing to validate.
/// </param>
/// <param name="RefusalRecorder">
/// Notes an attempt the pipeline refused before the handler (see <see cref="RestRefusalRecorder"/>); <see langword="null"/> for the operations
/// that keep no such observation, which is every operation but the interaction callback (ADR 0007, amendment 07B, § 5).
/// </param>
/// <param name="Scope">
/// The guild or channel the route resolves, access included, at step 2 bis, before the validator runs (ADR 0005, amendment 05C);
/// <see langword="null"/> for a route that has none (every route that is not under <c>/channels/{channel_id}</c> or <c>/guilds/{guild_id}</c>,
/// and, until PAR-ERR-03B to 03D, those too).
/// </param>
internal sealed record RouteBinding(
    string Key,
    RestRouteHandler Handler,
    RestRequestValidator? Validator = null,
    RestRefusalRecorder? RefusalRecorder = null,
    RouteScope? Scope = null)
{
    /// <summary>Creates a binding from a synchronous handler.</summary>
    /// <param name="key">The operation key.</param>
    /// <param name="handler">The handler.</param>
    /// <param name="validator">The optional structural validator whose payload the handler reads with <see cref="FakeRestRequest.GetPayload{T}"/>.</param>
    /// <param name="refusalRecorder">The optional note of an attempt the pipeline refused before the handler.</param>
    /// <param name="scope">The optional scope the pipeline resolves before it validates; the validator then reads <see cref="FakeRestRequest.Scope"/>.</param>
    /// <returns>The binding.</returns>
    public static RouteBinding Of(
        string key,
        Func<FakeRestRequest, RestResult> handler,
        RestRequestValidator? validator = null,
        RestRefusalRecorder? refusalRecorder = null,
        RouteScope? scope = null)
        => new(key, (request, _) => ValueTask.FromResult(handler(request)), validator, refusalRecorder, scope);
}
