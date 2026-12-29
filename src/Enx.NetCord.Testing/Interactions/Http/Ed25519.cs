using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;

namespace Enx.NetCord.Testing.Interactions.Http;

/// <summary>
/// Signs with Ed25519, transcribed from RFC 8032, § 5.1 (https://www.rfc-editor.org/rfc/rfc8032), because .NET has no Ed25519 type (ADR 0010).
/// </summary>
/// <remarks>
/// <b>Not for real cryptography.</b> It only signs the fake HTTP interactions of a test, with a throwaway key that anyone can derive from a
/// public application ID. It is written to be read next to the RFC: it is not constant time, so it leaks the key it signs with, and it neither
/// protects nor erases that key. Never sign anything else with it. It does not verify signatures: the bot under test does.
/// </remarks>
internal static class Ed25519
{
    /// <summary>The size of a private key, in bytes: the seed of RFC 8032, § 5.1.5.</summary>
    internal const int SeedSize = 32;

    /// <summary>The size of an encoded point, thus of a public key, in bytes.</summary>
    internal const int PublicKeySize = 32;

    /// <summary>The size of a signature, in bytes.</summary>
    internal const int SignatureSize = 64;

    // RFC 8032, § 5.1, table 1. The order of these fields matters: each initializer reads the ones above it.

    /// <summary>The prime of the field: 2^255 - 19.</summary>
    private static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;

    /// <summary>The order of the base point: 2^252 + 27742317777372353535851937790883648493.</summary>
    private static readonly BigInteger L = BigInteger.Pow(2, 252) + Decimal("27742317777372353535851937790883648493");

    /// <summary>Twice the constant <c>d</c> of the curve (-121665/121666), the only form the addition uses.</summary>
    private static readonly BigInteger TwoD = Mod(
        2 * Decimal("37095705934669439343138083508754565189542113879843219016388785533085940283555")
    );

    /// <summary>The neutral point, (0, 1).</summary>
    private static readonly Point Neutral = Point.FromAffine(BigInteger.Zero, BigInteger.One);

    /// <summary>The base point <c>B</c>.</summary>
    private static readonly Point B = Point.FromAffine(
        Decimal("15112221349535400772501151409588531511454012693041857206046113283949847762202"),
        Decimal("46316835694926478169428394003475163141307993866256225615783033603165251855960")
    );

    /// <summary>Expands a private key: its secret scalar, its prefix and its public key (RFC 8032, § 5.1.5).</summary>
    /// <param name="seed">The private key, 32 bytes.</param>
    /// <returns>The expanded key.</returns>
    internal static Key CreateKey(ReadOnlySpan<byte> seed)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(seed.Length, SeedSize, nameof(seed));

        // Step 1: the first half of the digest makes the scalar, the second half is the prefix of § 5.1.6.
        var digest = SHA512.HashData(seed);

        // Step 2, "prune the buffer": clear the three lowest bits and the highest one, set the second highest.
        digest[0] &= 0b1111_1000;
        digest[31] &= 0b0111_1111;
        digest[31] |= 0b0100_0000;

