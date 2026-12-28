using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// <c>POST /webhooks/{webhook_id}/{webhook_token}</c> for an incoming webhook (M4-REST-02), through the real NetCord
/// <see cref="WebhookClient"/>.
/// </summary>
public sealed class ExecuteWebhookTests
{
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(FakeDiscord Discord, RestClient Bot, ulong GuildId, ulong ChannelId, IncomingWebhook Webhook)> SetupAsync(
        FakeDiscordOptions? options = null
    )
    {
        var discord = FakeDiscord.Create(options);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        return (discord, rest, guild.Id, general.Id, webhook);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_Wait_ReturnsAMessageOfTheWebhookAndPublishesMessageCreatedWithoutMember()
    {
        var (discord, rest, guildId, channelId, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);
        using var subscription = discord.State.SubscribeGateway();

        var message = await client.ExecuteAsync(new WebhookMessageProperties { Content = "hello" }, wait: true, cancellationToken: Ct);

        Assert.NotNull(message);
        Assert.Equal(("hello", channelId), (message.Content, message.ChannelId));
        Assert.Equal((webhook.Id, discord.ApplicationId), (message.WebhookId, message.ApplicationId));
        Assert.Equal((webhook.Id, "hook", true), (message.Author.Id, message.Author.Username, message.Author.IsBot));
        var created = Assert.IsType<MessageCreated>(Assert.Single(Drain(subscription)));
        Assert.Equal((guildId, message.Id), (created.Message.GuildId, created.Message.Id));
        Assert.Null(created.AuthorMember);
        var read = await rest.GetMessageAsync(channelId, message.Id, cancellationToken: Ct);
        Assert.Equal((webhook.Id, "hook", "hello"), (read.Author.Id, read.Author.Username, read.Content));
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetUserAsync(webhook.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10013
        );
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_WithoutWait_Answers204AndStillSends()
    {
        var (discord, rest, _, channelId, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);

        var message = await client.ExecuteAsync(new WebhookMessageProperties { Content = "quiet" }, cancellationToken: Ct);

        Assert.Null(message);
        Assert.Equal(HttpStatusCode.NoContent, discord.Recorded.Requests[^1].StatusCode);
        Assert.Equal("quiet", Assert.Single(await rest.GetMessagesAsync(channelId).ToListAsync(Ct)).Content);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_UsernameAndAvatarUrl_OverrideTheAuthorOfThatMessageOnly()
    {
        var (discord, rest, _, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);

        var overridden = await client.ExecuteAsync(
            new WebhookMessageProperties
            {
                Content = "a",
                Username = "Robin",
                AvatarUrl = "https://example.com/robin.png",
            },
            wait: true,
            cancellationToken: Ct
        );
        var plain = await client.ExecuteAsync(new WebhookMessageProperties { Content = "b" }, wait: true, cancellationToken: Ct);

        Assert.Equal((webhook.Id, "Robin"), (overridden!.Author.Id, overridden.Author.Username));
        Assert.NotNull(overridden.Author.AvatarHash);
        Assert.Equal(("hook", null), (plain!.Author.Username, plain.Author.AvatarHash));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_EmbedsFileComponentsPollAndFlags_AreKept()
    {
        var (discord, rest, _, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);
        using var file = new MemoryStream([1, 2, 3]);

        var message = await client.ExecuteAsync(
            new WebhookMessageProperties
            {
                Content = "all",
                Embeds = [new EmbedProperties { Title = "card", Image = "attachment://a.bin" }],
                Attachments = [new AttachmentProperties("a.bin", file)],
                Components = [new ActionRowProperties([new ButtonProperties("go", "Go", ButtonStyle.Primary)])],
                Poll = new MessagePollProperties(new MessagePollMediaProperties { Text = "q?" }, [new(new() { Text = "yes" })]),
                Flags = MessageFlags.SuppressNotifications,
                Tts = true,
            },
            wait: false,
            cancellationToken: Ct
        );

        // A file makes the execution wait (webhook.mdx, Execute Webhook), but NetCord discards the body without wait.
        Assert.Null(message);
        Assert.Equal(HttpStatusCode.OK, discord.Recorded.Requests[^1].StatusCode);
        var sent = Assert.Single(await rest.GetMessagesAsync(webhook.ChannelId!.Value).ToListAsync(Ct));
        Assert.Equal("card", Assert.Single(sent.Embeds).Title);
        Assert.EndsWith("/a.bin", Assert.Single(sent.Embeds).Image!.Url);
        Assert.Equal("a.bin", Assert.Single(sent.Attachments).FileName);
        Assert.Single(sent.Components);
        Assert.NotNull(sent.Poll);
        Assert.Equal(MessageFlags.SuppressNotifications, sent.Flags);
        Assert.True(sent.IsTts);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_MentionsWithoutAllowedMentions_ParsesEveryType()
    {
        var (discord, rest, guildId, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);
        var role = await rest.CreateGuildRoleAsync(guildId, new RoleProperties { Name = "staff" }, cancellationToken: Ct);
        var bot = discord.ApplicationId;

        var all = await client.ExecuteAsync(
            new WebhookMessageProperties { Content = $"<@{bot}> <@&{role.Id}> @everyone" },
            wait: true,
            cancellationToken: Ct
        );
        var none = await client.ExecuteAsync(
            new WebhookMessageProperties
            {
                Content = $"<@{bot}> <@&{role.Id}> @everyone",
                AllowedMentions = AllowedMentionsProperties.None,
            },
            wait: true,
            cancellationToken: Ct
        );

        Assert.True(all!.MentionEveryone);
        Assert.Equal([bot], all.MentionedUsers.Select(user => user.Id));
        Assert.Equal([role.Id], all.MentionedRoleIds);
        Assert.False(none!.MentionEveryone);
        Assert.Empty(none.MentionedUsers);
        Assert.Empty(none.MentionedRoleIds);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("message-content")]
    // That the messages of a webhook of the application are its own for MESSAGE_CONTENT is a hypothesis.
    public async Task ExecuteAsync_WithoutTheMessageContentIntent_TheApplicationStillReadsItsWebhookMessages()
    {
        var (discord, rest, _, channelId, webhook) = await SetupAsync(new FakeDiscordOptions { PrivilegedIntents = default });
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);

        var plain = await client.ExecuteAsync(new WebhookMessageProperties { Content = "readable" }, wait: true, cancellationToken: Ct);
        var v2 = await client.ExecuteAsync(
            new WebhookMessageProperties
            {
                Components = [new TextDisplayProperties($"hi <@{discord.ApplicationId}>")],
                Flags = MessageFlags.IsComponentsV2,
            },
            wait: true,
            cancellationToken: Ct
        );

        Assert.Equal("readable", (await rest.GetMessageAsync(channelId, plain!.Id, cancellationToken: Ct)).Content);
        var read = await rest.GetMessageAsync(channelId, v2!.Id, cancellationToken: Ct);
        Assert.Single(read.Components);
        Assert.Equal([discord.ApplicationId], read.MentionedUsers.Select(user => user.Id));
    }

    [Theory]
    [InlineData("username")]
    [InlineData("content")]
    [InlineData("avatar_url")]
    [InlineData("thread_name")]
    [Parity(ExecuteRoute)]
    [Parity("50035")]
    public async Task ExecuteAsync_InvalidField_Returns50035AndSendsNothing(string field)
    {
        var (discord, rest, _, channelId, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);
        var message = new WebhookMessageProperties { Content = "ok" };
        switch (field)
        {
            case "username":
                message.Username = "Clyde";
                break;
            case "content":
                message.Content = new string('a', 2001);
                break;
            case "avatar_url":
                message.AvatarUrl = "not a url";
                break;
            default:
                message.ThreadName = new string('a', 101);
                break;
        }

        var exception = await Assert.ThrowsAsync<RestException>(() => client.ExecuteAsync(message, wait: true, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Single(FieldErrors(exception, field));
        Assert.Empty(await rest.GetMessagesAsync(channelId).ToListAsync(Ct));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50035")]
    public async Task ExecuteWebhook_PollThatIsNoObject_ReportsItOnce()
    {
        var (discord, rest, _, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.SendRequestAsync(
                HttpMethod.Post,
                Json("""{"content":"x","poll":"nope"}"""),
                $"/webhooks/{webhook.Id}/{webhook.Token}",
                cancellationToken: Ct
            )
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal("MODEL_TYPE_CONVERT", Assert.Single(FieldErrors(exception, "poll")).Code);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("50006")]
    public async Task ExecuteAsync_NothingToShow_Returns50006()
    {
        var (discord, rest, _, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var client = ClientOf(webhook, rest);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            client.ExecuteAsync(new WebhookMessageProperties { Username = "x" }, wait: true, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50006);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("10015")]
    [Parity("50027")]
    public async Task ExecuteWebhookAsync_UnknownWebhookOrWrongToken_IsRefused()
    {
        var (discord, rest, _, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        var message = new WebhookMessageProperties { Content = "x" };

        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.ExecuteWebhookAsync(424242, webhook.Token, message, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10015
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.ExecuteWebhookAsync(webhook.Id, "wrong", message, cancellationToken: Ct)),
            HttpStatusCode.Unauthorized,
            50027
        );
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("220001")]
    [Parity("220002")]
    [Parity("220003")]
    [Parity("10003")]
    public async Task ExecuteAsync_ThreadFields_FollowTheChannelType()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: ["COMMUNITY"]);
        var forum = guild.ForumChannel("forum");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var inForum = await rest.CreateWebhookAsync(forum.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var inText = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        var message = new WebhookMessageProperties { Content = "x" };
        var named = new WebhookMessageProperties { Content = "x", ThreadName = "post" };

        async Task<RestException> Execute(IncomingWebhook webhook, WebhookMessageProperties sent, ulong? threadId = null) =>
            await Assert.ThrowsAsync<RestException>(() =>
                rest.ExecuteWebhookAsync(webhook.Id, webhook.Token, sent, threadId: threadId, cancellationToken: Ct)
            );

        AssertError(await Execute(inForum, message), HttpStatusCode.BadRequest, 220001);
        AssertError(await Execute(inForum, named, threadId: 424242), HttpStatusCode.BadRequest, 220002);
        AssertError(await Execute(inText, named), HttpStatusCode.BadRequest, 220003);
        AssertError(await Execute(inText, message, threadId: 424242), HttpStatusCode.NotFound, 10003);
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            rest.ExecuteWebhookAsync(inForum.Id, inForum.Token, named, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("MESSAGE_CREATE")]
    public async Task ExecuteAsync_GatewayClient_ReceivesMessageCreateOfTheWebhook()
    {
        var (discord, rest, guildId, _, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = rest;
        using var gateway = discord.CreateGatewayClient();
        var received = new List<Message>();
        gateway.MessageCreate += message =>
        {
            received.Add(message);
            return default;
        };
        await gateway.StartAsync(cancellationToken: Ct);
        using var client = ClientOf(webhook, rest);

        await client.ExecuteAsync(new WebhookMessageProperties { Content = "over the gateway" }, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var message = Assert.Single(received);
        Assert.Equal((guildId, webhook.Id, "over the gateway"), (message.GuildId, message.WebhookId, message.Content));
        Assert.Equal((webhook.Id, "hook"), (message.Author.Id, message.Author.Username));
        Assert.IsNotType<GuildUser>(message.Author);
    }
}
