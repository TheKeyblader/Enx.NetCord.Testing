using NetCord.Gateway;

namespace Enx.NetCord.Testing.Gateway;

/// <summary>The intent bits Discord documents, and which of them are privileged (<c>gateway.mdx</c>, « List of Intents »).</summary>
internal static class GatewayIntentRules
{
    /// <summary>The privileged intents: <c>GUILD_MEMBERS</c>, <c>GUILD_PRESENCES</c> and <c>MESSAGE_CONTENT</c>.</summary>
    public const GatewayIntents Privileged = GatewayIntents.GuildUsers | GatewayIntents.GuildPresences | GatewayIntents.MessageContent;

    /// <summary>
    /// Every bit documented by the pinned docs: <c>1 &lt;&lt; 0</c> to <c>1 &lt;&lt; 16</c>, <c>1 &lt;&lt; 20</c>, <c>1 &lt;&lt; 21</c>,
    /// <c>1 &lt;&lt; 24</c> and <c>1 &lt;&lt; 25</c>. Another bit closes the connection with 4013.
    /// </summary>
    public const ulong Documented = 0x1_FFFFUL | (1UL << 20) | (1UL << 21) | (1UL << 24) | (1UL << 25);
}
