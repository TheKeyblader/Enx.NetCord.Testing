using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>The permission of the webhook routes of the bot (M4-REST-05D, ADR 0019), through the real NetCord
/// <see cref="RestClient"/>.</summary>
public sealed class WebhookPermissionTests
{
    private const string ListChannel = "GET /channels/{channel_id}/webhooks";
    private const string Create = "POST /channels/{channel_id}/webhooks";
    private const string ListGuild = "GET /guilds/{guild_id}/webhooks";
    private const string Get = "GET /webhooks/{webhook_id}";
    private const string Modify = "PATCH /webhooks/{webhook_id}";
    private const string Delete = "DELETE /webhooks/{webhook_id}";

    private const Permissions Manager = Permissions.ViewChannel | Permissions.ManageWebhooks;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IncomingWebhook> CreateHook(Fixture f, ulong channelId, string name = "hook") =>
        f.Rest.CreateWebhookAsync(channelId, new WebhookProperties(name), cancellationToken: Ct);

    [Fact]
    [Parity(ListChannel)]
    [Parity(Create)]
    [Parity(ListGuild)]
    [Parity("50013")]
    public async Task ListAndCreate_WithoutManageWebhooks_Returns50013()
    {
        await using var f = Plain(Permissions.ViewChannel | Permissions.ManageGuild);
        var category = f.Guild.Category("category");

        await Missing(() => CreateHook(f, f.General.Id));
        await Missing(() => CreateHook(f, f.General.Id, "")); // H1: before the body under a channel
        await Missing(() => CreateHook(f, category.Id)); // before the type of the channel (UR-200)
        await Missing(() => f.Rest.GetChannelWebhooksAsync(f.General.Id, cancellationToken: Ct));
        await Missing(() => f.Rest.GetGuildWebhooksAsync(f.Guild.Id, cancellationToken: Ct));

        f.Grant(Manager);
        Assert.Empty(await f.Rest.GetGuildWebhooksAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(ListChannel)]
    [Parity(Create)]
    [Parity(ListGuild)]
    [Parity(Modify)]
    [Parity(Delete)]
    public async Task WebhookRoutes_WithManageWebhooks_Succeed()
    {
        await using var f = Plain(Manager);
        var other = f.Guild.TextChannel("other");

        var webhook = await CreateHook(f, f.General.Id);
        Assert.Single(await f.Rest.GetChannelWebhooksAsync(f.General.Id, cancellationToken: Ct));
        Assert.Single(await f.Rest.GetGuildWebhooksAsync(f.Guild.Id, cancellationToken: Ct));
        var moved = await f.Rest.ModifyWebhookAsync(webhook.Id, options => options.ChannelId = other.Id, cancellationToken: Ct);
        await f.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);

        Assert.Equal(other.Id, Assert.IsType<IncomingWebhook>(moved).ChannelId);
    }

    [Fact]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    public async Task ModifyAndDelete_WithoutManageWebhooks_Returns50013ButTheOwnerStillReads()
    {
        await using var f = Plain(Manager);
        var webhook = await CreateHook(f, f.General.Id);
        f.Grant(Permissions.ViewChannel);

        await Missing(() => f.Rest.ModifyWebhookAsync(webhook.Id, options => options.Name = "renamed", cancellationToken: Ct)); // H20
        await Missing(() => f.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10015, () => f.Rest.DeleteWebhookAsync(1, cancellationToken: Ct));

        Assert.Equal("hook", (await f.Rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).Name);
    }

    // The webhook routes that require MANAGE_WEBHOOKS require VIEW_CHANNEL too (change-log.mdx, 2022-07-13). The code of the refusal is
    // that of a missing permission, and the owner of a webhook still reading it in a channel it does not see is a hypothesis (UR-200).
    [Fact]
    [Parity(Get)]
    [Parity(Modify)]
    [Parity(Delete)]
    public async Task WebhookRoutes_ChannelTheBotDoesNotView_RefuseChangesAndStillRead()
    {
        await using var f = Plain(Manager);
        var webhook = await CreateHook(f, f.General.Id);
        f.Grant(Permissions.ManageWebhooks);

        await Missing(() => f.Rest.ModifyWebhookAsync(webhook.Id, options => options.Name = "renamed", cancellationToken: Ct));
        await Missing(() => f.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct));

        Assert.Equal("hook", (await f.Rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity(Delete)]
    public async Task Delete_VoiceChannelWithoutConnect_Returns50013()
    {
        await using var f = Plain(Manager | Permissions.Connect);
        var voice = f.Guild.VoiceChannel("voice");
        var webhook = await CreateHook(f, voice.Id);
        f.Grant(Manager);

        // H20: the route has no scope, so the channel access is not judged; without CONNECT no permission applies in the channel.
        await Missing(() => f.Rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Modify)]
    [Parity("50001")]
    public async Task Modify_MoveToAChannelTheBotCannotAccess_Returns50001()
    {
        await using var f = Plain(Manager);
        var voice = f.Guild.VoiceChannel("voice");
        var webhook = await CreateHook(f, f.General.Id);

        await NoAccess(() => f.Rest.ModifyWebhookAsync(webhook.Id, options => options.ChannelId = voice.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Modify)]
    [Parity("50013")]
    public async Task Modify_MoveToAChannelWhereTheBotCannotManageWebhooks_Returns50013AndMovesNothing()
    {
        await using var f = Plain(Manager);
        var other = f.Guild.TextChannel("other");
        other.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ManageWebhooks);
        var webhook = await CreateHook(f, f.General.Id);

        await Missing(() => f.Rest.ModifyWebhookAsync(webhook.Id, options => options.ChannelId = other.Id, cancellationToken: Ct));

        var read = (IncomingWebhook)await f.Rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct);
        Assert.Equal(f.General.Id, read.ChannelId);
    }

    [Fact]
    [Parity(Create)]
    public async Task Create_BotInTimeout_Returns50013()
    {
        await using var f = Plain(Manager);
        f.Guild.SetMemberTimeout(f.Discord.ApplicationId, TimeSpan.FromHours(1));

        await Missing(() => CreateHook(f, f.General.Id)); // H8
    }

    [Fact]
    [Parity(Create)]
    [Parity(Delete)]
    public async Task WebhookRoutes_BotOwnerOfTheGuild_NeedsNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", ownerId: discord.ApplicationId, botPermissions: 0);
        var general = guild.TextChannel("general");
        guild.SetRolePermissions(guild.Id, 0);
        using var rest = discord.CreateRestClient();

        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);
    }

    [Fact]
    [Parity(Create)]
    public async Task Create_InADirectMessage_AsksNoPermission()
    {
        await using var discord = FakeDiscord.Create();
        var channel = discord.Seed.DMChannel(discord.Seed.User("alice"));
        using var rest = discord.CreateRestClient();

        await AssertRefusedAsync(HttpStatusCode.Forbidden, 50003, () =>
            rest.CreateWebhookAsync(channel.Id, new WebhookProperties("hook"), cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity("DELETE /webhooks/{webhook_id}/{webhook_token}")]
    public async Task TokenRoutes_BotWithoutAnyPermission_AreNotJudged()
    {
        await using var f = Plain(Manager);
        var webhook = await CreateHook(f, f.General.Id);
        f.Grant(0);
        using var client = WebhooksTestSupport.ClientOf(webhook, f.Rest);

        await client.GetAsync(cancellationToken: Ct);
        await client.ExecuteAsync(new() { Content = "hi" }, cancellationToken: Ct);
        await client.DeleteAsync(cancellationToken: Ct);
    }
}
