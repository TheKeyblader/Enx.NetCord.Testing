using System.Text.Json;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// The <c>mention_channels</c> of the copy a follower receives (M4-REST-02C; <c>message.mdx</c>, note 3 of the message object), read by the
/// NetCord types. Which channels are « textual » and « visible to everyone » is a hypothesis.
/// </summary>
public sealed class CrosspostMentionChannelsTests
{
    private const string Crosspost = "POST /channels/{channel_id}/messages/{message_id}/crosspost";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Crosspost)]
    [Parity("MESSAGE_CREATE")]
    public async Task CrosspostMessageAsync_ChannelMentions_NamesThoseEveryoneSeesInTheFollowedGuild()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var big = source.AnnouncementChannel("big-news");
        var lounge = source.VoiceChannel("lounge");
        var staff = source.TextChannel("staff");
        staff.SetPermissionOverwrite(source.Id, deny: Permissions.ViewChannel);
        var forum = source.ForumChannel("forum");
        var alice = source.Member("alice");
        var open = big.Thread("open", alice);
        var secret = source.TextChannel("help").PrivateThread("secret", alice);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var elsewhere = guild.TextChannel("elsewhere");
        var content =
            $"<#{big.Id}> <#{staff.Id}> <#{elsewhere.Id}> <#{lounge.Id}> <#{forum.Id}> <#{open.Id}> <#{secret.Id}> <#1> <#{big.Id}>";
        var original = news.Message(content, alice);
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildMessages | GatewayIntents.MessageContent });
        var dispatched = new List<Message>();
        client.MessageCreate += message =>
        {
            dispatched.Add(message);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await client.Rest.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);

        await client.Rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var copy = (await client.Rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        (ulong, ulong, string, ChannelType)[] expected =
        [
            (big.Id, source.Id, "big-news", ChannelType.AnnouncementGuildChannel),
            (lounge.Id, source.Id, "lounge", ChannelType.VoiceGuildChannel),
            (open.Id, source.Id, "open", ChannelType.AnnouncementGuildThread),
        ];
        Assert.Equal(expected, Named(copy));
        Assert.Equal(expected, Named(dispatched[^1]));
        Assert.Equal(content, copy.Content);
    }

    [Fact]
    [Parity(Crosspost)]
    [Parity("MESSAGE_CREATE")]
    public async Task CrosspostMessageAsync_NoChannelToName_OmitsTheFieldAsOnEveryOtherMessage()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var staff = source.TextChannel("staff");
        staff.SetPermissionOverwrite(source.Id, deny: Permissions.ViewChannel);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = discord.Seed.User("alice");
        var hidden = news.Message($"see <#{staff.Id}>", alice);
        var ordinary = general.Message($"see <#{news.Id}>", alice);
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);

        await rest.CrosspostMessageAsync(news.Id, hidden, cancellationToken: Ct);

        var copy = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        Assert.Empty(copy.MentionedChannels);
        Assert.False(await HasMentionChannels(rest, general.Id, copy.Id));
        Assert.False(await HasMentionChannels(rest, general.Id, ordinary));
        Assert.False(await HasMentionChannels(rest, news.Id, hidden));
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_PublicThreadOfAHiddenChannel_IsNotNamed()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var staff = source.TextChannel("staff");
        staff.SetPermissionOverwrite(source.Id, deny: Permissions.ViewChannel);
        var alice = source.Member("alice");
        var inside = staff.Thread("inside", alice);
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var original = news.Message($"see <#{inside.Id}>", alice);
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);

        await rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);

        var copy = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        Assert.Equal($"see <#{inside.Id}>", copy.Content);
        Assert.False(await HasMentionChannels(rest, general.Id, copy.Id));
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_ChannelRenamedThenHiddenAfterTheCopy_IsStillNamedAsItWas()
    {
        // Hypothesis: the field is fixed when the copy is made.
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var rules = source.TextChannel("rules");
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var original = news.Message($"<#{rules.Id}>", discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);
        await rest.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);

        await rest.ModifyGuildChannelAsync(rules.Id, o => o.Name = "renamed", cancellationToken: Ct);
        rules.SetPermissionOverwrite(source.Id, deny: Permissions.ViewChannel);

        var copy = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        var named = Assert.Single(copy.MentionedChannels);
        Assert.Equal((rules.Id, "rules"), (named.Id, named.Name));
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_TextDisplayOfComponentsV2_NamesItsChannels()
    {
        // Hypothesis: the text of a Components V2 message is that of its Text Displays, as for its other mentions.
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var rules = source.TextChannel("rules");
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);
        var original = await rest.SendMessageAsync(
            news.Id,
            new() { Flags = MessageFlags.IsComponentsV2, Components = [new TextDisplayProperties($"<#{rules.Id}>")] },
            cancellationToken: Ct
        );

        await rest.CrosspostMessageAsync(news.Id, original.Id, cancellationToken: Ct);

        var copy = (await rest.GetMessagesAsync(general.Id).ToListAsync(Ct))[0];
        Assert.Equal(rules.Id, Assert.Single(copy.MentionedChannels).Id);
    }

    [Fact]
    [Parity(Crosspost)]
    public async Task CrosspostMessageAsync_CopyPublishedAgain_KeepsTheChannelsAndAttachmentsOfTheFirstOriginal()
    {
        await using var discord = FakeDiscord.Create();
        var source = discord.Seed.Guild("Source");
        var news = source.AnnouncementChannel("news");
        var rules = source.TextChannel("rules");
        var guild = discord.Seed.Guild("Test", features: ["NEWS"]);
        var middle = guild.TextChannel("middle");
        var last = guild.TextChannel("last");
        using var rest = discord.CreateRestClient();
        await rest.FollowAnnouncementGuildChannelAsync(news.Id, middle.Id, cancellationToken: Ct);
        var original = await rest.SendMessageAsync(
            news.Id,
            new() { Content = $"<#{rules.Id}>", Attachments = [new("notes.txt", new MemoryStream([1, 2, 3]))] },
            cancellationToken: Ct
        );
        await rest.CrosspostMessageAsync(news.Id, original.Id, cancellationToken: Ct);
        var first = (await rest.GetMessagesAsync(middle.Id).ToListAsync(Ct))[0];
        await rest.ModifyGuildChannelAsync(middle.Id, o => o.ChannelType = ChannelType.AnnouncementGuildChannel, cancellationToken: Ct);
        await rest.FollowAnnouncementGuildChannelAsync(middle.Id, last.Id, cancellationToken: Ct);

        await rest.CrosspostMessageAsync(middle.Id, first.Id, cancellationToken: Ct);

        var second = (await rest.GetMessagesAsync(last.Id).ToListAsync(Ct))[0];
        Assert.Equal(rules.Id, Assert.Single(second.MentionedChannels).Id);
        Assert.Equal(Assert.Single(original.Attachments).Url, Assert.Single(second.Attachments).Url);
        Assert.Equal((middle.Id, first.Id), (second.MessageReference!.ChannelId, second.MessageReference.MessageId));
    }

    private static (ulong Id, ulong GuildId, string Name, ChannelType Type)[] Named(RestMessage message) =>
        [.. message.MentionedChannels.Select(channel => (channel.Id, channel.GuildId, channel.Name, channel.Type))];

    private static async Task<bool> HasMentionChannels(RestClient rest, ulong channelId, ulong messageId)
    {
        using var response = await rest.SendRequestAsync(
            HttpMethod.Get,
            $"/channels/{channelId}/messages/{messageId}",
            cancellationToken: Ct
        );
        using var json = await JsonDocument.ParseAsync(response, cancellationToken: Ct);
        return json.RootElement.TryGetProperty("mention_channels", out _);
    }
}
