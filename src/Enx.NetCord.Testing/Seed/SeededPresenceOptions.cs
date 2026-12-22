using NetCord.Gateway;

namespace Enx.NetCord.Testing;

/// <summary>Optional settings of a seeded presence. By default the user has no activity and is active on the desktop client.</summary>
/// <remarks>An offline user has neither: <see cref="DiscordSeed.SetPresence"/> refuses them.</remarks>
public sealed class SeededPresenceOptions
{
    /// <summary>Gets what the user is doing, in display order; <see langword="null"/> for no activity.</summary>
    public IEnumerable<SeededActivity>? Activities { get; init; }

    /// <summary>
    /// Gets the clients the user is active on, each with the status of the presence (<c>client_status</c>); <see langword="null"/> or empty for
    /// the desktop client. The order does not matter and a client is listed once.
    /// </summary>
    public IEnumerable<Platform>? Platforms { get; init; }
}
