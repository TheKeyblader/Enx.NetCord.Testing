using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Webhooks.WebhooksTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Webhooks;

/// <summary>
/// What an incoming webhook the bot created may not write (PAR-PERM-02, ADR 0019, § 2), through the real NetCord
/// <see cref="WebhookClient"/>: without <c>MENTION_EVERYONE</c> for that bot in the channel, <c>@everyone</c>, <c>@here</c> and the roles
/// that are not mentionable mention nobody; without <c>SEND_TTS_MESSAGES</c>, <c>tts</c> is false. The message is written all the same
/// (<c>message.mdx</c>, "Allowed Mentions Object"; <c>change-log.mdx</c>, 2022-06-29). Hypotheses, to confirm (UR-210, step 2): that
/// nothing is refused, that a bot gone from the guild has no permission, that the implicit permissions play no part, that an edit is filtered
/// too, by the permissions of the moment (HM2), and that a timeout of the bot takes both permissions away.
/// </summary>
public sealed class WebhookWritePermissionTests
{
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private const Permissions Filtered = Permissions.MentionEveryone | Permissions.SendTtsMessages;
    private const Permissions Base = Permissions.ViewChannel | Permissions.SendMessages | Permissions.ManageWebhooks;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteWebhookAsync_MentionsAndTts_FollowTheBotThatCreatedTheWebhook(bool allowed)
    {
        await using var w = await World.CreateAsync(allowed ? Filtered : 0);

        var sent = await w.SendAsync();
        var read = await w.ReadAsync(sent.Id);

        Assert.All([sent, read], message =>
        {
            w.AssertMentions(message, allowed);
            Assert.Equal(allowed, message.IsTts);
        });
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(Permissions.MentionEveryone)]
    [InlineData(Permissions.SendTtsMessages)]
    public async Task ExecuteWebhookAsync_EachPermission_IsJudgedOnItsOwn(Permissions held)
    {
        await using var w = await World.CreateAsync(held);

        var sent = await w.SendAsync();

        w.AssertMentions(sent, held == Permissions.MentionEveryone);
        Assert.Equal(held == Permissions.SendTtsMessages, sent.IsTts);
    }

