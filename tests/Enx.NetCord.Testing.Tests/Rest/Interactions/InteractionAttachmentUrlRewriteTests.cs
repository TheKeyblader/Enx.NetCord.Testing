using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Interactions.ComponentInteractionTests;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// The <c>attachment://filename</c> URLs of the embeds of an interaction message become the CDN URL of the attachment of that name, as on the
/// channel routes (M2-19, after M1-REST-03D): message responses (4), message updates (7), followups and edits through the token. An unknown
/// file name is left as sent (decision UR-107).
/// </summary>
public sealed class InteractionAttachmentUrlRewriteTests
{
    private const string CallbackRoute = "POST /interactions/{interaction_id}/{interaction_token}/callback";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditOriginalRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/@original";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static string CdnUrl(ulong channelId, ulong attachmentId, string fileName) =>
        $"https://cdn.discordapp.com/attachments/{channelId}/{attachmentId}/{fileName}";

    private static (FakeDiscord Discord, ulong Channel, ulong Alice) Seed()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        return (discord, general.Id, alice);
    }

    private static EmbedProperties Picture(string url) => new() { Image = new EmbedImageProperties(url) };

    private static AttachmentProperties File(string name) => new(name, new MemoryStream([1, 2, 3]));

    // Runs a slash command whose handler sends the initial response, and keeps the NetCord interaction for the token routes.
    private static async Task<(InteractionResult Result, Interaction Interaction)> RespondAsync(
        FakeDiscord discord,
        ulong user,
        ulong channel,
        InteractionMessageProperties message
    )
    {
        Interaction kept = null!;
        var result = await discord
            .Interactions.SlashCommand("ping", user, channel)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.Message(message), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );
        return (result, kept);
    }

    // ----- Callback 4 -------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    public async Task SendResponseAsync_MessageEmbedsThatNameAnAttachment_AreRewrittenToItsCdnUrl()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();

        var (result, _) = await RespondAsync(
            discord,
            alice,
            channel,
            new InteractionMessageProperties
            {
                Embeds =
                [
                    new EmbedProperties
                    {
                        Image = new EmbedImageProperties("attachment://pic.png"),
                        Thumbnail = new EmbedThumbnailProperties("attachment://thumb.png"),
                        Footer = new EmbedFooterProperties { Text = "f", IconUrl = "attachment://thumb.png" },
                        Author = new EmbedAuthorProperties { Name = "a", IconUrl = "attachment://pic.png" },
                    },
                ],
                Attachments = [File("pic.png"), File("thumb.png")],
            }
        );

        var response = result.Response!;
        var read = await rest.GetMessageAsync(channel, response.Id, cancellationToken: Ct);
        foreach (var message in new[] { response, read })
        {
            var ids = message.Attachments.ToDictionary(a => a.FileName, a => a.Id);
            var embed = Assert.Single(message.Embeds);
            Assert.Equal(CdnUrl(channel, ids["pic.png"], "pic.png"), embed.Image!.Url);
            Assert.Equal(CdnUrl(channel, ids["thumb.png"], "thumb.png"), embed.Thumbnail!.Url);
            Assert.Equal(CdnUrl(channel, ids["thumb.png"], "thumb.png"), embed.Footer!.IconUrl);
            Assert.Equal(CdnUrl(channel, ids["pic.png"], "pic.png"), embed.Author!.IconUrl);
            Assert.Equal(message.Attachments.Single(a => a.FileName == "pic.png").Url, embed.Image.Url);
        }
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:4")]
    public async Task SendResponseAsync_EmbedThatNamesNoAttachment_IsKeptAsSent()
    {
        // UR-107: Discord's behavior for an unknown name is not documented; the fake keeps the URL as sent.
        var (discord, channel, alice) = Seed();
        await using var _ = discord;

        var (result, _) = await RespondAsync(
            discord,
            alice,
            channel,
            new InteractionMessageProperties { Embeds = [Picture("attachment://missing.png")], Attachments = [File("other.png")] }
        );

        Assert.Equal("attachment://missing.png", Assert.Single(result.Response!.Embeds).Image!.Url);
    }

    // ----- Callback 7 -------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    public async Task ModifyMessage_EmbedThatNamesTheNewAttachment_IsRewrittenToItsCdnUrl()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await PanelAsync(
            discord,
            alice,
            channel,
            new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])
        );

        var result = await discord
            .Interactions.Button("confirm", alice, panel)
            .ExecuteAsync(
                i =>
                    i.SendResponseAsync(
                        InteractionCallback.ModifyMessage(m =>
                        {
                            m.Embeds = [Picture("attachment://chart.png"), Picture("attachment://unknown.png")];
                            m.Attachments = [File("chart.png")];
                        }),
                        cancellationToken: Ct
                    ),
                cancellationToken: Ct
            );

        var response = result.Response!;
        var attachment = Assert.Single(response.Attachments);
        Assert.Equal([CdnUrl(channel, attachment.Id, "chart.png"), "attachment://unknown.png"], response.Embeds.Select(e => e.Image!.Url));
        var read = await rest.GetMessageAsync(channel, panel, cancellationToken: Ct);
        Assert.Equal(response.Embeds.Select(e => e.Image!.Url), read.Embeds.Select(e => e.Image!.Url));
    }

    [Fact]
    [Parity(CallbackRoute)]
    [Parity("callback:7")]
    public async Task ModifyMessage_EmbedThatNamesARetainedAttachment_IsRewrittenToItsCdnUrl()
    {
        // UR-107 applies to the attachments the message keeps, not only to the uploads of the update.
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var panel = await RespondAsync(
            discord,
            alice,
            channel,
            new InteractionMessageProperties
            {
                Content = "Panel",
                Components = [new ActionRowProperties([new ButtonProperties("confirm", "Confirm", ButtonStyle.Success)])],
                Attachments = [File("keep.png")],
            }
        );
        var kept = Assert.Single(panel.Result.Response!.Attachments);

        // NetCord can only replace the attachments of a message: keeping one takes a raw body (the retained ID is not the index of an upload).
        var result = await discord
            .Interactions.Button("confirm", alice, panel.Result.Response.Id)
            .ExecuteAsync(
                async i =>
                {
                    using var body = Json(
                        "{\"type\":7,\"data\":{\"embeds\":[{\"image\":{\"url\":\"attachment://keep.png\"}}],\"attachments\":[{\"id\":\""
                            + kept.Id
                            + "\"}]}}"
                    );
                    await using var stream = await rest.SendRequestAsync(
                        HttpMethod.Post,
                        body,
                        $"/interactions/{i.Id}/{i.Token}/callback",
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        var response = result.Response!;
        Assert.Equal(kept.Id, Assert.Single(response.Attachments).Id);
        Assert.Equal(CdnUrl(channel, kept.Id, "keep.png"), Assert.Single(response.Embeds).Image!.Url);
    }

    // ----- Followups --------------------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("rule:followups")]
    public async Task SendFollowupMessageAsync_EmbedThatNamesAnAttachment_IsRewrittenToItsCdnUrl()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel, new InteractionMessageProperties { Content = "pong" });

        var followup = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties
            {
                Embeds = [Picture("attachment://pic.png"), Picture("attachment://missing.png")],
                Attachments = [File("pic.png")],
            },
            cancellationToken: Ct
        );

        var attachment = Assert.Single(followup.Attachments);
        Assert.Equal([CdnUrl(channel, attachment.Id, "pic.png"), "attachment://missing.png"], followup.Embeds.Select(e => e.Image!.Url));
        Assert.Equal(
            followup.Embeds.Select(e => e.Image!.Url),
            Assert.Single(discord.Interactions.GetResult(first.InteractionId).Followups).Embeds.Select(e => e.Image!.Url)
        );
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("callback:5")]
    public async Task SendFollowupMessageAsync_CompletingADeferredResponse_RewritesTheEmbedToTheNewAttachment()
    {
        // The first followup after a defer edits the loading message (l. 479): the edit path rewrites too.
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        Interaction interaction = null!;
        var deferred = await discord
            .Interactions.SlashCommand("ping", alice, channel)
            .ExecuteAsync(
                i =>
                {
                    interaction = i;
                    return i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var completed = await interaction.SendFollowupMessageAsync(
            new InteractionMessageProperties { Embeds = [Picture("attachment://pic.png")], Attachments = [File("pic.png")] },
            cancellationToken: Ct
        );

        Assert.Equal(deferred.Response!.Id, completed.Id);
        Assert.Equal(CdnUrl(channel, Assert.Single(completed.Attachments).Id, "pic.png"), Assert.Single(completed.Embeds).Image!.Url);
    }

    // ----- Edits through the token ------------------------------------------------------------------------------------------------

    [Fact]
    [Parity(EditOriginalRoute)]
    public async Task ModifyResponseAsync_EmbedThatNamesTheNewAttachment_IsRewrittenToItsCdnUrl()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (first, interaction) = await RespondAsync(discord, alice, channel, new InteractionMessageProperties { Content = "pong" });

        var edited = await interaction.ModifyResponseAsync(
            m =>
            {
                m.Embeds = [Picture("attachment://new.png")];
                m.Attachments = [File("new.png")];
            },
            cancellationToken: Ct
        );

        Assert.Equal(CdnUrl(channel, Assert.Single(edited.Attachments).Id, "new.png"), Assert.Single(edited.Embeds).Image!.Url);
        Assert.Equal(edited.Embeds[0].Image!.Url, discord.Interactions.GetResult(first.InteractionId).Response!.Embeds[0].Image!.Url);
    }

    [Fact]
    [Parity(EditOriginalRoute)]
    public async Task ModifyResponse_EmbedThatNamesARetainedAttachment_IsRewrittenToItsCdnUrl()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        using var rest = discord.CreateRestClient();
        var (first, interaction) = await RespondAsync(
            discord,
            alice,
            channel,
            new InteractionMessageProperties { Content = "pong", Attachments = [File("keep.png")] }
        );
        var kept = Assert.Single(first.Response!.Attachments);

        // NetCord can only replace the attachments of a message: keeping one takes a raw body (the retained ID is not the index of an upload).
        using var edited = await SendRawAsync(
            rest,
            HttpMethod.Patch,
            $"/webhooks/{discord.ApplicationId}/{interaction.Token}/messages/@original",
            "{\"embeds\":[{\"image\":{\"url\":\"attachment://keep.png\"}}],\"attachments\":[{\"id\":\"" + kept.Id + "\"}]}"
        );

        Assert.Equal(
            CdnUrl(channel, kept.Id, "keep.png"),
            edited.RootElement.GetProperty("embeds")[0].GetProperty("image").GetProperty("url").GetString()
        );
    }

    [Fact]
    [Parity(EditMessageRoute)]
    public async Task ModifyFollowupMessageAsync_EmbedThatNamesTheNewAttachment_IsRewrittenAndAnUnknownNameIsKept()
    {
        var (discord, channel, alice) = Seed();
        await using var _ = discord;
        var (_, interaction) = await RespondAsync(discord, alice, channel, new InteractionMessageProperties { Content = "pong" });
        var followup = await interaction.SendFollowupMessageAsync("v1", cancellationToken: Ct);

        var edited = await interaction.ModifyFollowupMessageAsync(
            followup.Id,
            m =>
            {
                m.Embeds = [Picture("attachment://new.png"), Picture("attachment://gone.png")];
                m.Attachments = [File("new.png")];
            },
            cancellationToken: Ct
        );

        Assert.Equal(
            [CdnUrl(channel, Assert.Single(edited.Attachments).Id, "new.png"), "attachment://gone.png"],
            edited.Embeds.Select(e => e.Image!.Url)
        );
    }
}
