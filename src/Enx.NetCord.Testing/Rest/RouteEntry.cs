using System.Security.Cryptography;
using System.Text;

namespace Enx.NetCord.Testing.Rest;

/// <summary>An inventoried operation with its optional handler and rate limit bucket.</summary>
internal sealed class RouteEntry
{
    internal RouteEntry(
        RouteOperation operation,
        RestRouteHandler? handler,
        RestRequestValidator? validator = null,
        RestRefusalRecorder? refusalRecorder = null,
        RouteScope? scope = null,
        RestInteractionAttacher? interactionAttacher = null,
        RestQueryReader? queryReader = null,
        RestPrecondition? precondition = null
    )
    {
        QueryReader = queryReader;
        Precondition = precondition;
        Operation = operation;
        Handler = handler;
        Validator = validator;
        RefusalRecorder = refusalRecorder;
        Scope = scope;
        InteractionAttacher = interactionAttacher;
        Bucket = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(operation.Key)));
    }

    /// <summary>Gets the operation.</summary>
    public RouteOperation Operation { get; }

    /// <summary>Gets the handler, or <see langword="null"/> when the fake does not implement the operation yet.</summary>
    public RestRouteHandler? Handler { get; }

    /// <summary>Gets the structural validator, or <see langword="null"/> when the operation has none.</summary>
    public RestRequestValidator? Validator { get; }

    /// <summary>Gets the note of an attempt the pipeline refused before the handler, or <see langword="null"/> when the operation keeps none.</summary>
    public RestRefusalRecorder? RefusalRecorder { get; }

    /// <summary>
    /// Gets the scope, resolved before or after the validation (<see cref="RouteScope.Order"/>), or <see langword="null"/> when the operation
    /// has none.
    /// </summary>
    public RouteScope? Scope { get; }

    /// <summary>Gets the reader of the query of a scoped route (step 2 bis a), or <see langword="null"/> when the operation has none.</summary>
    public RestQueryReader? QueryReader { get; }

    /// <summary>Gets the refusal that comes before the scope (step 2 bis b), or <see langword="null"/> when the operation has none.</summary>
    public RestPrecondition? Precondition { get; }

    /// <summary>Gets the note of the interaction an answered attempt belongs to, or <see langword="null"/> when the operation is attached to none.</summary>
    public RestInteractionAttacher? InteractionAttacher { get; }

    /// <summary>Gets the <c>X-RateLimit-Bucket</c> value: lower-case hexadecimal SHA-256 of the UTF-8 operation key.</summary>
    public string Bucket { get; }
}
