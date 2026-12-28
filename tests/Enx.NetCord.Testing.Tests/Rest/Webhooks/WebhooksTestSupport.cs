using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

internal static class WebhooksTestSupport
{
    /// <summary>A PNG avatar (the fake decodes no image, so a few bytes are enough).</summary>
    public static ImageProperties Png => new(ImageFormat.Png, new byte[] { 0x89, 0x50, 0x4E, 0x47 });

    /// <summary>A fake whose clock the test controls, started at <see cref="VirtualTimeProvider.DefaultNow"/>.</summary>
    public static FakeDiscord CreateWithClock(out FakeTimeProvider clock)
    {
        clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        return FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
    }

    /// <summary>The NetCord webhook client of a webhook, sending through the fake's transport.</summary>
    public static WebhookClient ClientOf(IncomingWebhook webhook, RestClient rest) =>
        new(webhook.Id, webhook.Token, new WebhookClientConfiguration { Client = rest });
}
