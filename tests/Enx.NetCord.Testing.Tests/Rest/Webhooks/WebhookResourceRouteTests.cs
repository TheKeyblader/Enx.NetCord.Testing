using System.Net;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Guilds.GuildsTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>The webhook resource (M4-REST-02) through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class WebhookResourceRouteTests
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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateWebhookAsync_NameAndAvatar_ReturnsAnApplicationOwnedWebhookAndPublishes()
    {
        await using var discord = CreateWithClock(out _);
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var subscription = discord.State.SubscribeGateway();

        var webhook = await rest.CreateWebhookAsync(
            general.Id,
            new WebhookProperties("Captain Hook") { Avatar = Png },
            cancellationToken: Ct
        );

        Assert.Equal(("Captain Hook", guild.Id, general.Id), (webhook.Name, webhook.GuildId, webhook.ChannelId));
        Assert.Equal(discord.ApplicationId, webhook.ApplicationId);
        Assert.Equal(discord.ApplicationId, webhook.Creator!.Id);
        Assert.Equal(68, webhook.Token.Length);
        Assert.NotNull(webhook.AvatarHash);
        var updated = Assert.IsType<WebhooksUpdated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.WebhookCreate)));
        Assert.Equal((guild.Id, general.Id), (updated.GuildId, updated.ChannelId));
        var listed = Assert.IsType<IncomingWebhook>(Assert.Single(await rest.GetChannelWebhooksAsync(general.Id, cancellationToken: Ct)));
        Assert.Equal((webhook.Id, webhook.Token), (listed.Id, listed.Token));
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateWebhookAsync_SameClockAndSeed_GivesTheSameTokenAndEachWebhookItsOwn()
    {
        var tokens = new List<(string First, string Second)>();
        for (var run = 0; run < 2; run++)
        {
            await using var discord = CreateWithClock(out _);
            var general = discord.Seed.Guild("Test").TextChannel("general");
            using var rest = discord.CreateRestClient();

            var first = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("a"), cancellationToken: Ct);
            var second = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("b"), cancellationToken: Ct);
            tokens.Add((first.Token, second.Token));
        }

        Assert.Equal(tokens[0], tokens[1]);
        Assert.NotEqual(tokens[0].First, tokens[0].Second);
    }

    [Theory]
    [InlineData("", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("my Discord bot", "USERNAME_INVALID_CONTAINS")]
    [InlineData("CLYDE", "USERNAME_INVALID_CONTAINS")]
    [Parity(CreateRoute)]
    [Parity("50035")]
    // The codes of the forbidden words are a hypothesis.
    public async Task CreateWebhookAsync_InvalidName_Returns50035(string name, string expectedCode)
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateWebhookAsync(general.Id, new WebhookProperties(name), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
        Assert.Equal(expectedCode, Assert.Single(FieldErrors(exception, "name")).Code);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("50035")]
    public async Task CreateWebhookAsync_NameOfMoreThan80Characters_Returns50035()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateWebhookAsync(general.Id, new WebhookProperties(new string('a', 81)), cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 50035);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity("30007")]
    public async Task CreateWebhookAsync_SixteenthWebhookOfAChannel_Returns30007()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        using var rest = discord.CreateRestClient();
        for (var i = 0; i < 15; i++)
        {
            await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        }

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct)
        );
        var elsewhere = await rest.CreateWebhookAsync(other.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        AssertError(exception, HttpStatusCode.BadRequest, 30007);
        Assert.Equal(other.Id, elsewhere.ChannelId);
        Assert.Equal(15, (await rest.GetChannelWebhooksAsync(general.Id, cancellationToken: Ct)).Count);
        Assert.Equal(16, (await rest.GetGuildWebhooksAsync(guild.Id, cancellationToken: Ct)).Count);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(ChannelListRoute)]
    [Parity("10003")]
    [Parity("50001")]
    [Parity("50003")]
    [Parity("50024")]
    public async Task CreateWebhookAsync_ChannelThatTakesNone_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var category = guild.Category("category");
        var unreachable = discord.Seed.Guild("Elsewhere", withBot: false).TextChannel("general");
        var dm = discord.Seed.DMChannel(guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        async Task<RestException> Create(ulong channelId) =>
            await Assert.ThrowsAsync<RestException>(() =>
                rest.CreateWebhookAsync(channelId, new WebhookProperties("hook"), cancellationToken: Ct)
            );

        AssertError(await Create(424242), HttpStatusCode.NotFound, 10003);
        AssertError(await Create(unreachable.Id), HttpStatusCode.Forbidden, 50001);
        AssertError(await Create(category.Id), HttpStatusCode.BadRequest, 50024);
        AssertError(await Create(dm.Id), HttpStatusCode.Forbidden, 50003);
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetChannelWebhooksAsync(424242, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10003
        );
    }

    [Fact]
    [Parity(CreateRoute)]
    public async Task CreateWebhookAsync_VoiceForumAndAnnouncementChannels_AreAccepted()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", features: ["NEWS", "COMMUNITY"]);
        ulong[] channels =
        [
            guild.VoiceChannel("voice").Id,
            guild.StageChannel("stage").Id,
            guild.ForumChannel("forum").Id,
            guild.MediaChannel("media").Id,
            guild.AnnouncementChannel("news").Id,
        ];
        using var rest = discord.CreateRestClient();

        foreach (var channelId in channels)
        {
            var webhook = await rest.CreateWebhookAsync(channelId, new WebhookProperties("hook"), cancellationToken: Ct);
            Assert.Equal(channelId, webhook.ChannelId);
        }
    }

    [Fact]
    [Parity(GuildListRoute)]
    [Parity("10004")]
    public async Task GetGuildWebhooksAsync_UnknownGuild_Returns10004()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildWebhooksAsync(424242, cancellationToken: Ct));

        AssertError(exception, HttpStatusCode.NotFound, 10004);
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(ModifyRoute)]
    [Parity(DeleteRoute)]
    [Parity("10015")]
    public async Task WebhookRoutes_UnknownWebhookOrTheApplication_Return10015()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();

        foreach (var id in new ulong[] { 424242, discord.ApplicationId })
        {
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => rest.GetWebhookAsync(id, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10015
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => rest.ModifyWebhookAsync(id, o => o.Name = "x", cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10015
            );
            AssertError(
                await Assert.ThrowsAsync<RestException>(() => rest.DeleteWebhookAsync(id, cancellationToken: Ct)),
                HttpStatusCode.NotFound,
                10015
            );
        }
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity("http:401")]
    public async Task GetWebhookAsync_AnonymousCaller_IsRefused()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var anonymous = discord.CreateAnonymousRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() => anonymous.GetWebhookAsync(webhook.Id, cancellationToken: Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.Equal(webhook.Id, (await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).Id);
    }

    [Fact]
    [Parity(ModifyRoute)]
    public async Task ModifyWebhookAsync_NameAvatarAndChannel_MovesTheWebhookAndPublishesForBothChannels()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook") { Avatar = Png }, cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        var moved = await rest.ModifyWebhookAsync(
            webhook.Id,
            o =>
            {
                o.Name = "renamed";
                o.Avatar = ImageProperties.Empty;
                o.ChannelId = other.Id;
            },
            cancellationToken: Ct
        );

        Assert.Equal(("renamed", other.Id, webhook.Token), (moved.Name, moved.ChannelId, ((IncomingWebhook)moved).Token));
        Assert.Equal(
            [general.Id, other.Id],
            Drain(subscription)
                .WithoutAuditEntry(AuditLogAction.WebhookUpdate)
                .Select(change => Assert.IsType<WebhooksUpdated>(change).ChannelId)
        );
        Assert.Empty(await rest.GetChannelWebhooksAsync(general.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(ModifyRoute)]
    [Parity("10003")]
    [Parity("50024")]
    public async Task ModifyWebhookAsync_ChannelOfAnotherGuildOrACategory_IsRefusedAndChangesNothing()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var category = guild.Category("category");
        var foreign = discord.Seed.Guild("Other").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        async Task<RestException> Move(ulong channelId) =>
            await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyWebhookAsync(
                    webhook.Id,
                    o =>
                    {
                        o.Name = "renamed";
                        o.ChannelId = channelId;
                    },
                    cancellationToken: Ct
                )
            );

        AssertError(await Move(foreign.Id), HttpStatusCode.NotFound, 10003);
        AssertError(await Move(category.Id), HttpStatusCode.BadRequest, 50024);
        var kept = await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct);
        Assert.Equal(("hook", general.Id), (kept.Name, kept.ChannelId));
    }

    [Fact]
    [Parity(ModifyRoute)]
    public async Task ModifyWebhook_NullChannelId_KeepsTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        // NetCord omits a null channel_id: the body is written by hand.
        await rest.SendRequestAsync(
            HttpMethod.Patch,
            Json("""{"name":"renamed","channel_id":null}"""),
            $"/webhooks/{webhook.Id}",
            cancellationToken: Ct
        );

        var read = await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct);
        Assert.Equal(("renamed", general.Id), (read.Name, read.ChannelId));
    }

    [Fact]
    [Parity(ModifyRoute)]
    [Parity("30007")]
    public async Task ModifyWebhookAsync_MoveToAChannelThatHas15Webhooks_Returns30007AndKeepsTheChannel()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var full = guild.TextChannel("full");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        for (var i = 0; i < 15; i++)
        {
            await rest.CreateWebhookAsync(full.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        }

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.ModifyWebhookAsync(webhook.Id, o => o.ChannelId = full.Id, cancellationToken: Ct)
        );

        AssertError(exception, HttpStatusCode.BadRequest, 30007);
        Assert.Equal(general.Id, (await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).ChannelId);
    }

    [Fact]
    [Parity(GuildListRoute)]
    [Parity(GetRoute)]
    [Parity(ModifyRoute)]
    [Parity(DeleteRoute)]
    [Parity("50001")]
    public async Task BotRoutes_AfterTheBotLeftTheGuild_Return50001AndKeepTheWebhook()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        Func<Task>[] calls =
        [
            () => rest.GetGuildWebhooksAsync(guild.Id, cancellationToken: Ct),
            () => rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct),
            () => rest.ModifyWebhookAsync(webhook.Id, o => o.Name = "x", cancellationToken: Ct),
            () => rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct),
        ];

        foreach (var call in calls)
        {
            AssertError(await Assert.ThrowsAsync<RestException>(call), HttpStatusCode.Forbidden, 50001);
        }

        Assert.Equal("hook", (await rest.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity("POST /webhooks/{webhook_id}/{webhook_token}")]
    [Parity(GetByTokenRoute)]
    [Parity(ModifyByTokenRoute)]
    [Parity(DeleteByTokenRoute)]
    [Parity("GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    [Parity("DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}")]
    public async Task TokenRoutes_AnonymousCallerAfterTheBotLeft_StillWork()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var rest = discord.CreateRestClient();
        using var anonymous = discord.CreateAnonymousRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await rest.LeaveGuildAsync(guild.Id, cancellationToken: Ct);

        var sent = await anonymous.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "still here" },
            wait: true,
            cancellationToken: Ct
        );
        var read = await anonymous.GetWebhookMessageAsync(webhook.Id, webhook.Token, sent!.Id, cancellationToken: Ct);
        var edited = await anonymous.ModifyWebhookMessageAsync(
            webhook.Id,
            webhook.Token,
            sent.Id,
            o => o.Content = "edited",
            cancellationToken: Ct
        );
        await anonymous.DeleteWebhookMessageAsync(webhook.Id, webhook.Token, sent.Id, cancellationToken: Ct);
        await anonymous.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);
        await anonymous.ModifyWebhookWithTokenAsync(webhook.Id, webhook.Token, o => o.Name = "renamed", cancellationToken: Ct);
        await anonymous.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);

        Assert.Equal(("still here", "edited"), (read.Content, edited.Content));
    }

    [Fact]
    [Parity(DeleteRoute)]
    public async Task DeleteWebhookAsync_Webhook_IsGoneAndPublishes()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();

        await rest.DeleteWebhookAsync(webhook.Id, cancellationToken: Ct);

        Assert.IsType<WebhooksUpdated>(Assert.Single(Drain(subscription).WithoutAuditEntry(AuditLogAction.WebhookDelete)));
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10015
        );
    }

    [Fact]
    [Parity(GetByTokenRoute)]
    [Parity(ModifyByTokenRoute)]
    [Parity(DeleteByTokenRoute)]
    public async Task WebhookTokenRoutes_AnonymousCaller_ReadChangeAndDeleteWithoutTheUser()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var other = guild.TextChannel("other");
        using var rest = discord.CreateRestClient();
        using var anonymous = discord.CreateAnonymousRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        var read = await anonymous.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);
        var changed = await anonymous.ModifyWebhookWithTokenAsync(
            webhook.Id,
            webhook.Token,
            o =>
            {
                o.Name = "renamed";
                o.ChannelId = other.Id;
            },
            cancellationToken: Ct
        );
        await anonymous.DeleteWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);

        Assert.Null(read.Creator);
        Assert.Null(changed.Creator);
        // channel_id is not accepted through the token: ignored.
        Assert.Equal(("renamed", general.Id), (changed.Name, changed.ChannelId));
        AssertError(
            await Assert.ThrowsAsync<RestException>(() =>
                anonymous.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct)
            ),
            HttpStatusCode.NotFound,
            10015
        );
    }

    [Fact]
    [Parity(GetByTokenRoute)]
    [Parity(ModifyByTokenRoute)]
    [Parity(DeleteByTokenRoute)]
    [Parity("50027")]
    public async Task WebhookTokenRoutes_WrongToken_Return50027()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetWebhookWithTokenAsync(webhook.Id, "wrong", cancellationToken: Ct)),
            HttpStatusCode.Unauthorized,
            50027
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() =>
                rest.ModifyWebhookWithTokenAsync(webhook.Id, "wrong", o => o.Name = "x", cancellationToken: Ct)
            ),
            HttpStatusCode.Unauthorized,
            50027
        );
        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.DeleteWebhookWithTokenAsync(webhook.Id, "wrong", cancellationToken: Ct)),
            HttpStatusCode.Unauthorized,
            50027
        );
        Assert.Equal("hook", (await rest.GetWebhookAsync(webhook.Id, cancellationToken: Ct)).Name);
    }

    [Fact]
    [Parity(CreateRoute)]
    [Parity(GetByTokenRoute)]
    public async Task RecordedRequests_WebhookToken_IsMaskedInPathsAndResponses()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();

        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        await rest.GetChannelWebhooksAsync(general.Id, cancellationToken: Ct);
        await rest.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct);

        Assert.All(discord.Recorded.Requests, request =>
        {
            Assert.DoesNotContain(webhook.Token, request.Path);
            Assert.DoesNotContain(webhook.Token, request.ResponseBody!.Value.GetRawText());
        });
        Assert.Equal("[redacted]", discord.Recorded.Requests[0].ResponseBody!.Value.GetProperty("token").GetString());
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}")]
    public async Task DeleteChannelAsync_ChannelWithAWebhook_RemovesTheWebhook()
    {
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        await rest.DeleteChannelAsync(general.Id, cancellationToken: Ct);

        AssertError(
            await Assert.ThrowsAsync<RestException>(() => rest.GetWebhookWithTokenAsync(webhook.Id, webhook.Token, cancellationToken: Ct)),
            HttpStatusCode.NotFound,
            10015
        );
    }
}
