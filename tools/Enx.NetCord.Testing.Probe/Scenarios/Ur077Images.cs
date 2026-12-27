namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// The images of the emoji points (UR-077 to UR-081), as the <c>data:</c> URIs the routes take: the smallest valid ones, written in
/// the code. Nothing is read from the disk; the journal keeps their type and length only, and the plan abbreviates the padded one.
/// </summary>
internal static class EmojiImages
{
    /// <summary>A transparent PNG of 1 by 1 pixel.</summary>
    public const string Png =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";

    // Header and screen of 1 x 1 with two colours, the loop extension, then two frames of one pixel each.
    private const string GifHex =
        "47494638396101000100800000000000FFFFFF"
        + "21FF0B4E45545343415045322E300301000000"
        + "21F904000A000000"
        + "2C000000000100010000"
        + "0202440100"
        + "21F904000A000000"
        + "2C000000000100010000"
        + "02024C0100"
        + "3B";

    // RIFF WEBP, VP8X with the animation flag on a canvas of 1 x 1, ANIM, then two ANMF frames holding the same VP8L pixel.
    private const string WebpFrame =
        "414E4D4626000000" // ANMF of 38 bytes
        + "000000000000000000000000" // position and size minus one
        + "64000000" // 100 ms, no flag
        + "5650384C0D000000"
        + "2F00000010071011118888FE0700";

    private const string WebpHex =
        "524946468000000057454250" + "565038580A00000002000000000000000000" + "414E494D06000000000000000000" + WebpFrame + WebpFrame;

    /// <summary>A GIF of 1 by 1 pixel with two frames.</summary>
    public static string AnimatedGif { get; } = DataUri("image/gif", Convert.FromHexString(GifHex));

    /// <summary>A WebP of 1 by 1 pixel with two frames.</summary>
    public static string AnimatedWebp { get; } = DataUri("image/webp", Convert.FromHexString(WebpHex));

    /// <summary>The 1 by 1 PNG followed by zeros up to 300 KiB: over the 256 KiB of an emoji, and still an image a decoder reads.</summary>
    public static string OversizedPng { get; } = DataUri("image/png", Padded(Png, 300 * 1024));

    private static byte[] Padded(string dataUri, int size)
    {
        var image = Convert.FromBase64String(dataUri[(dataUri.IndexOf(',') + 1)..]);
        var bytes = new byte[size];
        image.CopyTo(bytes, 0);
        return bytes;
    }

    private static string DataUri(string type, byte[] bytes) => $"data:{type};base64,{Convert.ToBase64String(bytes)}";
}
