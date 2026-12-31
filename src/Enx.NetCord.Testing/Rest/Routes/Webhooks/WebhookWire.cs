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
    private const int ChannelFollowerType = 2;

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
    public static WebhookResponse ToWebhook(WebhookDetails details, bool withUser, bool withToken = true)
    {
        var webhook = details.Webhook;
        return new WebhookResponse
        {
            Id = Id(webhook.Id),
            Type = webhook.Follows is null ? IncomingType : ChannelFollowerType,
            GuildId = Id(webhook.GuildId),
            ChannelId = Id(webhook.ChannelId),
            User = withUser ? UserWire.ToUser(details.Creator) : null,
            Name = webhook.Name,
            Avatar = webhook.AvatarHash,
            Token = withToken ? webhook.Token : null,
            ApplicationId = webhook.ApplicationId is { } applicationId ? Id(applicationId) : null,
            SourceGuild = details.Source is { } source
                ? new WebhookSourceGuildResponse
                {
                    Id = Id(source.GuildId),
                    Icon = source.GuildIconHash,
                    Name = source.GuildName,
                }
                : null,
            SourceChannel = details.Source is { } followed
                ? new WebhookSourceChannelResponse { Id = Id(followed.ChannelId), Name = followed.ChannelName }
                : null,
        };
    }

    /// <summary>Projects the answer of a follow.</summary>
    /// <param name="details">The follower webhook just created.</param>
    /// <returns>The DTO.</returns>
    public static FollowedChannelResponse ToFollowedChannel(WebhookDetails details) =>
        new() { ChannelId = Id(details.Webhook.Follows!.ChannelId), WebhookId = Id(details.Webhook.Id) };

    private static string Id(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
