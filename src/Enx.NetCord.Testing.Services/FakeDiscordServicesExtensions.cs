using Enx.NetCord.Testing.Services;

namespace Enx.NetCord.Testing;

/// <summary>Adds the NetCord.Services harness to <see cref="FakeDiscord"/>.</summary>
public static class FakeDiscordServicesExtensions
{
    /// <summary>Starts describing a harness that runs NetCord services against this fake.</summary>
    /// <remarks>Returns a new builder each time; the fake is not modified.</remarks>
    /// <param name="discord">The fake.</param>
    /// <returns>A new builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="discord"/> is <see langword="null"/>.</exception>
    public static FakeDiscordServicesBuilder Services(this FakeDiscord discord)
    {
        ArgumentNullException.ThrowIfNull(discord);
        return new FakeDiscordServicesBuilder(discord);
    }
}
