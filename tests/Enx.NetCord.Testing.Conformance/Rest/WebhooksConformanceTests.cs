using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The webhook resource and the incoming webhook part of the token routes (M4-REST-02), driven through the real NetCord clients, with every
/// request and response checked against the OpenAPI contract.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class WebhooksConformanceTests
{
    private const string CreateRoute = "POST /channels/{channel_id}/webhooks";
    private const string ChannelListRoute = "GET /channels/{channel_id}/webhooks";
    private const string GuildListRoute = "GET /guilds/{guild_id}/webhooks";
    private const string GetRoute = "GET /webhooks/{webhook_id}";
    private const string ModifyRoute = "PATCH /webhooks/{webhook_id}";
    private const string DeleteRoute = "DELETE /webhooks/{webhook_id}";
    private const string GetByTokenRoute = "GET /webhooks/{webhook_id}/{webhook_token}";
    private const string ModifyByTokenRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}";
    private const string DeleteByTokenRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetMessageRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditMessageRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteMessageRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(FakeDiscord Discord, RestClient Bot, ulong GuildId, ulong ChannelId, IncomingWebhook Webhook)> SetupAsync()
    {
        var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var bot = discord.CreateRestClient();
        var webhook = await bot.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        return (discord, bot, guild.Id, general.Id, webhook);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(ChannelListRoute)]
    [Parity(GuildListRoute)]
    public async Task CreateAndListWebhooks_ConformToTheIncomingWebhook()
    {
        var (discord, bot, guildId, channelId, webhook) = await SetupAsync();
        await using var _ = discord;
        using var __ = bot;

        var inChannel = await bot.GetChannelWebhooksAsync(channelId, cancellationToken: Ct);
        var inGuild = await bot.GetGuildWebhooksAsync(guildId, cancellationToken: Ct);

        Assert.Equal(webhook.Id, Assert.Single(inChannel).Id);
        Assert.Equal(webhook.Id, Assert.Single(inGuild).Id);
        ContractAssert.Conforms(discord, CreateRoute, ChannelListRoute, GuildListRoute);
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(ModifyRoute)]
    [Parity(DeleteRoute)]
    [Parity("10015")]
    public async Task ReadModifyAndDeleteByTheBot_ConformToTheWebhookAndItsError()
    {
        var (discord, bot, _, _, webhook) = await SetupAsync();
        await using var _d = discord;
        using var _b = bot;

        await bot.GetWebhookAsync(webhook.Id, cancellationToken: Ct);
        var renamed = await bot.ModifyWebhookAsync(webhook.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await bot.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() => bot.GetWebhookAsync(webhook.Id, cancellationToken: Ct));

        Assert.Equal("renamed", renamed.Name);
        ContractAssert.Conforms(discord, GetRoute, ModifyRoute, DeleteRoute);
    }

    [Fact]
    [Parity(GetByTokenRoute)]
    [Parity(ModifyByTokenRoute)]
    [Parity(DeleteByTokenRoute)]
    [Parity("50027")]
    public async Task ReadModifyAndDeleteByTheToken_ConformToTheWebhookAndItsError()
    {
        var (discord, bot, _, _, webhook) = await SetupAsync();
        await using var _d = discord;
        using var _b = bot;

        await bot.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);
        await bot.ModifyWebhookWithTokenAsync(webhook.Id, webhook.Token, o => o.Name = "renamed", cancellationToken: Ct);
        await Assert.ThrowsAsync<RestException>(() => bot.GetWebhookWithTokenAsync(webhook.Id, "wrong", cancellationToken: Ct));
        await bot.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);

        ContractAssert.Conforms(discord, GetByTokenRoute, ModifyByTokenRoute, DeleteByTokenRoute);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(GetMessageRoute)]
    [Parity(EditMessageRoute)]
    [Parity(DeleteMessageRoute)]
    public async Task ExecuteReadEditAndDeleteAMessage_ConformToMessageResponse()
    {
        var (discord, bot, _, _, webhook) = await SetupAsync();
        await using var _d = discord;
        using var _b = bot;

        var message = await bot.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties
            {
                Content = "hello",
                Username = "Robin",
                Embeds = [new EmbedProperties { Title = "card" }],
                Components = [new ActionRowProperties([new ButtonProperties("a", "A", ButtonStyle.Primary)])],
            },
            wait: true,
            cancellationToken: Ct
        );
        await bot.ExecuteWebhookAsync(webhook.Id, webhook.Token, new WebhookMessageProperties { Content = "quiet" }, cancellationToken: Ct);
        await bot.GetWebhookMessageAsync(webhook.Id, webhook.Token, message!.Id, cancellationToken: Ct);
        await bot.ModifyWebhookMessageAsync(webhook.Id, webhook.Token, message.Id, o => o.Content = "edited", cancellationToken: Ct);
        await bot.DeleteWebhookMessageAsync(webhook.Id, webhook.Token, message.Id, cancellationToken: Ct);

        ContractAssert.Conforms(discord, ExecuteRoute, GetMessageRoute, EditMessageRoute, DeleteMessageRoute);
    }
}
