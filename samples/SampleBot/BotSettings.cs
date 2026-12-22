using NetCord.Gateway;

namespace SampleBot;

/// <summary>The settings the real bot and its tests share, so that the tests run the bot as it is configured.</summary>
public static class BotSettings
{
    /// <summary>What a message starts with to be read as a text command.</summary>
    public const string Prefix = "!";

    /// <summary>
    /// The events the bot asks Discord for. Text commands are read from the content of messages, which Discord only sends with
    /// <see cref="GatewayIntents.MessageContent"/>: a privileged intent, to enable for the bot in the Discord Developer Portal.
    /// </summary>
    public const GatewayIntents Intents = GatewayIntents.AllNonPrivileged | GatewayIntents.MessageContent;
}
