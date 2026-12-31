using Enx.NetCord.Testing.Conformance.Contract;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Following an announcement channel and the follower webhook it creates (M4-REST-02C), driven through the real NetCord
/// <see cref="RestClient"/>, with every request and response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ChannelFollowersConformanceTests
{
    private const string FollowRoute = "POST /channels/{channel_id}/followers";
    private const string ChannelListRoute = "GET /channels/{channel_id}/webhooks";
    private const string GuildListRoute = "GET /guilds/{guild_id}/webhooks";
    private const string GetRoute = "GET /webhooks/{webhook_id}";
    private const string ModifyRoute = "PATCH /webhooks/{webhook_id}";
    private const string CrosspostRoute = "POST /channels/{channel_id}/messages/{message_id}/crosspost";
    private const string MessagesRoute = "GET /channels/{channel_id}/messages";
    private const string AuditLogRoute = "GET /guilds/{guild_id}/audit-logs";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(FollowRoute)]
    [Parity(ChannelListRoute)]
    [Parity(GuildListRoute)]
    [Parity(GetRoute)]
    [Parity(ModifyRoute)]
    [Parity(CrosspostRoute)]
    public async Task FollowThenPublish_ConformToTheFollowerWebhookAndItsMessages()
    {
        await using var discord = FakeDiscord.Create();
        var news = discord.Seed.Guild("Source").AnnouncementChannel("news");
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        // The text names a channel, so the copy has mention_channels.
        var original = news.Message($"release 1.0 in <#{news.Id}>", discord.Seed.User("alice"));
        using var bot = discord.CreateRestClient();

        var followed = await bot.FollowAnnouncementGuildChannelAsync(news.Id, general.Id, cancellationToken: Ct);
        await bot.GetChannelWebhooksAsync(general.Id, cancellationToken: Ct);
        await bot.GetGuildWebhooksAsync(guild.Id, cancellationToken: Ct);
        await bot.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct);
        await bot.ModifyWebhookAsync(followed.WebhookId, o => o.Name = "renamed", cancellationToken: Ct);
        await bot.CrosspostMessageAsync(news.Id, original, cancellationToken: Ct);
        var received = await bot.GetMessagesAsync(general.Id).ToListAsync(Ct);
        await bot.GetGuildAuditLogAsync(guild.Id).ToListAsync(Ct);

        Assert.Equal(2, received.Count);
        Assert.Equal(news.Id, Assert.Single(received[0].MentionedChannels).Id);
        ContractAssert.Conforms(
            discord,
            FollowRoute,
            ChannelListRoute,
            GuildListRoute,
            GetRoute,
            ModifyRoute,
            CrosspostRoute,
            MessagesRoute,
            AuditLogRoute
        );
    }
}
