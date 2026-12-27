using System.Globalization;

namespace Enx.NetCord.Testing.State;

/// <summary>
/// The deterministic URLs of the attachments of a message (the fake serves no file) and the rewriting of the <c>attachment://</c> URLs of an
/// embed into them, as Discord does when it stores an embed (<c>developers/reference.mdx</c>, « Uploading Files »). The state rewrites when
/// it writes the embeds, so that every reader of the message (REST, Gateway, interaction payloads) sees the CDN URL.
/// </summary>
internal static class AttachmentLinks
{
    /// <summary>The host the attachment URLs point at; nothing is ever served there.</summary>
    internal const string CdnHost = "https://cdn.discordapp.com";

    /// <summary>The host of the proxy URLs.</summary>
    internal const string MediaHost = "https://media.discordapp.net";

    private const string Scheme = "attachment://";

    /// <summary>Gets the path (<c>/attachments/{channel_id}/{id}/{filename}</c>) of an attachment of a message of a channel.</summary>
    /// <param name="channelId">The channel of the message.</param>
    /// <param name="attachment">The attachment.</param>
    /// <returns>The path, with the file name escaped.</returns>
    internal static string PathOf(ulong channelId, AttachmentValue attachment) =>
        $"/attachments/{channelId.ToString(CultureInfo.InvariantCulture)}/{attachment.Id.ToString(CultureInfo.InvariantCulture)}/{Uri.EscapeDataString(attachment.FileName)}";

    /// <summary>
    /// Rewrites the <c>attachment://filename</c> URLs of the images, thumbnails and footer and author icons of <paramref name="embeds"/> into the CDN
    /// URL of the attachment of that file name. A URL whose file is not among <paramref name="attachments"/> stays as sent (hypothesis: Discord's
    /// behavior for an unknown file is not documented).
    /// </summary>
    /// <param name="embeds">The embeds as sent.</param>
    /// <param name="channelId">The channel of the message, which the URL names.</param>
    /// <param name="attachments">The attachments the message has once the request is applied.</param>
    /// <returns>The embeds to store.</returns>
    internal static IReadOnlyList<EmbedValue> Rewrite(
        IReadOnlyList<EmbedValue> embeds,
        ulong channelId,
        IReadOnlyList<AttachmentValue> attachments
    )
    {
        ArgumentNullException.ThrowIfNull(embeds);
        ArgumentNullException.ThrowIfNull(attachments);
        if (attachments.Count == 0)
        {
            return embeds;
        }

        return [.. embeds.Select(embed => Rewrite(embed, channelId, attachments))];
    }

    private static EmbedValue Rewrite(EmbedValue embed, ulong channelId, IReadOnlyList<AttachmentValue> attachments) =>
        embed with
        {
            Footer = embed.Footer is { } footer ? footer with { IconUrl = Resolve(footer.IconUrl, channelId, attachments) } : null,
            Image = embed.Image is { } image ? image with { Url = Resolve(image.Url, channelId, attachments) } : null,
            Thumbnail = embed.Thumbnail is { } thumbnail ? thumbnail with { Url = Resolve(thumbnail.Url, channelId, attachments) } : null,
            Author = embed.Author is { } author ? author with { IconUrl = Resolve(author.IconUrl, channelId, attachments) } : null,
        };

    /// <summary>Finds the attachment an <c>attachment://filename</c> URL names.</summary>
    /// <param name="url">The URL as sent.</param>
    /// <param name="attachments">The attachments of the message.</param>
    /// <returns>The attachment, or <see langword="null"/> when the URL is not an <c>attachment://</c> one or names no attachment.</returns>
    internal static AttachmentValue? Find(string? url, IReadOnlyList<AttachmentValue> attachments)
    {
        ArgumentNullException.ThrowIfNull(attachments);
        if (url is null || !url.StartsWith(Scheme, StringComparison.Ordinal))
        {
            return null;
        }

        var name = url[Scheme.Length..];
        var unescaped = Uri.UnescapeDataString(name);
        return attachments.FirstOrDefault(attachment => attachment.FileName == name || attachment.FileName == unescaped);
    }

    private static string? Resolve(string? url, ulong channelId, IReadOnlyList<AttachmentValue> attachments) =>
        Find(url, attachments) is { } attachment ? CdnHost + PathOf(channelId, attachment) : url;
}