    // The value of the channel: a role of the bot, then each kind of overwrite, the last one applied winning.
    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData("role", true)]
    [InlineData("everyone-overwrite", true)]
    [InlineData("role-overwrite", true)]
    [InlineData("member-overwrite", true)]
    [InlineData("role-denied-by-overwrite", false)]
    [InlineData("other-channel-overwrite", false)]
    public async Task ExecuteWebhookAsync_PermissionsOfTheChannel_CountRolesAndOverwrites(string source, bool allowed)
    {
        await using var w = await World.CreateAsync(0);
        var herald = w.Fixture.Guild.Role("Herald", options: new() { Permissions = Filtered });
        var channel = w.Fixture.General;
        switch (source)
        {
            case "role":
                w.Fixture.Guild.SetMemberRoles(w.Fixture.Discord.ApplicationId, [herald]);
                break;
            case "everyone-overwrite":
                channel.SetPermissionOverwrite(w.Fixture.Guild.Id, allow: Filtered);
                break;
            case "role-overwrite":
                w.Fixture.Guild.SetMemberRoles(w.Fixture.Discord.ApplicationId, [w.Locked]);
                channel.SetPermissionOverwrite(w.Locked, allow: Filtered);
                break;
            case "member-overwrite":
                channel.SetPermissionOverwrite(w.Fixture.Discord.ApplicationId, allow: Filtered);
                break;
            case "role-denied-by-overwrite":
                w.Fixture.Guild.SetMemberRoles(w.Fixture.Discord.ApplicationId, [herald]);
                channel.SetPermissionOverwrite(herald, deny: Filtered);
                break;
            default:
                w.Fixture.Guild.TextChannel("elsewhere").SetPermissionOverwrite(w.Fixture.Discord.ApplicationId, allow: Filtered);
                break;
        }

        var sent = await w.SendAsync();

        w.AssertMentions(sent, allowed);
        Assert.Equal(allowed, sent.IsTts);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteWebhookAsync_HereAlone_FollowsMentionEveryone(bool allowed)
    {
        await using var w = await World.CreateAsync(allowed ? Permissions.MentionEveryone : 0);

        var sent = await w.SendAsync("@here");

        Assert.Equal("@here", sent.Content);
        Assert.Equal(allowed, sent.MentionEveryone);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteWebhookAsync_PermissionChangedBetweenTwoCalls_IsReadAtEachOne(bool allowedFirst)
    {
        await using var w = await World.CreateAsync(allowedFirst ? Filtered : 0);
        var first = await w.SendAsync();
        w.Grant(allowedFirst ? 0 : Filtered);

        var second = await w.SendAsync();

        w.AssertMentions(first, allowedFirst);
        w.AssertMentions(second, !allowedFirst);
        Assert.Equal((allowedFirst, !allowedFirst), (first.IsTts, second.IsTts));
    }

    // The permissions are those of the moment of the edit, not of the send; an edit never changes tts.
    [Theory]
    [Parity(EditRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyMessageAsync_Mentions_FollowThePermissionsAtTheTimeOfTheEdit(bool allowed)
    {
        await using var w = await World.CreateAsync(allowed ? 0 : Filtered);
        var sent = await w.SendAsync();
        w.Grant(allowed ? Filtered : 0);

        var edited = await w.Hook.ModifyMessageAsync(sent.Id, w.Rewrite, cancellationToken: Ct);
        var read = await w.ReadAsync(sent.Id);

        Assert.All([edited, read], message =>
        {
            w.AssertMentions(message, allowed);
            Assert.Equal(!allowed, message.IsTts);
        });
    }

    // Once the webhook has moved, an execution is judged in its new channel and an edit in the channel of the message.
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(EditRoute)]
    public async Task MovedWebhook_IsJudgedInTheChannelOfTheMessage()
    {
        await using var w = await World.CreateAsync(0);
        w.Fixture.General.SetPermissionOverwrite(w.Fixture.Discord.ApplicationId, allow: Filtered);
        var old = await w.SendAsync();
        var other = w.Fixture.Guild.TextChannel("other");
        await w.Fixture.Rest.ModifyWebhookAsync(w.Webhook.Id, options => options.ChannelId = other.Id, cancellationToken: Ct);

        var moved = await w.SendAsync();
        var edited = await w.Hook.ModifyMessageAsync(old.Id, w.Rewrite, cancellationToken: Ct);

        w.AssertMentions(moved, everyone: false);
        Assert.False(moved.IsTts);
        w.AssertMentions(edited, everyone: true);
    }

    // HM3: the computed value, without the implicit permissions. The webhook writes even if its creator may no longer send.
    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteWebhookAsync_BotWithoutSendMessages_KeepsWhatItsPermissionsGrant()
    {
        await using var w = await World.CreateAsync(0);
        w.Fixture.Grant(Permissions.ViewChannel | Filtered);

        var sent = await w.SendAsync();

        w.AssertMentions(sent, everyone: true);
        Assert.True(sent.IsTts);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(EditRoute)]
    public async Task TokenRoutes_BotGoneFromTheGuild_HaveNoPermissionAndStillWrite()
    {
        await using var w = await World.CreateAsync(Filtered);
        var before = await w.SendAsync();
        w.Fixture.Guild.RemoveMember(w.Fixture.Discord.ApplicationId);

        var sent = await w.SendAsync();
        var edited = await w.Hook.ModifyMessageAsync(before.Id, w.Rewrite, cancellationToken: Ct);

        w.AssertMentions(sent, everyone: false);
        Assert.False(sent.IsTts);
        w.AssertMentions(edited, everyone: false);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteWebhookAsync_BotInTimeout_LosesTheMentionsAndTheTts()
    {
        await using var w = await World.CreateAsync(Filtered);
        w.Fixture.Guild.SetMemberTimeout(w.Fixture.Discord.ApplicationId, TimeSpan.FromMinutes(5));

        var sent = await w.SendAsync();

        w.AssertMentions(sent, everyone: false);
        Assert.False(sent.IsTts);
    }

    // Only a webhook of a bot is limited. The seed creates no webhook of a user yet, so the state creates it.
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity(EditRoute)]
    public async Task TokenRoutes_WebhookCreatedByAUser_AreNotFiltered()
    {
        await using var w = await World.CreateAsync(0);
        var created = w
            .Fixture.Discord.State.CreateWebhook(
                StateCaller.Fixture,
                new CreateWebhookInput(w.Fixture.General.Id, w.Alice, "theirs", AvatarHash: null)
            )
            .Value!.Webhook;
        using var hook = new WebhookClient(created.Id, created.Token!, new WebhookClientConfiguration { Client = w.Fixture.Rest });

        var sent = await hook.ExecuteAsync(w.Loud(), wait: true, cancellationToken: Ct);
        var edited = await hook.ModifyMessageAsync(sent!.Id, w.Rewrite, cancellationToken: Ct);

        w.AssertMentions(sent, everyone: true);
        Assert.True(sent.IsTts);
        w.AssertMentions(edited, everyone: true);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteWebhookAsync_AdministratorBotOfASeededGuild_WritesEverything()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var locked = guild.Role("Locked");
        using var rest = discord.CreateRestClient();
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        using var hook = ClientOf(webhook, rest);

        var sent = await hook.ExecuteAsync(
            new()
            {
                Content = $"@everyone <@&{locked}>",
                Tts = true,
                AllowedMentions = AllowedMentionsProperties.All,
            },
            wait: true,
            cancellationToken: Ct
        );

        Assert.True(sent!.MentionEveryone);
        Assert.True(sent.IsTts);
        Assert.Equal([locked], sent.MentionedRoleIds);
    }

    /// <summary>
    /// A webhook of a bot that has what <c>@everyone</c> grants, none of the two permissions judged here unless the test gives them; a
    /// user, and a role that is mentionable next to one that is not.
    /// </summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly ulong _open;

        private World(Fixture fixture, IncomingWebhook webhook)
        {
            Fixture = fixture;
            Webhook = webhook;
            Hook = ClientOf(webhook, fixture.Rest);
            Alice = fixture.Guild.Member("alice");
            Locked = fixture.Guild.Role("Locked");
            _open = fixture.Guild.Role("Open", options: new() { Mentionable = true });
        }

        public Fixture Fixture { get; }

        public IncomingWebhook Webhook { get; }

        public WebhookClient Hook { get; }

        public ulong Alice { get; }

        public ulong Locked { get; }

        private string Content => $"@everyone @here <@{Alice}> <@&{Locked}> <@&{_open}>";

        public static async Task<World> CreateAsync(Permissions held)
        {
            var fixture = Plain(Base);
            var webhook = await fixture.Rest.CreateWebhookAsync(fixture.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
            var world = new World(fixture, webhook);
            world.Grant(held);
            return world;
        }

        /// <summary>Replaces which of the two judged permissions the bot has in the guild.</summary>
        public void Grant(Permissions held) => Fixture.Grant(Base | held);

        public WebhookMessageProperties Loud(string? content = null) =>
            new()
            {
                Content = content ?? Content,
                Tts = true,
                AllowedMentions = AllowedMentionsProperties.All,
            };

        public void Rewrite(MessageOptions options)
        {
            options.Content = Content;
            options.AllowedMentions = AllowedMentionsProperties.All;
        }

        public async Task<RestMessage> SendAsync(string? content = null) =>
            (await Hook.ExecuteAsync(Loud(content), wait: true, cancellationToken: Ct))!;

        public Task<RestMessage> ReadAsync(ulong messageId) => Hook.GetMessageAsync(messageId, cancellationToken: Ct);

        /// <summary>The content and the users never change; <c>@everyone</c> and the role that is not mentionable depend on the permission.</summary>
        public void AssertMentions(RestMessage message, bool everyone)
        {
            Assert.Equal(Content, message.Content);
            Assert.Equal([Alice], message.MentionedUsers.Select(user => user.Id));
            Assert.Equal(everyone, message.MentionEveryone);
            Assert.Equal(everyone ? [Locked, _open] : [_open], message.MentionedRoleIds);
        }

        public async ValueTask DisposeAsync()
        {
            Hook.Dispose();
            await Fixture.DisposeAsync();
        }
    }
}
