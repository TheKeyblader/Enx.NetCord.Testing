using Enx.NetCord.Testing.Gateway.Dispatch;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>
/// The intents a session needs to receive a dispatch (<c>gateway.mdx</c>, « List of Intents » and « Caveats »), applied once by the pump. A
/// session receives an event listed here if it identified with at least one of its intents; an event absent from the table needs none. The
/// intent of an event may depend on where it happens: a dispatch with a guild takes the guild intent, a dispatch without one (a DM, a group
/// DM, an ephemeral message) the DM intent; and on whom it concerns: <c>GUILD_MEMBER_UPDATE</c> of the bot itself needs none. M3-02, M3-03A
/// and M3-03B list the events they produce; M3-04 completes the table.
/// </summary>
internal static class EventIntents
{
    /// <summary>Gets the intents of an event, any of which lets a session receive it.</summary>
    /// <param name="eventName">The event name, <c>t</c>.</param>
    /// <param name="inGuild">Whether the dispatch has a guild (<see cref="GatewayDispatch.GuildId"/> is set).</param>
    /// <param name="concernsCurrentUser">Whether the dispatch is about the bot's own user (<see cref="GatewayDispatch.ConcernsCurrentUser"/>).</param>
    /// <returns>The intents, or <see langword="null"/> when the event needs none.</returns>
    public static GatewayIntents? RequiredFor(string eventName, bool inGuild, bool concernsCurrentUser = false) => eventName switch
    {
        // GUILDS whatever the channel: a group DM's CHANNEL_* go out under GUILDS too (ADR 0014, § 5, UR-022).
        "GUILD_CREATE" or "GUILD_UPDATE" or "GUILD_DELETE" or "CHANNEL_CREATE" or "CHANNEL_UPDATE" or "CHANNEL_DELETE" => GatewayIntents.Guilds,
        "GUILD_ROLE_CREATE" or "GUILD_ROLE_UPDATE" or "GUILD_ROLE_DELETE" => GatewayIntents.Guilds,

        // GUILD_MEMBERS is privileged (« Guild Member Add / Update / Remove »); the bot's own member update comes regardless (« Caveats »).
        "GUILD_MEMBER_UPDATE" when concernsCurrentUser => null,
        "GUILD_MEMBER_ADD" or "GUILD_MEMBER_UPDATE" or "GUILD_MEMBER_REMOVE" => GatewayIntents.GuildUsers,
        "GUILD_BAN_ADD" or "GUILD_BAN_REMOVE" => GatewayIntents.GuildModeration,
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
    /// <param name="concernsCurrentUser">Whether the dispatch is about the bot's own user.</param>
    /// <returns><see langword="true"/> when the session receives it.</returns>
    public static bool Allows(string eventName, bool inGuild, GatewayIntents intents, bool concernsCurrentUser = false)
        => RequiredFor(eventName, inGuild, concernsCurrentUser) is not { } required || (intents & required) != 0;

    /// <summary>Tells whether a session with these intents receives a dispatch.</summary>
    /// <param name="dispatch">The dispatch.</param>
    /// <param name="intents">The session's intents.</param>
    /// <returns><see langword="true"/> when the session receives it.</returns>
    public static bool Allows(GatewayDispatch dispatch, GatewayIntents intents)
        => Allows(dispatch.EventName, dispatch.GuildId is not null, intents, dispatch.ConcernsCurrentUser);
}
