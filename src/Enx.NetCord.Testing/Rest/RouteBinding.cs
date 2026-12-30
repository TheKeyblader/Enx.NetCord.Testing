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

/// <summary>
/// Names the interaction an attempt belongs to, so that the journal entry can be found from the interaction (ADR 0007, § 4). Called once per
/// attempt that got an HTTP response, whether or not the handler was called, at the recording step (step 6 of ADR 0005): after the response
/// is known and before the journal entry is added, outside any state lock. It receives the detached request, whose
/// <see cref="FakeRestRequest.RouteParameters"/> still hold the real tokens that the journal entry masks, and must not throw.
/// </summary>
/// <param name="request">The detached request as the pipeline last saw it: its payload is the validated one when validation ran and passed.</param>
/// <returns>The ID of the interaction the attempt belongs to, or <see langword="null"/> when it belongs to none (an unknown interaction or token).</returns>
internal delegate ulong? RestInteractionAttacher(FakeRestRequest request);

/// <summary>
/// Reads the whole query of a route that declares a scope, at step 2 bis a, before the body and the scope (ADR 0005, amendment 05I, § 1):
/// types, bounds and required parameters. Reads neither the body nor the state.
/// </summary>
/// <param name="request">The detached request.</param>
/// <param name="errors">The collector shared with the IDs of the path: the reader adds every query error to it.</param>
/// <returns>The parsed query, read back with <see cref="FakeRestRequest.GetQueryPayload{T}"/>; ignored when <paramref name="errors"/> is not empty.</returns>
internal delegate object? RestQueryReader(FakeRestRequest request, FormErrors errors);

/// <summary>
/// Looks up, at step 2 bis b, a resource of the path that Discord judges before the access and before the body (ADR 0005, amendment 05I,
/// point 5). One state read that writes nothing and goes through no access check; only for an order that was observed.
/// </summary>
/// <param name="request">The detached request: the IDs of its path are read with <see cref="FakeRestRequest.GetRouteId"/>.</param>
/// <returns>The refusal to answer, or <see langword="null"/> when the resource exists.</returns>
internal delegate DiscordError? RestPrecondition(FakeRestRequest request);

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
/// The guild or channel the route resolves, access included, before or after the validator runs (<see cref="RouteScope.Order"/>; ADR 0005,
/// amendments 05C and 05I); <see langword="null"/> for a route that has none (every route that is not under <c>/channels/{channel_id}</c> or
/// <c>/guilds/{guild_id}</c>).
/// </param>
/// <param name="InteractionAttacher">
/// Names the interaction an answered attempt belongs to (see <see cref="RestInteractionAttacher"/>); <see langword="null"/> for the operations
/// that are not attached to an interaction, which is every operation but the interaction callback and the token routes of an interaction
/// webhook (M2-03B).
/// </param>
/// <param name="QueryReader">
/// Reads the query of a route that declares a scope, before the scope is resolved (see <see cref="RestQueryReader"/>); <see langword="null"/>
/// for a route without a query. Only a binding with a <paramref name="Scope"/> may declare one.
/// </param>
/// <param name="Precondition">
/// Refuses a request before its scope and its body (see <see cref="RestPrecondition"/>); <see langword="null"/> for every route but those
/// whose order was observed. Only a binding with a <paramref name="Scope"/> may declare one.
/// </param>
internal sealed record RouteBinding(
    string Key,
    RestRouteHandler Handler,
    RestRequestValidator? Validator = null,
    RestRefusalRecorder? RefusalRecorder = null,
    RouteScope? Scope = null,
    RestInteractionAttacher? InteractionAttacher = null,
    RestQueryReader? QueryReader = null,
    RestPrecondition? Precondition = null
)
{
    /// <summary>Creates a binding from a synchronous handler.</summary>
    /// <param name="key">The operation key.</param>
    /// <param name="handler">The handler.</param>
    /// <param name="validator">The optional structural validator whose payload the handler reads with <see cref="FakeRestRequest.GetPayload{T}"/>.</param>
    /// <param name="refusalRecorder">The optional note of an attempt the pipeline refused before the handler.</param>
    /// <param name="scope">
    /// The optional scope the pipeline resolves. Before the validation, the validator reads <see cref="FakeRestRequest.Scope"/>; after it
    /// (<see cref="RouteScopeOrder.AfterValidation"/>), the validator reads <see cref="FakeRestRequest.GetRouteId"/>.
    /// </param>
    /// <param name="interactionAttacher">The optional note of the interaction an answered attempt belongs to.</param>
    /// <param name="queryReader">The optional reader of the query of a scoped route, run before the body and the scope.</param>
    /// <param name="precondition">The optional refusal that comes before the scope and the body of a scoped route.</param>
    /// <returns>The binding.</returns>
    public static RouteBinding Of(
        string key,
        Func<FakeRestRequest, RestResult> handler,
        RestRequestValidator? validator = null,
        RestRefusalRecorder? refusalRecorder = null,
        RouteScope? scope = null,
        RestInteractionAttacher? interactionAttacher = null,
        RestQueryReader? queryReader = null,
        RestPrecondition? precondition = null
    ) =>
        new(
            key,
            (request, _) => ValueTask.FromResult(handler(request)),
            validator,
            refusalRecorder,
            scope,
            interactionAttacher,
            queryReader,
            precondition
        );
}
