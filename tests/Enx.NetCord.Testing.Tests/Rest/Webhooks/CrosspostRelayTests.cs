using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// What a follower receives (M4-REST-02C): the copy of each published message, the Gateway events of the follow, and its audit log entry.
/// </summary>
public sealed class CrosspostRelayTests
{
    private const string Follow = "POST /channels/{channel_id}/followers";
    private const string Crosspost = "POST /channels/{channel_id}/messages/{message_id}/crosspost";
    private const string Log = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_FollowedChannel_CopiesTheMessageToEachFollower()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var guild = discord.Seed.Guild("Test");
        var first = guild.TextChannel("first");
        var second = guild.TextChannel("second");
        using var rest = discord.CreateRestClient();
        var one = await rest.FollowAnnouncementGuildChannelAsync(news.Id, first.Id, cancellationToken: Ct);
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, second.Id, cancellationToken: Ct);
        var original = await rest.SendMessageAsync(
            news.Id,
            new()
            {
                Content = "release 1.0 @everyone",
                Embeds = [new() { Title = "notes" }],
                Attachments = [new("notes.txt", new MemoryStream([1, 2, 3]))],
            },
            cancellationToken: Ct
        );

        var crossposted = await rest.CrosspostMessageAsync(news.Id, original.Id, cancellationToken: Ct);

        var copy = (await Messages(rest, first.Id))[0];
        Assert.Equal(MessageFlags.Crossposted, crossposted.Flags);
        Assert.Equal(
            (MessageType.Default, MessageFlags.IsCrosspost, "release 1.0 @everyone", (ulong?)one.WebhookId, (ulong?)null),
            (copy.Type, copy.Flags, copy.Content, copy.WebhookId, copy.ApplicationId)
        );
        Assert.Equal((one.WebhookId, "Source", true), (copy.Author.Id, copy.Author.Username, copy.Author.IsBot));
        Assert.Equal("notes", Assert.Single(copy.Embeds).Title);
        Assert.Equal(Assert.Single(original.Attachments).Url, Assert.Single(copy.Attachments).Url);
        Assert.False(copy.MentionEveryone);
        var reference = copy.MessageReference!;
        Assert.Equal((original.Id, news.Id, (ulong?)source.Id), (reference.MessageId, reference.ChannelId, reference.GuildId));
        Assert.Equal(MessageFlags.IsCrosspost, (await Messages(rest, second.Id))[0].Flags);
        Assert.Equal(2, (await Messages(rest, first.Id)).Count);
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_PollOrForward_IsNotCopied()
    {
        // Hypothesis: a follower receives neither.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var news = guild.AnnouncementChannel("news");
        var target = guild.TextChannel("general");
        var alice = discord.Seed.User("alice");
        var said = target.Message("said", alice);
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        var poll = await rest.SendMessageAsync(
            news.Id,
            new() { Poll = new(new() { Text = "?" }, [new(new() { Text = "yes" })]) },
            cancellationToken: Ct
        );
        var forward = await rest.SendMessageAsync(
            news.Id,
            new() { MessageReference = MessageReferenceProperties.Forward(target.Id, said) },
            cancellationToken: Ct
        );
        var before = (await Messages(rest, target.Id)).Count;

        await rest.CrosspostMessageAsync(news.Id, poll.Id, cancellationToken: Ct);
        await rest.CrosspostMessageAsync(news.Id, forward.Id, cancellationToken: Ct);

        Assert.Equal(before, (await Messages(rest, target.Id)).Count);
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_WithoutMessageContent_TheCopyOfTheBotsOwnMessageReadsEmpty()
    {
        // The copy is a message of a follower webhook, which no application owns: none of the exceptions of the intent applies.
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = default });
        var guild = discord.Seed.Guild("Test");
        var news = guild.AnnouncementChannel("news");
        var target = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        var original = await rest.SendMessageAsync(news.Id, "release 1.0", cancellationToken: Ct);

        var crossposted = await rest.CrosspostMessageAsync(news.Id, original.Id, cancellationToken: Ct);

        Assert.Equal("release 1.0", crossposted.Content);
        Assert.Equal(string.Empty, (await Messages(rest, target.Id))[0].Content);
        Assert.Equal("release 1.0", discord.Messages.In(target.Id).All[^1].Content);
    }

    [Fact]
    [Parity(Crosspost)]
    [Parity("MESSAGE_CREATE")]
    public async Task CrosspostMessageAsync_TargetTheBotNoLongerSees_StoresTheCopyWithoutDispatchingIt()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        guild.SetRolePermissions(guild.Id, Permissions.ViewChannel | Permissions.ManageWebhooks);
        var target = guild.TextChannel("general");
        var original = news.Message("release 1.0", discord.Seed.User("alice"));
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages | GatewayIntents.MessageContent });
        var created = new List<ulong>();
        client.MessageCreate += message =>
        {
            created.Add(message.ChannelId);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        target.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([target.Id], created);
        created.Clear();

        await client.Rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(created);
        Assert.Equal("release 1.0", discord.Messages.In(target.Id).All[^1].Content);
    }

    [Fact]
    [Parity(Crosspost)]
    [Parity("MESSAGE_CREATE")]
    public async Task CrosspostMessageAsync_TargetInAGuildTheBotLeft_StoresTheCopyWithoutDispatchingIt()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var guild = discord.Seed.Guild("Test");
        var target = guild.TextChannel("general");
        var original = news.Message("release 1.0", discord.Seed.User("alice"));
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var created = new List<ulong>();
        client.MessageCreate += message =>
        {
            created.Add(message.ChannelId);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        await client.Rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        Assert.Equal([target.Id], created);
        created.Clear();

        await client.Rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(created);
        Assert.Equal("release 1.0", discord.Messages.In(target.Id).All[^1].Content);
    }

    [Fact]
    [Parity("WEBHOOKS_UPDATE")]
    public async Task DeleteChannelAsync_FollowedChannel_SendsNoWebhooksUpdateToTheFollower()
    {
        // Hypothesis: the followers of a deleted channel stay, silently.
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Source").AnnouncementChannel("news");
        var target = discord.Seed.Guild("Test").TextChannel("general");
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildWebhooks });
        var updated = new List<ulong>();
        client.WebhooksUpdate += args =>
        {
            updated.Add(args.ChannelId);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);
        updated.Clear();

        await client.Rest.DeleteChannelAsync(news.Id, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Empty(updated);
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("CHANNEL_DELETE");
    }

    [Fact]
    [Parity(Follow)]
    [Parity("WEBHOOKS_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task FollowThenCrosspost_Gateway_AnnouncesTheWebhookAndEachMessageOfTheTarget()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var news = guild.AnnouncementChannel("news");
        var target = guild.TextChannel("general");
        var original = news.Message("release 1.0", discord.Seed.User("alice"));
        using var client = discord.CreateGatewayClient(
            new() { Intents = GatewayIntents.GuildWebhooks | GatewayIntents.GuildMessages | GatewayIntents.MessageContent }
        );
        var updated = new List<ulong>();
        var created = new List<(ulong ChannelId, MessageType Type, string Content)>();
        client.WebhooksUpdate += args =>
        {
            updated.Add(args.ChannelId);
            return default;
        };
        client.MessageCreate += message =>
        {
            created.Add((message.ChannelId, message.Type, message.Content));
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        await client.Rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, cancellationToken: Ct);
        await client.Rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([target.Id], updated);
        Assert.Equal([(target.Id, MessageType.ChannelFollowAdd, "Test"), (target.Id, MessageType.Default, "release 1.0")], created);
    }

    [Fact]
    [Parity(Follow)]
    [Parity(Log)]
    public async Task FollowAsync_WithAReason_WritesAWebhookCreateEntryInTheTargetGuild()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var guild = discord.Seed.Guild("Test");
        var target = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var followed = await rest.FollowAnnouncementGuildChannelAsync(news.Id, target.Id, Reason("news wanted"), Ct);

        var entry = Assert.Single(await ReadLogAsync(rest, guild.Id));
        Assert.Equal(
            (AuditLogEvent.WebhookCreate, (ulong?)followed.WebhookId, (ulong?)discord.ApplicationId, "news wanted"),
            (entry.ActionType, entry.TargetId, entry.UserId, entry.Reason)
        );
        Assert.Equal(["name: none -> \"Source\"", $"channel_id: none -> \"{target.Id}\""], ChangesOf(entry));
        var listed = Assert.Single(entry.Data.Webhooks.Values);
        Assert.Equal((WebhookType.ChannelFollower, source.Id, news.Id), (listed.Type, listed.Guild!.Id, listed.Channel!.Id));
        Assert.Empty(await ReadLogAsync(rest, source.Id));
    }

    private static async Task<IReadOnlyList<RestMessage>> Messages(RestClient rest, ulong channelId) =>
        await rest.GetMessagesAsync(channelId).ToListAsync(Ct);
}
