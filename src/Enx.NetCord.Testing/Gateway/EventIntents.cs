using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The intents a session needs to receive a dispatch (<c>gateway.mdx</c>, « List of Intents »), applied once by the pump. A session
/// receives an event listed here if it identified with at least one of its intents; an event absent from the table needs none. The intent
/// of an event may depend on where it happens: a dispatch with a guild takes the guild intent, a dispatch without one (a DM, a group DM, an
/// ephemeral message) the DM intent. M3-02 and M3-03A list the events they produce; M3-04 completes the table.
/// </summary>
internal static class EventIntents
{
    /// <summary>Gets the intents of an event, any of which lets a session receive it.</summary>
    /// <param name="eventName">The event name, <c>t</c>.</param>
    /// <param name="inGuild">Whether the dispatch has a guild (<see cref="Dispatch.GatewayDispatch.GuildId"/> is set).</param>
    /// <returns>The intents, or <see langword="null"/> when the event needs none.</returns>
    public static GatewayIntents? RequiredFor(string eventName, bool inGuild) => eventName switch
    {
        // GUILDS whatever the channel: a group DM's CHANNEL_* go out under GUILDS too (ADR 0014, § 5, UR-022).
        "GUILD_CREATE" or "CHANNEL_CREATE" or "CHANNEL_UPDATE" or "CHANNEL_DELETE" => GatewayIntents.Guilds,
        "CHANNEL_PINS_UPDATE" => inGuild ? GatewayIntents.Guilds : GatewayIntents.DirectMessages,
        "MESSAGE_CREATE" or "MESSAGE_UPDATE" or "MESSAGE_DELETE" => inGuild ? GatewayIntents.GuildMessages : GatewayIntents.DirectMessages,

        // Only GUILD_MESSAGES lists it (bulk delete is refused in a DM).
        "MESSAGE_DELETE_BULK" => GatewayIntents.GuildMessages,
        "MESSAGE_REACTION_ADD" or "MESSAGE_REACTION_REMOVE" or "MESSAGE_REACTION_REMOVE_ALL" or "MESSAGE_REACTION_REMOVE_EMOJI"
            => inGuild ? GatewayIntents.GuildMessageReactions : GatewayIntents.DirectMessageReactions,
        "TYPING_START" => inGuild ? GatewayIntents.GuildMessageTyping : GatewayIntents.DirectMessageTyping,
        _ => null,
    };

    /// <summary>Tells whether a session with these intents receives an event.</summary>
    /// <param name="eventName">The event name.</param>
    /// <param name="inGuild">Whether the dispatch has a guild.</param>
    /// <param name="intents">The session's intents.</param>
    /// <returns><see langword="true"/> when the session receives it.</returns>
    public static bool Allows(string eventName, bool inGuild, GatewayIntents intents)
        => RequiredFor(eventName, inGuild) is not { } required || (intents & required) != 0;
}
