using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Gateway.Dispatch;

/// <summary>
/// The webhook dispatch (<c>gateway-events.mdx</c>, « Webhooks »), under <c>GUILD_WEBHOOKS</c>. It names the channel, never the webhook: a bot
/// reads the webhooks of the channel again. One dispatch per fact: a webhook that moves sends two, the channel it left first (hypothesis), and a
/// deleted channel sends none for the webhooks that go with it (hypothesis, UR-187).
/// </summary>
internal static class WebhookDispatches
{
    /// <summary>The event of a webhook created, changed or deleted in a channel.</summary>
    public const string WebhooksUpdate = "WEBHOOKS_UPDATE";

    /// <summary>Translates a change of the webhooks of a channel.</summary>
    /// <param name="updated">The fact.</param>
    /// <returns>The dispatch.</returns>
    public static GatewayDispatch UpdateOf(WebhooksUpdated updated)
    {
        var payload = new WebhooksUpdatePayload
        {
            GuildId = DispatchJson.Id(updated.GuildId),
            ChannelId = DispatchJson.Id(updated.ChannelId),
        };
        return new(WebhooksUpdate, updated.GuildId, GatewayFrames.Serialize(payload, GatewayJsonContext.Default.WebhooksUpdatePayload));
    }
}