        // Steps 3 and 4.
        var scalar = LittleEndian(digest.AsSpan(0, 32));
        return new(scalar, digest[32..], Encode(Multiply(scalar, B)));
    }

    /// <summary>Signs a message (RFC 8032, § 5.1.6; for Ed25519, <c>dom2</c> is empty and <c>PH</c> is the identity).</summary>
    /// <param name="key">The expanded key.</param>
    /// <param name="message">The message.</param>
    /// <returns>The signature, 64 bytes.</returns>
    internal static byte[] Sign(Key key, ReadOnlySpan<byte> message)
    {
        // Steps 2 and 3.
        var r = HashToScalar(key.Prefix, [], message);
        var encodedR = Encode(Multiply(r, B));

        // Steps 4 and 5.
        var k = HashToScalar(encodedR, key.PublicKey, message);
        var s = (r + (k * key.Scalar)) % L;

        // Step 6: R, then S in little-endian.
        var signature = new byte[SignatureSize];
        encodedR.CopyTo(signature, 0);
        WriteLittleEndian(s, signature.AsSpan(PublicKeySize));
        return signature;
    }

    /// <summary>Computes <c>SHA-512(first || second || message) mod L</c>, the digest read as a little-endian integer.</summary>
    private static BigInteger HashToScalar(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, ReadOnlySpan<byte> message)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        hash.AppendData(first);
        hash.AppendData(second);
        hash.AppendData(message);
        return LittleEndian(hash.GetHashAndReset()) % L;
    }

    /// <summary>Computes <c>[scalar]point</c> by doublings and additions, from the highest bit.</summary>
    private static Point Multiply(BigInteger scalar, Point point)
    {
        var result = Neutral;
        for (var bit = (int)scalar.GetBitLength() - 1; bit >= 0; bit--)
        {
            result = Add(result, result);
            if (!((scalar >> bit) & BigInteger.One).IsZero)
            {
                result = Add(result, point);
            }
        }

        return result;
    }

    /// <summary>Adds two points (RFC 8032, § 5.1.4). The formulas are complete: they also double a point and accept the neutral one.</summary>
    private static Point Add(Point left, Point right)
    {
        var a = Mod((left.Y - left.X) * (right.Y - right.X));
        var b = Mod((left.Y + left.X) * (right.Y + right.X));
        var c = Mod(Mod(left.T * TwoD) * right.T);
        var d = Mod(2 * left.Z * right.Z);
        var e = b - a;
        var f = d - c;
        var g = d + c;
        var h = b + a;
        return new(Mod(e * f), Mod(g * h), Mod(f * g), Mod(e * h));
    }

    /// <summary>Encodes a point: <c>y</c> in little-endian, with the lowest bit of <c>x</c> as the highest bit (RFC 8032, § 5.1.2).</summary>
    private static byte[] Encode(Point point)
    {
        // § 5.1.1: the inverse of z is z^(p-2) mod p.
        var inverseZ = BigInteger.ModPow(point.Z, P - 2, P);
        var x = Mod(point.X * inverseZ);
        var y = Mod(point.Y * inverseZ);

        var encoded = new byte[PublicKeySize];
        WriteLittleEndian(y, encoded);
        if (!x.IsEven)
        {
            encoded[^1] |= 0b1000_0000;
        }

        return encoded;
    }

    /// <summary>Reduces a value modulo <c>p</c>, between 0 and <c>p</c> - 1: the remainder of .NET takes the sign of the dividend.</summary>
    private static BigInteger Mod(BigInteger value)
    {
        var remainder = value % P;
        return remainder.Sign < 0 ? remainder + P : remainder;
    }

    private static BigInteger LittleEndian(ReadOnlySpan<byte> bytes) => new(bytes, isUnsigned: true);

    /// <summary>Writes a value in little-endian; the high bytes it does not need stay zero in the new array of the caller.</summary>
    private static void WriteLittleEndian(BigInteger value, Span<byte> destination)
    {
        if (!value.TryWriteBytes(destination, out _, isUnsigned: true))
        {
            throw new InvalidOperationException("An Ed25519 value does not fit in 32 bytes.");
        }
    }

    private static BigInteger Decimal(string digits) => BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>A private key, expanded once for every signature it makes.</summary>
    /// <param name="scalar">The secret scalar <c>s</c>.</param>
    /// <param name="prefix">The second half of the digest of the seed.</param>
    /// <param name="publicKey">The public key <c>A</c>.</param>
    internal sealed class Key(BigInteger scalar, byte[] prefix, byte[] publicKey)
    {
        /// <summary>Gets the secret scalar <c>s</c>.</summary>
        internal BigInteger Scalar { get; } = scalar;

        /// <summary>Gets the second half of the digest of the seed, hashed before the message to make <c>r</c>.</summary>
        internal ReadOnlySpan<byte> Prefix => prefix;

        /// <summary>Gets the public key <c>A</c>, 32 bytes.</summary>
        internal ReadOnlySpan<byte> PublicKey => publicKey;
    }

    /// <summary>A point in extended homogeneous coordinates: <c>x = X/Z</c>, <c>y = Y/Z</c>, <c>x * y = T/Z</c> (RFC 8032, § 5.1.4).</summary>
    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z, BigInteger T)
    {
        internal static Point FromAffine(BigInteger x, BigInteger y) => new(x, y, BigInteger.One, Mod(x * y));
    }
}
