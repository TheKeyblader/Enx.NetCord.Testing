using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest;

/// <summary>A resolved, authorized request handed to a route handler. Values are detached from the HTTP stack.</summary>
internal sealed class FakeRestRequest
{
    internal FakeRestRequest(
        RouteOperation operation,
        IReadOnlyDictionary<string, string> routeParameters,
        IReadOnlyList<KeyValuePair<string, string>> query,
        RestRequestBody? body,
        RestCaller caller,
        FakeDiscordState state,
        object? payload = null,
        string? auditLogReason = null,
        string? locale = null,
        ResolvedRouteScope? scope = null,
        IReadOnlyDictionary<string, ulong>? routeIds = null,
        object? queryPayload = null
    )
    {
        _routeIds = routeIds;
        _queryPayload = queryPayload;
        Operation = operation;
        RouteParameters = routeParameters;
        Query = query;
        Body = body;
        Caller = caller;
        State = state;
        Payload = payload;
        AuditLogReason = auditLogReason;
        Locale = locale;
        _scope = scope;
    }

    private readonly ResolvedRouteScope? _scope;
    private readonly IReadOnlyDictionary<string, ulong>? _routeIds;
    private readonly object? _queryPayload;

    /// <summary>
    /// Gets an ID of the path that step 2 bis a already parsed (ADR 0005, amendment 05I, § 1): every Snowflake parameter of the template of a
    /// route that declares a scope. A validator of such a route reads its IDs here, not from <see cref="RouteParameters"/>.
    /// </summary>
    /// <param name="parameter">The template parameter name, such as <c>message_id</c>.</param>
    /// <returns>The parsed ID.</returns>
    /// <exception cref="InvalidOperationException">
    /// The binding declares no scope, or the template has no Snowflake parameter of that name (a binding bug).
    /// </exception>
    public ulong GetRouteId(string parameter) =>
        _routeIds is not null && _routeIds.TryGetValue(parameter, out var id)
            ? id
            : throw new InvalidOperationException(
                $"Operation '{Operation.Key}' has no parsed route ID '{parameter}'; only the Snowflake parameters of a route that declares a scope are parsed."
            );

    /// <summary>Returns the query the reader of the binding parsed at step 2 bis a, so that nothing reads the query again.</summary>
    /// <typeparam name="T">The type the reader returns.</typeparam>
    /// <returns>The parsed query.</returns>
    /// <exception cref="InvalidOperationException">The binding has no query reader that returns a <typeparamref name="T"/> (a binding bug).</exception>
    public T GetQueryPayload<T>() =>
        _queryPayload is T payload
            ? payload
            : throw new InvalidOperationException(
                $"Operation '{Operation.Key}' has no parsed query of type {typeof(T).Name}; check the query reader of its binding."
            );

    /// <summary>
    /// Gets the guild or channel the pipeline resolved (ADR 0005, amendments 05C and 05I): its parsed ID and, for a channel, the request schema
    /// it takes. A handler reads it here, and so does the validator of a <see cref="RouteScopeOrder.BeforeValidation"/> scope. The validator of
    /// a <see cref="RouteScopeOrder.AfterValidation"/> scope runs before it is resolved and reads the ID with <see cref="GetRouteId"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The binding of the operation declares no scope, or the scope is not resolved yet (a binding bug).
    /// </exception>
    public ResolvedRouteScope Scope =>
        _scope
        ?? throw new InvalidOperationException(
            $"Operation '{Operation.Key}' has no resolved scope; declare one on its binding with RouteScope.Channel(permissions) or "
                + "RouteScope.Guild(profile, order, permissions). In the validator of an AfterValidation scope it is not resolved yet, "
                + "read the ID with GetRouteId."
        );

    /// <summary>
    /// Reads the scope without throwing: for a hook that runs whatever the answer was (<see cref="RestInteractionAttacher"/>), where the scope is
    /// missing after a refused scope or on a binding that declares none.
    /// </summary>
    /// <param name="scope">The resolved scope when there is one.</param>
    /// <returns><see langword="true"/> when the pipeline resolved a scope for this request.</returns>
    public bool TryGetScope(out ResolvedRouteScope scope)
    {
        scope = _scope.GetValueOrDefault();
        return _scope is not null;
    }

