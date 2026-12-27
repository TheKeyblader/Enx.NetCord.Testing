using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Enx.NetCord.Testing.Rest;

/// <summary>A decoded Discord "image data" value.</summary>
/// <param name="Format">The declared format, the text after <c>data:image/</c> (<c>png</c>, <c>jpg</c>, <c>gif</c>…).</param>
/// <param name="Bytes">The decoded bytes.</param>
internal readonly record struct DecodedImage(string Format, ReadOnlyMemory<byte> Bytes)
{
    /// <summary>
    /// Gets whether Discord treats the image as animated: a GIF by its declared type, a WebP when its header says it is (observed for an
    /// animated WebP emoji, UR-078). No other format is looked into: an animated PNG or AVIF is taken for a still one.
    /// </summary>
    public bool IsAnimated => Format == "gif" || IsAnimatedWebP(Bytes.Span);

    // RIFF <size> WEBP VP8X <size> <flags>: the animation bit of the extended header (WebP container specification).
    private static bool IsAnimatedWebP(ReadOnlySpan<byte> bytes) =>
        bytes.Length > 20
        && bytes.StartsWith("RIFF"u8)
        && bytes[8..].StartsWith("WEBPVP8X"u8)
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]) >= 10
        && (bytes[20] & 0x02) != 0;
}

/// <summary>Reads Discord "image data" (<c>data:image/png;base64,...</c>) and derives the hash Discord would store.</summary>
internal static class ImageData
{
    private const string Prefix = "data:image/";
    private const string Base64Marker = ";base64,";

    /// <summary>
    /// Decodes an image data URI: a base64 PNG, JPEG (<c>jpeg</c> or NetCord's <c>jpg</c>), GIF or WebP, and AVIF when
    /// <paramref name="allowAvif"/> is set (documented for emojis only). The image content itself is not decoded.
    /// </summary>
    /// <param name="value">The value sent by the client.</param>
    /// <param name="allowAvif">Whether <c>data:image/avif</c> is accepted.</param>
    /// <param name="image">The declared format and the bytes when the value is valid.</param>
    /// <returns><see langword="true"/> when the value is an image data URI with at least one byte.</returns>
    public static bool TryDecode(string value, bool allowAvif, out DecodedImage image)
    {
        image = default;
        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var marker = value.IndexOf(Base64Marker, Prefix.Length, StringComparison.Ordinal);
        if (marker < 0)
        {
            return false;
        }

        var format = value[Prefix.Length..marker];
        // NetCord writes a JPEG as `jpg` (ImageUrl.GetFormatBytes), the docs say `jpeg`: both are accepted.
        if (format is not ("png" or "jpeg" or "jpg" or "gif" or "webp") && !(allowAvif && format == "avif"))
        {
            return false;
        }

        var base64 = value.AsSpan(marker + Base64Marker.Length);
        var buffer = new byte[(base64.Length / 4 * 3) + 3];
        if (!Convert.TryFromBase64Chars(base64, buffer, out var written) || written == 0)
        {
            return false;
        }

        image = new DecodedImage(format, buffer.AsMemory(0, written));
        return true;
    }

    /// <summary>
    /// Validates an image data URI and derives a deterministic asset hash from its bytes: 32 lowercase hex digits
    /// (the shape of a Discord hash), prefixed with <c>a_</c> for a GIF. The image content itself is not decoded.
    /// </summary>
    /// <param name="value">The value sent by the client.</param>
    /// <param name="hash">The asset hash when the value is valid.</param>
    /// <returns><see langword="true"/> when the value is a base64 PNG, JPEG, GIF or WebP data URI.</returns>
    public static bool TryGetHash(string value, out string hash)
    {
        hash = string.Empty;
        if (!TryDecode(value, allowAvif: false, out var image))
        {
            return false;
        }

        var digest = SHA256.HashData(image.Bytes.Span);
        var hex = Convert.ToHexStringLower(digest.AsSpan(0, 16));
        hash = image.Format == "gif" ? "a_" + hex : hex;
        return true;
    }
}
