namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// The images of the emoji points (UR-077 to UR-081), as the <c>data:</c> URIs the routes take: 128 by 128, opaque and of flat colours,
/// so that they are a few hundred bytes and a human sees the emoji (the one over the size limit is noise). Written or generated in the
/// code, nothing is read from the disk; the journal keeps their type and length only, and the plan abbreviates the large one.
/// </summary>
internal static class EmojiImages
{
    /// <summary>An orange PNG of 128 by 128 pixels (palette of one colour).</summary>
    public const string Png =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAIAAAACAAQMAAAD58POIAAAAA1BMVEX/ZgAqRcUWAAAAGElEQVR4AWMYBaNgFIyCUTAKRsEooDMAAAiAAAHvsWsDAAAAAElFTkSuQmCC";

    // Screen of 128 x 128 with orange and blue, the loop extension, an orange frame, then a blue square of 64 x 64 in its middle.
    private const string GifHex =
        "47494638396180008000800000FF66000066FF"
        + "21FF0B4E45545343415045322E300301000000"
        + "21F9040032000000"
        + "2C000000008000800000"
        + "029B848FA9CBED0FA39CB4DA8BB3DEBCFB0F86E24896E689A6EACAB6EE0BC7F24CD7F68DE7FACEF7FE0F0C0A87C4A2F1884C2A97CCA6F309"
        + "8D4AA7D4AAF58ACD6AB7DCAEF70B0E8BC7E4B2F98C4EABD7ECB6FB0D8FCBE7F4BAFD8ECFEBF7FCBEFF0F182838485868788898A8B8C8D8E"
        + "8F808192939495969798999A9B9C9D9E9F9091A2A3A4A5A6A7A8A9AAABACADAEAFA0A1B2B3B4B5B6B7B8B2B560000"
        + "21F9040032000000"
        + "2C200020004000400000"
        + "02458C8FA9CBED0FA39CB4DA8BB3DEBCFB0F86E24896E689A6EACAB6EE0BC7F24CD7F68DE7FACEF7FE0F0C0A87C4A2F1884C2A97CCA6F309"
        + "8D4AA7D4AAF58ACD6AB7DCAE37500000"
        + "3B";

    // RIFF WEBP, VP8X with the animation flag on a canvas of 128 x 128, ANIM, then two ANMF frames of 500 ms, each a VP8L of one colour
    // (every prefix code has a single symbol: the pixels take no bit).
    private const string WebpHex =
        "524946468000000057454250"
        + "565038580A000000020000007F00007F0000"
        + "414E494D06000000000000000000"
        + "414E4D46260000000000000000007F00007F0000F40100005650384C0D0000002F7FC01F00A859FF0BD0FF020000" // orange
        + "414E4D46260000000000000000007F00007F0000F40100005650384C0D0000002F7FC01F00A85901FADFFF020000"; // blue

    // RIFF WEBP, one VP8L of one colour: neither VP8X nor animation.
    private const string StillWebpHex = "524946461A00000057454250" + "5650384C0D0000002F7FC01F00A859FF0BD0FF020000";

    /// <summary>A still WebP of 128 by 128 pixels.</summary>
    public static string StillWebp { get; } = DataUri("image/webp", Convert.FromHexString(StillWebpHex));

    /// <summary>A GIF of 128 by 128 pixels with two frames.</summary>
    public static string AnimatedGif { get; } = DataUri("image/gif", Convert.FromHexString(GifHex));

    /// <summary>A WebP of 128 by 128 pixels with two frames.</summary>
    public static string AnimatedWebp { get; } = DataUri("image/webp", Convert.FromHexString(WebpHex));

    /// <summary>
    /// A PNG of 320 by 320 pixels of pseudo-random colours, about 300 KiB that no encoder can shrink: over the 256 KiB of an emoji for
    /// real.
    /// </summary>
    public static string IncompressiblePng { get; } = DataUri("image/png", GeneratedImages.NoisePng(320));

    private static string DataUri(string type, byte[] bytes) => $"data:{type};base64,{Convert.ToBase64String(bytes)}";
}