    /// <summary>
    /// Gets the locale the requester asked for: the <c>X-Discord-Locale</c> header, else the most preferred tag of <c>Accept-Language</c>
    /// (<c>application-commands.mdx</c>, "Retrieving localized commands"), or <see langword="null"/> when neither was sent. The third source
    /// of the docs, the locale of the user's settings, does not exist for a bot.
    /// </summary>
    public string? Locale { get; }

    /// <summary>Gets the reason of the <c>X-Audit-Log-Reason</c> header, URL-decoded as Discord does, or <see langword="null"/> when the request had none or a blank one.</summary>
    public string? AuditLogReason { get; }

    /// <summary>Gets the matched operation.</summary>
    public RouteOperation Operation { get; }

    /// <summary>Gets the decoded route parameters by template name (not redacted: handlers need webhook tokens).</summary>
    public IReadOnlyDictionary<string, string> RouteParameters { get; }

    /// <summary>Gets the decoded query pairs in wire order, preserving repeated names.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Query { get; }

    /// <summary>Gets the content, or <see langword="null"/> when the request had none.</summary>
    public RestRequestBody? Body { get; }

    /// <summary>Gets the identified caller.</summary>
    public RestCaller Caller { get; }

    /// <summary>Gets the detached input produced by the operation's validator, or <see langword="null"/> when it has none.</summary>
    /// <remarks>Immutable: the pipeline attaches the payload by creating a new request with <see cref="WithPayload"/> once validation succeeds.</remarks>
    public object? Payload { get; }

    /// <summary>Gets the fake's clock.</summary>
    public TimeProvider TimeProvider => State.Clock;

    /// <summary>
    /// Gets the fake's state. A handler asks it for one coherent operation (ADR 0005) and never keeps what it returns:
    /// the state hands out detached snapshots only.
    /// </summary>
    public FakeDiscordState State { get; }

    /// <summary>Returns a copy of this request that carries the payload produced by the operation's validator.</summary>
    /// <param name="payload">The validated payload.</param>
    /// <returns>A new request; this instance is left unchanged.</returns>
    internal FakeRestRequest WithPayload(object? payload) =>
        new(Operation, RouteParameters, Query, Body, Caller, State, payload, AuditLogReason, Locale, _scope, _routeIds, _queryPayload);

    /// <summary>Returns a copy of this request that carries what step 2 bis a parsed: the IDs of the path and the query.</summary>
    /// <param name="routeIds">The parsed Snowflake parameters by template name.</param>
    /// <param name="queryPayload">What the query reader of the binding returned, or <see langword="null"/> without one.</param>
    /// <returns>A new request; this instance is left unchanged.</returns>
    internal FakeRestRequest WithRouteForm(IReadOnlyDictionary<string, ulong> routeIds, object? queryPayload) =>
        new(Operation, RouteParameters, Query, Body, Caller, State, Payload, AuditLogReason, Locale, _scope, routeIds, queryPayload);

    /// <summary>Returns a copy of this request that carries the scope the pipeline resolved (step 2 bis or 3 bis).</summary>
    /// <param name="scope">The resolved scope.</param>
    /// <returns>A new request; this instance is left unchanged.</returns>
    internal FakeRestRequest WithScope(ResolvedRouteScope scope) =>
        new(Operation, RouteParameters, Query, Body, Caller, State, Payload, AuditLogReason, Locale, scope, _routeIds, _queryPayload);

    /// <summary>Returns the payload the validator parsed, so the handler never re-reads the body.</summary>
    /// <typeparam name="T">The payload type the operation's validator returns.</typeparam>
    /// <returns>The payload.</returns>
    /// <exception cref="InvalidOperationException">The operation has no validator payload of type <typeparamref name="T"/> (a binding bug).</exception>
    public T GetPayload<T>() =>
        Payload is T payload
            ? payload
            : throw new InvalidOperationException(
                $"Operation '{Operation.Key}' has no validated payload of type {typeof(T).Name}; check that its validator returns one."
            );

    /// <summary>Returns the first value of a query parameter, or <see langword="null"/>.</summary>
    /// <param name="name">The parameter name.</param>
    /// <returns>The value, if present.</returns>
    public string? GetQuery(string name)
    {
        foreach (var pair in Query)
        {
            if (string.Equals(pair.Key, name, StringComparison.Ordinal))
            {
                return pair.Value;
            }
        }

        return null;
    }
}
