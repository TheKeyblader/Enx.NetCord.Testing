namespace Enx.NetCord.Testing;

/// <summary>Configures one interaction delivered to the HTTP endpoint of the bot.</summary>
public sealed class HttpInteractionOptions
{
    /// <summary>Gets what the signature headers of the request carry. Defaults to <see cref="HttpInteractionSignature.Valid"/>.</summary>
    /// <remarks>
    /// With another value the endpoint must refuse the request: read its status in <see cref="InteractionResult.EndpointStatusCode"/> (401 is
    /// expected). The body of its answer is never taken for a response to the interaction.
    /// </remarks>
    public HttpInteractionSignature Signature { get; init; }
}

/// <summary>What the signature headers carry: this fake's signature, a well-formed one from another key, or nothing.</summary>
public enum HttpInteractionSignature
{
    /// <summary>The signature of the fake, which <see cref="FakeDiscord.PublicKey"/> verifies.</summary>
    Valid = 0,

    /// <summary>
    /// A well-formed signature made with another key. Discord sends such requests from time to time, and removes the URL of an endpoint that
    /// accepts them.
    /// </summary>
    Invalid = 1,

    /// <summary>Neither <c>X-Signature-Ed25519</c> nor <c>X-Signature-Timestamp</c>.</summary>
    Missing = 2,
}
