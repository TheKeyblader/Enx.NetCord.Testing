using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>The <c>attachment://filename</c> URLs of an embed become the CDN URL of the attachment of that name (M1-REST-03D; an unknown file name is left as sent, UR-107).</summary>
public sealed class AttachmentUrlRewriteTests
{
    private static string CdnUrl(ulong channelId, ulong attachmentId, string fileName) =>
        $"https://cdn.discordapp.com/attachments/{channelId}/{attachmentId}/{fileName}";

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    public async Task SendMessageAsync_EmbedImagesThatNameAnAttachment_AreRewrittenToItsCdnUrl()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds =
                [
                    new EmbedProperties
                    {
                        Title = "pictures",
                        Image = new EmbedImageProperties("attachment://pic.png"),
                        Thumbnail = new EmbedThumbnailProperties("attachment://thumb.png"),
                        Footer = new EmbedFooterProperties { Text = "f", IconUrl = "attachment://icon.png" },
                        Author = new EmbedAuthorProperties { Name = "a", IconUrl = "attachment://icon.png" },
                    },
                ],
                Attachments =
                [
                    new AttachmentProperties("pic.png", new MemoryStream([1])),
                    new AttachmentProperties("thumb.png", new MemoryStream([2])),
                    new AttachmentProperties("icon.png", new MemoryStream([3])),
                ],
            },
            cancellationToken: Ct
        );
        var read = await rest.GetMessageAsync(general.Id, sent.Id, cancellationToken: Ct);

        foreach (var message in new[] { sent, read })
        {
            var ids = message.Attachments.ToDictionary(a => a.FileName, a => a.Id);
            var embed = Assert.Single(message.Embeds);
            Assert.Equal(CdnUrl(general.Id, ids["pic.png"], "pic.png"), embed.Image!.Url);
            Assert.Equal(CdnUrl(general.Id, ids["thumb.png"], "thumb.png"), embed.Thumbnail!.Url);
            Assert.Equal(CdnUrl(general.Id, ids["icon.png"], "icon.png"), embed.Footer!.IconUrl);
            Assert.Equal(CdnUrl(general.Id, ids["icon.png"], "icon.png"), embed.Author!.IconUrl);
            Assert.Equal(message.Attachments.Single(a => a.FileName == "pic.png").Url, embed.Image.Url);
        }
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EmbedUrlsThatNameNoAttachmentOrAnHttpUrl_AreKeptAsSent()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds =
                [
                    new EmbedProperties
                    {
                        Image = new EmbedImageProperties("attachment://missing.png"),
                        Thumbnail = new EmbedThumbnailProperties("https://example.com/t.png"),
                    },
                ],
                Attachments = [new AttachmentProperties("other.png", new MemoryStream([1]))],
            },
            cancellationToken: Ct
        );

        var embed = Assert.Single(sent.Embeds);
        Assert.Equal("attachment://missing.png", embed.Image!.Url);
        Assert.Equal("https://example.com/t.png", embed.Thumbnail!.Url);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_EmbedWithoutAnyAttachment_KeepsTheAttachmentUrl()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Embeds = [new EmbedProperties { Image = new EmbedImageProperties("attachment://pic.png") }] },
            cancellationToken: Ct
        );

        Assert.Equal("attachment://pic.png", Assert.Single(sent.Embeds).Image!.Url);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_EmbedThatNamesTheNewAttachment_IsRewrittenToItsCdnUrl()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(general.Id, "v1", cancellationToken: Ct);

        var edited = await rest.ModifyMessageAsync(
            general.Id,
            sent.Id,
            o =>
            {
                o.Embeds = [new EmbedProperties { Image = new EmbedImageProperties("attachment://new.png") }];
                o.Attachments = [new AttachmentProperties("new.png", new MemoryStream([1, 2]))];
            },
            cancellationToken: Ct
        );

        var attachment = Assert.Single(edited.Attachments);
        Assert.Equal(CdnUrl(general.Id, attachment.Id, "new.png"), Assert.Single(edited.Embeds).Image!.Url);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_EmbedThatNamesARetainedAttachment_IsRewrittenToItsCdnUrl()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties { Content = "v1", Attachments = [new AttachmentProperties("keep.png", new MemoryStream([1]))] },
            cancellationToken: Ct
        );
        var kept = sent.Attachments[0];

        // NetCord can only replace the attachments of a message: keeping one takes a raw body (the retained ID is not the index of an upload).
        using var edited = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            $"/channels/{general.Id}/messages/{sent.Id}",
            "{\"embeds\":[{\"image\":{\"url\":\"attachment://keep.png\"}}],\"attachments\":[{\"id\":\"" + kept.Id + "\"}]}"
        );

        Assert.Equal(
            CdnUrl(general.Id, kept.Id, "keep.png"),
            edited.RootElement.GetProperty("embeds")[0].GetProperty("image").GetProperty("url").GetString()
        );
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    public async Task ModifyMessageAsync_ContentOnlyEdit_KeepsTheRewrittenEmbedUrl()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var sent = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds = [new EmbedProperties { Image = new EmbedImageProperties("attachment://pic.png") }],
                Attachments = [new AttachmentProperties("pic.png", new MemoryStream([1]))],
            },
            cancellationToken: Ct
        );

        var edited = await rest.ModifyMessageAsync(general.Id, sent.Id, o => o.Content = "caption", cancellationToken: Ct);

        Assert.Equal(sent.Embeds[0].Image!.Url, Assert.Single(edited.Embeds).Image!.Url);
        Assert.StartsWith("https://cdn.discordapp.com/attachments/", edited.Embeds[0].Image!.Url, StringComparison.Ordinal);
    }
}
