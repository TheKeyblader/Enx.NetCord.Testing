using System.Net;
using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// <c>POST /channels/{channel_id}/followers</c> and the follower webhooks it creates (M4-REST-02C), through the real NetCord
/// <see cref="RestClient"/>.
/// </summary>
public sealed class FollowAnnouncementChannelTests
{
    private const string Follow = "POST /channels/{channel_id}/followers";
    private const string ChannelList = "GET /channels/{channel_id}/webhooks";
    private const string GuildList = "GET /guilds/{guild_id}/webhooks";
    private const string Get = "GET /webhooks/{webhook_id}";
    private const string Modify = "PATCH /webhooks/{webhook_id}";
    private const string Delete = "DELETE /webhooks/{webhook_id}";
    private const string GetByToken = "GET /webhooks/{webhook_id}/{webhook_token}";
    private const string Execute = "POST /webhooks/{webhook_id}/{webhook_token}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(Follow)]
    [Parity(ChannelList)]
    [Parity(GuildList)]
    [Parity(Get)]
    public async Task FollowAsync_AnnouncementChannel_CreatesAFollowerWebhookReadBackByEveryRoute()
    {
        await using var w = await World.CreateAsync();

        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        var inChannel = Assert.Single(await w.Rest.GetChannelWebhooksAsync(w.Target.Id, cancellationToken: Ct));
        var inGuild = Assert.Single(await w.Rest.GetGuildWebhooksAsync(w.Guild.Id, cancellationToken: Ct));
        var read = await w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct);
        Assert.Equal(w.News.Id, followed.Id);
        foreach (var webhook in new[] { inChannel, inGuild, read })
        {
            Assert.IsNotType<IncomingWebhook>(webhook);
            Assert.Equal(
                (followed.WebhookId, WebhookType.ChannelFollower, "Source", w.SourceIcon),
                (webhook.Id, webhook.Type, webhook.Name, webhook.AvatarHash)
            );
            Assert.Equal(((ulong?)w.Guild.Id, (ulong?)w.Target.Id), (webhook.GuildId, webhook.ChannelId));
            Assert.Equal(w.Discord.ApplicationId, webhook.Creator!.Id);
            Assert.Null(webhook.ApplicationId);
            Assert.Null(webhook.Url);
            Assert.Equal((w.SourceGuild.Id, "Source"), (webhook.Guild!.Id, webhook.Guild.Name));
            Assert.Equal(w.News.Id, webhook.Channel!.Id);
        }
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_Announces_TheFollowInTheTargetChannel()
    {
        // Hypothesis: author, content and reference of the CHANNEL_FOLLOW_ADD message.
        await using var w = await World.CreateAsync();

        await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        var message = Assert.Single(await Messages(w.Rest, w.Target.Id));
        Assert.Equal(
            (MessageType.ChannelFollowAdd, w.Discord.ApplicationId, "Source", (MessageFlags)0),
            (message.Type, message.Author.Id, message.Content, message.Flags)
        );
        Assert.Equal((w.News.Id, (ulong?)w.SourceGuild.Id), (message.MessageReference!.ChannelId, message.MessageReference.GuildId));
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_Twice_CreatesTwoWebhooks()
    {
        // Hypothesis: nothing documents a refusal of a second follow, nor of a follow inside one guild.
        await using var w = await World.CreateAsync();
        var here = w.Guild.AnnouncementChannel("here");

        var first = await w.Rest.FollowAnnouncementGuildChannelAsync(here.Id, w.Target.Id, cancellationToken: Ct);
        var second = await w.Rest.FollowAnnouncementGuildChannelAsync(here.Id, w.Target.Id, cancellationToken: Ct);

        Assert.NotEqual(first.WebhookId, second.WebhookId);
        Assert.Equal(2, (await w.Rest.GetChannelWebhooksAsync(w.Target.Id, cancellationToken: Ct)).Count);
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_UnknownOrHiddenChannel_AnswersUnknownChannelOrMissingAccess()
    {
        await using var w = await World.CreateAsync();
        var away = w.Discord.Seed.Guild("Away", withBot: false);
        var hiddenNews = away.AnnouncementChannel("hidden-news");
        var hiddenText = away.TextChannel("hidden-text");

        await UnknownChannel(() => w.Rest.FollowAnnouncementGuildChannelAsync(1, w.Target.Id, cancellationToken: Ct));
        await UnknownChannel(() => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, 1, cancellationToken: Ct));
        await NoAccess(() => w.Rest.FollowAnnouncementGuildChannelAsync(hiddenNews.Id, w.Target.Id, cancellationToken: Ct));
        await NoAccess(() => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, hiddenText.Id, cancellationToken: Ct));
        Assert.Empty(await w.Rest.GetGuildWebhooksAsync(w.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_WithoutManageWebhooksInTheTarget_AnswersMissingPermissions()
    {
        await using var w = await World.CreateAsync();
        w.Target.SetPermissionOverwrite(w.Guild.Id, deny: Permissions.ManageWebhooks);
        w.Guild.SetRolePermissions(w.Guild.Id, Permissions.ViewChannel | Permissions.ManageWebhooks);

        await Missing(() => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct));

        Assert.Empty(await Messages(w.Rest, w.Target.Id));
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_ManageWebhooksInTheTargetOnly_IsEnough()
    {
        await using var w = await World.CreateAsync();

        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        // The source guild grants the bot nothing but the view of its channels.
        await Missing(() => w.Rest.GetChannelWebhooksAsync(w.News.Id, cancellationToken: Ct));
        Assert.Equal(w.News.Id, followed.Id);
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_WrongChannelType_IsRefused()
    {
        await using var w = await World.CreateAsync();
        var text = w.Guild.TextChannel("text");
        var voice = w.Guild.VoiceChannel("voice");
        var news = w.Guild.AnnouncementChannel("news-here");
        var dm = w.Discord.Seed.DMChannel(w.Discord.Seed.User("alice"));

        await Refused(50024, () => w.Rest.FollowAnnouncementGuildChannelAsync(text.Id, w.Target.Id, cancellationToken: Ct));
        await Refused(50024, () => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, voice.Id, cancellationToken: Ct));
        await Refused(50024, () => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, news.Id, cancellationToken: Ct));
        await InDm(() => w.Rest.FollowAnnouncementGuildChannelAsync(dm.Id, w.Target.Id, cancellationToken: Ct));
        await InDm(() => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, dm.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity(Follow)]
    [InlineData("{}")]
    [InlineData("""{"webhook_channel_id":null}""")]
    [InlineData("""{"webhook_channel_id":"general"}""")]
    public async Task FollowAsync_InvalidBody_AnswersInvalidFormBody(string body)
    {
        await using var w = await World.CreateAsync();

        await Refused(50035, async () =>
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await w.Rest.SendRequestAsync(
                HttpMethod.Post,
                content,
                $"/channels/{w.News.Id}/followers",
                cancellationToken: Ct
            );
        });

        Assert.Empty(await w.Rest.GetGuildWebhooksAsync(w.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_InvalidBodyOnAHiddenChannel_AnswersMissingAccess()
    {
        // The followed channel of the route is judged before the body.
        await using var w = await World.CreateAsync();
        var hidden = w.Discord.Seed.Guild("Away", withBot: false).AnnouncementChannel("hidden-news");

        await NoAccess(async () =>
        {
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await w.Rest.SendRequestAsync(
                HttpMethod.Post,
                content,
                $"/channels/{hidden.Id}/followers",
                cancellationToken: Ct
            );
        });
    }

    [Fact]
    [Parity(Follow)]
    [Parity("http:401")]
    public async Task FollowAsync_AnonymousCaller_IsRefused()
    {
        await using var w = await World.CreateAsync();
        using var anonymous = w.Discord.CreateAnonymousRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            anonymous.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Empty(await w.Rest.GetGuildWebhooksAsync(w.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Follow)]
    public async Task FollowAsync_ChannelWithFifteenWebhooks_IsRefused()
    {
        await using var w = await World.CreateAsync();
        for (var i = 0; i < 15; i++)
        {
            await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);
        }

        await Refused(30007, () => w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Get)]
    public async Task GetWebhookAsync_FollowerWithoutManageWebhooks_AnswersMissingPermissions()
    {
        // The application does not own a follower webhook, so the exemption of the owner does not apply.
        await using var w = await World.CreateAsync();
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);
        w.Guild.SetRolePermissions(w.Guild.Id, Permissions.ViewChannel);

        await Missing(() => w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Modify)]
    [Parity(Delete)]
    public async Task ModifyAndDeleteWebhookAsync_Follower_ChangeItAsAnyWebhook()
    {
        await using var w = await World.CreateAsync();
        var other = w.Guild.TextChannel("other");
        var voice = w.Guild.VoiceChannel("voice");
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        var modified = await w.Rest.ModifyWebhookAsync(
            followed.WebhookId,
            o =>
            {
                o.Name = "renamed";
                o.ChannelId = other.Id;
            },
            cancellationToken: Ct
        );
        await Refused(50024, () => w.Rest.ModifyWebhookAsync(followed.WebhookId, o => o.ChannelId = voice.Id, cancellationToken: Ct));

        Assert.Equal(("renamed", (ulong?)other.Id, WebhookType.ChannelFollower), (modified.Name, modified.ChannelId, modified.Type));
        Assert.Equal(w.News.Id, modified.Channel!.Id);
        await w.Rest.DeleteWebhookAsync(followed.WebhookId, cancellationToken: Ct);
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10015, () => w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct));
    }

    [Fact]
    [Parity(GetByToken)]
    [Parity(Execute)]
    public async Task TokenRoutes_Follower_AreUnknownWebhook()
    {
        // Hypothesis: a follower webhook has no token.
        await using var w = await World.CreateAsync();
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);
        using var hook = new WebhookClient(followed.WebhookId, "token", new WebhookClientConfiguration { Client = w.Rest });

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10015, () => hook.GetAsync(cancellationToken: Ct));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10015, () => hook.ExecuteAsync(new() { Content = "hi" }, cancellationToken: Ct));
    }

    [Fact]
    [Parity(Get)]
    public async Task GetWebhookAsync_CreatorNoLongerInTheSourceGuild_HidesTheSource()
    {
        await using var w = await World.CreateAsync();
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        await w.Rest.LeaveGuildAsync(w.SourceGuild.Id, cancellationToken: Ct);
        var read = await w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct);

        Assert.Null(read.Guild);
        Assert.Null(read.Channel);
        Assert.Equal("Source", read.Name);
    }

    [Fact]
    [Parity(Get)]
    public async Task DeleteChannelAsync_FollowedChannel_KeepsTheWebhookWithoutItsSource()
    {
        // Hypothesis: nothing documents what becomes of the followers of a deleted channel.
        await using var w = await World.CreateAsync();
        var here = w.Guild.AnnouncementChannel("here");
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(here.Id, w.Target.Id, cancellationToken: Ct);

        await w.Rest.DeleteChannelAsync(here.Id, cancellationToken: Ct);
        var read = await w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct);

        Assert.Equal((WebhookType.ChannelFollower, (ulong?)w.Target.Id), (read.Type, read.ChannelId));
        Assert.Null(read.Guild);
        Assert.Null(read.Channel);
    }

    [Fact]
    [Parity(Get)]
    public async Task DeleteChannelAsync_TargetChannel_DeletesTheWebhook()
    {
        await using var w = await World.CreateAsync();
        var followed = await w.Rest.FollowAnnouncementGuildChannelAsync(w.News.Id, w.Target.Id, cancellationToken: Ct);

        await w.Rest.DeleteChannelAsync(w.Target.Id, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10015, () => w.Rest.GetWebhookAsync(followed.WebhookId, cancellationToken: Ct));
    }

    private static async Task<IReadOnlyList<RestMessage>> Messages(RestClient rest, ulong channelId) =>
        await rest.GetMessagesAsync(channelId).ToListAsync(Ct);

    private static Task UnknownChannel(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.NotFound, 10003, call);

    private static Task Refused(int code, Func<Task> call) => AssertRefusedAsync(HttpStatusCode.BadRequest, code, call);

    private static Task InDm(Func<Task> call) => AssertRefusedAsync(HttpStatusCode.Forbidden, 50003, call);

    /// <summary>
    /// A guild <c>Source</c> with an icon and an announcement channel the bot only views, and a guild <c>Test</c> where the bot is
    /// administrator by default and has <c>#general</c>.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private World(FakeDiscord discord)
        {
            Discord = discord;
            Rest = discord.CreateRestClient();
            SourceGuild = discord.Seed.Guild("Source", botPermissions: 0);
            SourceGuild.SetRolePermissions(SourceGuild.Id, Permissions.ViewChannel);
            News = SourceGuild.AnnouncementChannel("news");
            Guild = discord.Seed.Guild("Test", botPermissions: 0);
            Guild.SetRolePermissions(
                Guild.Id,
                Permissions.ViewChannel
                    | Permissions.Connect
                    | Permissions.ReadMessageHistory
                    | Permissions.ManageWebhooks
                    | Permissions.ManageChannels
            );
            Target = Guild.TextChannel("general");
        }

        public FakeDiscord Discord { get; }
        public RestClient Rest { get; }
        public SeededGuild SourceGuild { get; }
        public SeededTextChannel News { get; }
        public SeededGuild Guild { get; }
        public SeededTextChannel Target { get; }
        public string? SourceIcon { get; private set; }

        public static async Task<World> CreateAsync()
        {
            var world = new World(FakeDiscord.Create());

            // The seed gives a guild no icon: the bot sets it, with the permission it takes, which it then loses.
            var everyone = world.SourceGuild.Id;
            world.SourceGuild.SetRolePermissions(everyone, Permissions.ViewChannel | Permissions.ManageGuild);
            var guild = await world.Rest.ModifyGuildAsync(everyone, o => o.Icon = Png, cancellationToken: Ct);
            world.SourceGuild.SetRolePermissions(everyone, Permissions.ViewChannel);
            world.SourceIcon = guild.IconHash;
            return world;
        }

        public async ValueTask DisposeAsync()
        {
            Rest.Dispose();
            await Discord.DisposeAsync();
        }
    }
}
