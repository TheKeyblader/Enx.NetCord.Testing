using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Enx.NetCord.Testing.Rest.Routes.Users;
using Enx.NetCord.Testing.Serialization;
using Enx.NetCord.Testing.State;

namespace Enx.NetCord.Testing.Rest.Routes.Webhooks;

/// <summary>Projects detached webhooks into the wire DTOs of the webhook routes.</summary>
internal static class WebhookWire
{
    private const int IncomingType = 1;

    /// <summary>
    /// Derives the avatar hash of a message from the <c>avatar_url</c> it was sent with. Discord downloads the image and stores it; the fake
    /// downloads nothing, so the same URL gives the same 32 hexadecimal digits (hypothesis).
    /// </summary>
    /// <param name="url">The URL.</param>
    /// <returns>The hash.</returns>
    public static string AvatarHashOfUrl(string url) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)).AsSpan(0, 16));

    /// <summary>Projects a webhook.</summary>
    /// <param name="details">The webhook and its creator.</param>
    /// <param name="withUser">Whether <c>user</c> is written: not on the routes of the webhook token (<c>webhook.mdx</c>).</param>
    /// <param name="withToken">Whether <c>token</c> is written: not in the audit log.</param>
    /// <returns>The DTO.</returns>
    public static IncomingWebhookResponse ToWebhook(WebhookDetails details, bool withUser, bool withToken = true)
    {
        var webhook = details.Webhook;
        return new IncomingWebhookResponse
        {
            Id = Id(webhook.Id),
            Type = IncomingType,
            GuildId = Id(webhook.GuildId),
            ChannelId = Id(webhook.ChannelId),
            User = withUser ? UserWire.ToUser(details.Creator) : null,
            Name = webhook.Name,
            Avatar = webhook.AvatarHash,
            Token = withToken ? webhook.Token : null,
            ApplicationId = Id(webhook.ApplicationId),
        };
    }

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
