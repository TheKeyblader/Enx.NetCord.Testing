using System.Buffers.Binary;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Tests.Rest.Emojis;

/// <summary>Images for the emoji and sticker routes. The fake reads their headers only, so they are not complete pictures.</summary>
internal static class EmojisTestSupport
{
    /// <summary>A still PNG signature followed by a few bytes.</summary>
    public static byte[] Png { get; } = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    /// <summary>A GIF header.</summary>
    public static byte[] Gif { get; } = [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0];

    /// <summary>A WebP with the extended header, with or without the animation flag.</summary>
    public static byte[] WebP(bool animated)
    {
        var bytes = new byte[30];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 22);
        "WEBPVP8X"u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 10);
        bytes[20] = animated ? (byte)0x02 : (byte)0;
        return bytes;
    }

    /// <summary>A PNG emoji image.</summary>
    public static ImageProperties PngImage => new(ImageFormat.Png, Png);
}
