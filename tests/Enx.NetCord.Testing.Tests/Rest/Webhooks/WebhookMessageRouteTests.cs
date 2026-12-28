using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// The messages of an incoming webhook (M4-REST-02): read, edit and delete through the token, and what the routes of the bot do with them.
/// </summary>
public sealed class WebhookMessageRouteTests
{
    private const string GetRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(
        FakeDiscord Discord,
        RestClient Bot,
        ulong ChannelId,
        IncomingWebhook Webhook,
        RestMessage Message
    )> SetupAsync()
    {
        var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var message = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "first", Username = "Robin" },
            wait: true,
            cancellationToken: Ct
        );
        return (discord, rest, general.Id, webhook, message!);
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(EditRoute)]
    [Parity(DeleteRoute)]
    public async Task WebhookMessage_ReadEditAndDelete_KeepsItsAuthorAndPublishes()
    {
        var (discord, rest, channelId, webhook, sent) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);
        using var subscription = discord.State.SubscribeGateway();

        var read = await client.GetMessageAsync(sent.Id, cancellationToken: Ct);
        var edited = await client.ModifyMessageAsync(sent.Id, o => o.Content = "second @everyone", cancellationToken: Ct);
        await client.DeleteMessageAsync(sent.Id, cancellationToken: Ct);

        Assert.Equal("first", read.Content);
        Assert.Equal(("second @everyone", "Robin", webhook.Id), (edited.Content, edited.Author.Username, edited.Author.Id));
        Assert.True(edited.MentionEveryone);
        Assert.NotNull(edited.EditedAt);
        var changes = Drain(subscription);
        Assert.Equal("Robin", Assert.IsType<MessageEdited>(changes[0]).Author.Username);
        Assert.Equal(sent.Id, Assert.IsType<MessageDeleted>(changes[1]).MessageId);
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetMessageAsync(channelId, sent.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10008
        );
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(EditRoute)]
    [Parity(DeleteRoute)]
    [Parity("10008")]
    public async Task WebhookMessage_MessageOfAnotherSender_Returns10008()
    {
        var (discord, rest, channelId, webhook, _) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;
        using var client = ClientOf(webhook, rest);
        var mine = await rest.SendMessageAsync(channelId, "from the bot", cancellationToken: Ct);
        var other = await rest.CreateWebhookAsync(channelId, new WebhookProperties("other"), cancellationToken: Ct);
        var theirs = await rest.ExecuteWebhookAsync(
            other.Id,
            other.Token,
            new WebhookMessageProperties { Content = "other" },
            wait: true,
            cancellationToken: Ct
        );

        foreach (var id in new[] { mine.Id, theirs!.Id, 424242UL })
        {
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => client.GetMessageAsync(id, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10008
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => client.ModifyMessageAsync(id, o => o.Content = "x", cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10008
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => client.DeleteMessageAsync(id, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10008
            );
        }
    }

    [Fact]
    [Parity(EditRoute)]
    [Parity("50006")]
    [Parity("50035")]
    public async Task ModifyMessageAsync_EmptyOrTooLong_IsRefusedAndKeepsTheMessage()
    {
        var (discord, rest, _, webhook, sent) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);

        var empty = await Assert.ThrowsAsync<RestException>(() =>
            client.ModifyMessageAsync(sent.Id, o => o.Content = string.Empty, cancellationToken: Ct)
        );
        var tooLong = await Assert.ThrowsAsync<RestException>(() =>
            client.ModifyMessageAsync(sent.Id, o => o.Content = new string('a', 2001), cancellationToken: Ct)
        );

        AssertError(empty, HttpStatusCode.BadRequest, 50006);
        AssertError(tooLong, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("first", (await client.GetMessageAsync(sent.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("50005")]
    public async Task ChannelRoutes_WebhookMessage_TheBotCannotEditItButMayDeleteIt()
    {
        var (discord, rest, channelId, _, sent) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;

        var edit = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyMessageAsync(channelId, sent.Id, o => o.Content = "x", cancellationToken: Ct)
        );
        await rest.DeleteMessageAsync(channelId, sent.Id, cancellationToken: Ct);

        AssertError(edit, HttpStatusCode.Forbidden, 50005);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    public async Task ChannelRoutes_ReplyPinAndReactionOnAWebhookMessage_Work()
    {
        var (discord, rest, channelId, webhook, sent) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;

        // A webhook is no user: the reply pings nobody (hypothesis).
        var reply = await rest.SendMessageAsync(
            channelId,
            new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(sent.Id) },
            cancellationToken: Ct
        );
        await rest.PinMessageAsync(channelId, sent.Id, cancellationToken: Ct);
        await rest.AddMessageReactionAsync(channelId, sent.Id, "👍", cancellationToken: Ct);

        Assert.Empty(reply.MentionedUsers);
        Assert.Equal((webhook.Id, "Robin"), (reply.ReferencedMessage!.Author.Id, reply.ReferencedMessage.Author.Username));
        var pinned = await rest.GetMessageAsync(channelId, sent.Id, cancellationToken: Ct);
        Assert.True(pinned.IsPinned);
        Assert.Equal("Robin", pinned.Author.Username);
    }

    [Fact]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("interaction:3/button")]
    // The webhook belongs to the application, so a click on its button is an interaction of the application.
    public async Task Button_OfAWebhookMessage_IsDeliveredAndTheUpdateKeepsTheAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var panel = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties
            {
                Content = "Ready?",
                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
            },
            wait: true,
            cancellationToken: Ct
        );

        await discord
            .Interactions.Button("go", alice, panel!.Id)
            .ExecuteAsync(
                i => i.SendResponseAsync(InteractionCallback.ModifyMessage(o => o.Content = "Gone"), cancellationToken: Ct),
                cancellationToken: Ct
            );

        var updated = await rest.GetMessageAsync(general.Id, panel.Id, cancellationToken: Ct);
        Assert.Equal(("Gone", webhook.Id, "hook"), (updated.Content, updated.Author.Id, updated.Author.Username));
        Assert.Equal(webhook.Id, updated.WebhookId);
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task SendMessageAsync_ForwardOfAWebhookMessage_CopiesIt()
    {
        var (discord, rest, channelId, _, sent) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;

        var forward = await rest.SendMessageAsync(
            channelId,
            new MessageProperties { MessageReference = MessageReferenceProperties.Forward(channelId, sent.Id) },
            cancellationToken: Ct
        );

        Assert.Equal("first", Assert.Single(forward.MessageSnapshots).Message.Content);
        Assert.Null(forward.WebhookId);
        Assert.Equal(discord.ApplicationId, forward.Author.Id);
    }

    [Fact]
    [Parity("interaction:2/message")]
    public async Task MessageCommand_OnAWebhookMessage_ResolvesTheWebhookAsItsAuthor()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "quote me" },
            wait: true,
            cancellationToken: Ct
        );
        RestMessage? target = null;

        await discord
            .Interactions.MessageCommand("Quote", alice, sent!.Id)
            .ExecuteAsync(
                i =>
                {
                    target = Assert.IsType<MessageCommandInteraction>(i).Data.TargetMessage;
                    return Task.CompletedTask;
                },
                cancellationToken: Ct
            );

        Assert.Equal(("quote me", webhook.Id), (target!.Content, target.WebhookId));
        Assert.Equal((webhook.Id, "hook", true), (target.Author.Id, target.Author.Username, target.Author.IsBot));
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("MESSAGE_UPDATE")]
    public async Task EditMessage_SeededOnAWebhookMessage_KeepsTheWebhookAsAuthorAndPublishes()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var sent = await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "first" },
            wait: true,
            cancellationToken: Ct
        );
        using var subscription = discord.State.SubscribeGateway();

        general.EditMessage(sent!.Id, "edited by the test");

        var edited = Assert.IsType<MessageEdited>(Assert.Single(Drain(subscription)));
        Assert.Equal((webhook.Id, "hook"), (edited.Author.Id, edited.Author.Username));
        var read = await rest.GetWebhookMessageAsync(webhook.Id, webhook.Token, sent.Id, cancellationToken: Ct);
        Assert.Equal(("edited by the test", webhook.Id), (read.Content, read.Author.Id));
    }

    [Fact]
    [Parity("GET /channels/{channel_id}/messages/{message_id}")]
    [Parity("POST /channels/{channel_id}/messages")]
    public async Task ChannelRoutes_AfterTheWebhookIsDeleted_StillReadAndReplyToItsMessage()
    {
        var (discord, rest, channelId, webhook, sent) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;

        await rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
        var read = await rest.GetMessageAsync(channelId, sent.Id, cancellationToken: Ct);
        var reply = await rest.SendMessageAsync(
            channelId,
            new MessageProperties { Content = "re", MessageReference = MessageReferenceProperties.Reply(sent.Id) },
            cancellationToken: Ct
        );

        Assert.Equal((webhook.Id, "Robin", "first"), (read.Author.Id, read.Author.Username, read.Content));
        Assert.Equal((webhook.Id, "Robin"), (reply.ReferencedMessage!.Author.Id, reply.ReferencedMessage.Author.Username));
    }

    [Fact]
    [Parity(GetRoute)]
    public async Task GetMessageAsync_AfterTheWebhookMovedOrTheMessageStays_IsStillRead()
    {
        var (discord, rest, channelId, webhook, sent) = await SetupAsync();
        await using var _d = discord;
        using var _r = rest;
        using var client = ClientOf(webhook, rest);
        var guildId = (await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).GuildId!.Value;
        var other = await rest.CreateGuildChannelAsync(
            guildId,
            new GuildChannelProperties("other", ChannelType.TextGuildChannel),
            cancellationToken: Ct
        );

        await rest.ModifyWebhookAsync(webhook.Id, o => o.ChannelId = other.Id, cancellationToken: Ct);

        Assert.Equal(channelId, (await client.GetMessageAsync(sent.Id, cancellationToken: Ct)).ChannelId);
    }
}
