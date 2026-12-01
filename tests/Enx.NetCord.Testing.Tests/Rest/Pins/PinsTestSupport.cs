namespace Enx.NetCord.Testing.Tests.Rest.Pins;

internal static class PinsTestSupport
{
    /// <summary>The seed options of a message that is already pinned, as a user other than the bot would have left it (no system message).</summary>
    public static SeededMessageOptions Pinned => new() { Pinned = true };
}
