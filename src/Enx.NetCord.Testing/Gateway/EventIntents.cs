using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The intents a session needs to receive a dispatch (<c>gateway.mdx</c>, « List of Intents »), applied once by the pump. A session
/// receives an event listed here if it identified with at least one of its intents; an event absent from the table needs none.
/// M3-02 lists the events it produces; M3-04 completes the table (guild and DM intents of every event).
/// </summary>
internal static class EventIntents
{
    /// <summary>Gets the intents of an event, any of which lets a session receive it.</summary>
    /// <param name="eventName">The event name, <c>t</c>.</param>
    /// <returns>The intents, or <see langword="null"/> when the event needs none.</returns>
    public static GatewayIntents? RequiredFor(string eventName) => eventName switch
    {
        "GUILD_CREATE" => GatewayIntents.Guilds,
        _ => null,
    };

    /// <summary>Tells whether a session with these intents receives an event.</summary>
    /// <param name="eventName">The event name.</param>
    /// <param name="intents">The session's intents.</param>
    /// <returns><see langword="true"/> when the session receives it.</returns>
    public static bool Allows(string eventName, GatewayIntents intents)
        => RequiredFor(eventName) is not { } required || (intents & required) != 0;
}
