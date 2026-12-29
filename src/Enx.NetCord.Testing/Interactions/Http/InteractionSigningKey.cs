using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Enx.NetCord.Testing.Interactions.Http;

/// <summary>
/// A key pair that signs the HTTP interactions of a fake (ADR 0010): derived from the application ID, without randomness, so the same
/// application has the same key and the same request the same signature.
/// </summary>
/// <remarks>
/// A throwaway key: its private half follows from a public ID. It proves nothing outside a test, see <see cref="Ed25519"/>. The key is computed
/// once, at the first use, by whichever thread comes first.
/// </remarks>
internal sealed class InteractionSigningKey
{
    /// <summary>What precedes the application ID in the text the seed is hashed from; a change of the formula changes <c>v1</c>.</summary>
    private const string SeedPrefix = "Enx.NetCord.Testing/ed25519/v1/";

    private readonly Lazy<Ed25519.Key> _key;

    private InteractionSigningKey(string seedText) =>
        _key = new(() => Ed25519.CreateKey(SHA256.HashData(Encoding.UTF8.GetBytes(seedText))));

    /// <summary>Gets the public key, 64 lowercase hexadecimal characters, as the developer portal shows it.</summary>
    internal string PublicKey => Convert.ToHexStringLower(_key.Value.PublicKey);

    /// <summary>Gives the key pair of a fake.</summary>
    /// <param name="applicationId">The ID of the application of the fake.</param>
    /// <returns>The key pair.</returns>
    internal static InteractionSigningKey ForApplication(ulong applicationId) => new(SeedText(applicationId));

    /// <summary>Gives a key pair that is not the one of the fake: its signatures are well formed, and refused by the bot.</summary>
    /// <param name="applicationId">The ID of the application of the fake.</param>
    /// <returns>The other key pair.</returns>
    internal static InteractionSigningKey ForeignTo(ulong applicationId) => new(SeedText(applicationId) + "/invalid");

    /// <summary>Signs a request as Discord does: the timestamp, then the body (<c>interactions/overview.mdx</c>).</summary>
    /// <param name="timestamp">The value of <c>X-Signature-Timestamp</c>.</param>
    /// <param name="body">The bytes of the body, exactly as they are sent.</param>
    /// <returns>The value of <c>X-Signature-Ed25519</c>, 128 lowercase hexadecimal characters.</returns>
    internal string Sign(string timestamp, ReadOnlySpan<byte> body)
    {
        byte[] message = [.. Encoding.UTF8.GetBytes(timestamp), .. body];
        return Convert.ToHexStringLower(Ed25519.Sign(_key.Value, message));
    }

    private static string SeedText(ulong applicationId) => SeedPrefix + applicationId.ToString(CultureInfo.InvariantCulture);
}
