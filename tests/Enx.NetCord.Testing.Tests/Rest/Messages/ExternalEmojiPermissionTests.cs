using System.Collections.Concurrent;
using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Messages.MessagesTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Messages;

/// <summary>
/// The emoji of another guild written in a message by a bot without <c>USE_EXTERNAL_EMOJIS</c> (amendment 19B of ADR 0019): it becomes
/// <c>:name:</c> and the message is written all the same. Through the real NetCord <see cref="RestClient"/> and <see cref="WebhookClient"/>.
/// That nothing is refused, which texts are read and that a stored text is not judged again are hypotheses (HE1 to HE6, UR-230).
/// </summary>
public sealed class ExternalEmojiPermissionTests
{
    private const string SendRoute = "POST /channels/{channel_id}/messages";
    private const string EditRoute = "PATCH /channels/{channel_id}/messages/{message_id}";
    private const string PostRoute = "POST /channels/{channel_id}/threads";
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string EditWebhookRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private const Permissions Writer =
        Permissions.ViewChannel | Permissions.SendMessages | Permissions.ReadMessageHistory | Permissions.ManageWebhooks;

    /// <summary>An emoji of each origin, and the text that writes them all.</summary>
    private sealed record Emojis(ulong Party, ulong Dance, ulong Wave, ulong App)
    {
        private const ulong Unknown = 123456789012345678;

        public static Emojis Seed(FakeDiscord discord, SeededGuild guild)
        {
            var other = discord.Seed.Guild("Emojis");
            return new(
                other.Emoji("party"),
                other.Emoji("dance", options: new() { Animated = true }),
                guild.Emoji("wave"),
                discord.Seed.ApplicationEmoji("app")
            );
        }

        public string Sent => $"<:party:{Party}> <a:dance:{Dance}> <:wave:{Wave}> <:app:{App}> <:ghost:{Unknown}>";

        public string Reduced => $":party: :dance: <:wave:{Wave}> <:app:{App}> <:ghost:{Unknown}>";
    }

    [Theory]
    [Parity(SendRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_EmojisOfEveryOrigin_OnlyTheExternalOnesFollowThePermission(bool allowed)
    {
        await using var f = Plain(Writer | (allowed ? Permissions.UseExternalEmojis : 0));
        var emojis = Emojis.Seed(f.Discord, f.Guild);

        var sent = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);
        var read = await f.Rest.GetMessageAsync(f.General.Id, sent.Id, cancellationToken: Ct);

        var expected = allowed ? emojis.Sent : emojis.Reduced;
        Assert.Equal((expected, expected), (sent.Content, read.Content));
    }

    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessage_PermissionDeniedByAnOverwrite_ReducesAndKeepsTheNameAsWritten()
    {
        await using var f = Plain(Writer | Permissions.UseExternalEmojis);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseExternalEmojis);

        // Code blocks are not spared.
        var sent = await f.Rest.SendMessageAsync(
            f.General.Id,
            new() { Content = $"`<:other_name:{emojis.Party}>` <:ab:{emojis.Party}>" },
            cancellationToken: Ct
        );

        Assert.Equal("`:other_name:` :ab:", sent.Content);
    }

    [Theory]
    [Parity(EditRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyMessage_Content_IsJudgedOnThePermissionOfTheMoment(bool allowedAtTheEdit)
    {
        await using var f = Plain(Writer | (allowedAtTheEdit ? 0 : Permissions.UseExternalEmojis));
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var sent = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = "plain" }, cancellationToken: Ct);
        f.Grant(Writer | (allowedAtTheEdit ? Permissions.UseExternalEmojis : 0));

        var edited = await f.Rest.ModifyMessageAsync(f.General.Id, sent.Id, o => o.Content = emojis.Sent, cancellationToken: Ct);

        Assert.Equal(allowedAtTheEdit ? emojis.Sent : emojis.Reduced, edited.Content);
    }

    [Fact]
    [Parity(SendRoute)]
    [Parity(EditRoute)]
    public async Task StoredText_PermissionChangedSince_IsNotJudgedAgain()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var reduced = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);
        f.Grant(Writer | Permissions.UseExternalEmojis);
        var kept = await f.Rest.SendMessageAsync(f.General.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);
        f.Grant(Writer);

        // Neither edit sends the content.
        var first = await f.Rest.ModifyMessageAsync(
            f.General.Id,
            reduced.Id,
            o => o.Flags = MessageFlags.SuppressEmbeds,
            cancellationToken: Ct
        );
        var second = await f.Rest.ModifyMessageAsync(
            f.General.Id,
            kept.Id,
            o => o.Flags = MessageFlags.SuppressEmbeds,
            cancellationToken: Ct
        );

        Assert.Equal((emojis.Reduced, emojis.Sent), (first.Content, second.Content));
    }

    [Fact]
    [Parity(SendRoute)]
    [Parity(EditRoute)]
    public async Task ComponentsV2_TextDisplaysAtAnyDepth_AreReducedWhenTheyAreSent()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        IMessageComponentProperties[] Components() =>
            [new TextDisplayProperties(emojis.Sent), new ComponentContainerProperties([new TextDisplayProperties(emojis.Sent)])];
        static string[] Texts(RestMessage message) =>
            [
                Assert.IsType<TextDisplay>(message.Components[0]).Content,
                Assert.IsType<TextDisplay>(Assert.Single(Assert.IsType<ComponentContainer>(message.Components[1]).Components)).Content,
            ];

        var sent = await f.Rest.SendMessageAsync(
            f.General.Id,
            new() { Flags = MessageFlags.IsComponentsV2, Components = Components() },
            cancellationToken: Ct
        );
        f.Grant(Writer | Permissions.UseExternalEmojis);
        var kept = await f.Rest.ModifyMessageAsync(f.General.Id, sent.Id, o => o.Components = Components(), cancellationToken: Ct);
        f.Grant(Writer);
        // The empty content of a Components V2 message rereads its mentions, but sends none of its texts.
        var untouched = await f.Rest.ModifyMessageAsync(f.General.Id, sent.Id, o => o.Content = string.Empty, cancellationToken: Ct);
        var edited = await f.Rest.ModifyMessageAsync(f.General.Id, sent.Id, o => o.Components = Components(), cancellationToken: Ct);

        Assert.Equal([emojis.Reduced, emojis.Reduced], Texts(sent));
        Assert.Equal([emojis.Sent, emojis.Sent], Texts(kept));
        Assert.Equal([emojis.Sent, emojis.Sent], Texts(untouched));
        Assert.Equal([emojis.Reduced, emojis.Reduced], Texts(edited));
    }

    // NetCord never repeats a key: a raw body may, and each value is reduced.
    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessage_TextDisplayRepeatingContent_ReducesEveryValue()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var body =
            $$"""{"flags":32768,"components":[{"type":10,"content":"a <:party:{{emojis.Party}}>","content":"b <:party:{{emojis.Party}}>"}]}""";

        using var sent = await SendRawAsync(f.Rest, HttpMethod.Post, $"/channels/{f.General.Id}/messages", body);

        var component = sent.RootElement.GetProperty("components")[0];
        var contents = component.EnumerateObject().Where(p => p.NameEquals("content")).Select(p => p.Value.GetString()).ToArray();
        Assert.Equal("b :party:", contents[^1]);
        Assert.DoesNotContain(contents, content => content!.Contains('<'));
    }

    // The thread has no overwrite: the permission of its parent channel decides.
    [Fact]
    [Parity(SendRoute)]
    [Parity(ExecuteRoute)]
    public async Task Thread_PermissionDeniedOnTheParent_ReducesWhatTheBotAndItsWebhookSend()
    {
        await using var f = Plain(Writer | Permissions.SendMessagesInThreads | Permissions.UseExternalEmojis);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var thread = f.General.Thread("talk", f.Guild.Member("alice"));
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        using var hook = new WebhookClient(webhook.Id, webhook.Token!, new WebhookClientConfiguration { Client = f.Rest });
        f.General.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseExternalEmojis);

        var byBot = await f.Rest.SendMessageAsync(thread.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);
        var byHook = await hook.ExecuteAsync(new() { Content = emojis.Sent }, wait: true, threadId: thread.Id, cancellationToken: Ct);

        Assert.Equal((emojis.Reduced, emojis.Reduced), (byBot.Content, byHook!.Content));
        Assert.Equal(thread.Id, byHook.ChannelId);
    }

    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessage_AdministratorBotAndSeed_KeepEveryEmoji()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var emojis = Emojis.Seed(discord, guild);
        var seeded = general.Message(emojis.Sent, guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var sent = await rest.SendMessageAsync(general.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);

        Assert.Equal(emojis.Sent, sent.Content);
        Assert.Equal(emojis.Sent, (await rest.GetMessageAsync(general.Id, seeded, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessage_TheSeedOfARestrictedBot_KeepsEveryEmoji()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);

        var seeded = f.General.Message(emojis.Sent, f.Discord.ApplicationId);

        Assert.Equal(emojis.Sent, (await f.Rest.GetMessageAsync(f.General.Id, seeded, cancellationToken: Ct)).Content);
    }

    // A private channel has no permission: a channel route keeps the emoji of any guild.
    [Fact]
    [Parity(SendRoute)]
    public async Task SendMessage_DirectMessageOfTheBot_KeepsEveryEmoji()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var direct = f.Discord.Seed.DMChannel(f.Guild.Member("alice"));

        var sent = await f.Rest.SendMessageAsync(direct.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);

        Assert.Equal(emojis.Sent, sent.Content);
    }

    [Fact]
    [Parity(SendRoute)]
    [Parity("MESSAGE_CREATE")]
    public async Task SendMessage_Reduced_MessageCreateCarriesTheReducedText()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        using var client = f.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        var received = new ConcurrentQueue<string>();
        client.MessageCreate += message =>
        {
            received.Enqueue(message.Content);
            return default;
        };
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        await f.Rest.SendMessageAsync(f.General.Id, new() { Content = emojis.Sent }, cancellationToken: Ct);
        await f.Discord.Gateway.FlushAsync(Ct);

        Assert.Equal([emojis.Reduced], received);
    }

    [Fact]
    [Parity(PostRoute)]
    public async Task CreateForumPost_PermissionDeniedOnTheForum_ReducesTheFirstMessage()
    {
        await using var f = Plain(Writer | Permissions.UseExternalEmojis);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var forum = f.Guild.ForumChannel("support");
        forum.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.UseExternalEmojis);

        var post = await f.Rest.CreateForumGuildThreadAsync(
            forum.Id,
            new ForumGuildThreadProperties("post", new ForumGuildThreadMessageProperties { Content = emojis.Sent }),
            cancellationToken: Ct
        );

        Assert.Equal(emojis.Reduced, post.Message.Content);
        Assert.Equal(emojis.Reduced, (await f.Rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct)).Content);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [Parity(EditWebhookRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Webhook_CreatedByTheBot_FollowsThePermissionOfTheBot(bool allowed)
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var webhook = await f.Rest.CreateWebhookAsync(f.General.Id, new WebhookProperties("hook"), cancellationToken: Ct);
        using var hook = new WebhookClient(webhook.Id, webhook.Token!, new WebhookClientConfiguration { Client = f.Rest });
        f.Grant(Writer | (allowed ? Permissions.UseExternalEmojis : 0));

        var sent = await hook.ExecuteAsync(new() { Content = emojis.Sent }, wait: true, cancellationToken: Ct);
        var edited = await hook.ModifyMessageAsync(sent!.Id, o => o.Content = emojis.Sent + " again", cancellationToken: Ct);

        var expected = allowed ? emojis.Sent : emojis.Reduced;
        Assert.Equal((expected, expected + " again"), (sent.Content, edited.Content));
    }

    // The seed creates no webhook of a user yet, so the state creates it.
    [Fact]
    [Parity(ExecuteRoute)]
    public async Task Webhook_CreatedByAUser_KeepsEveryEmoji()
    {
        await using var f = Plain(Writer);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        var created = f
            .Discord.State.CreateWebhook(
                StateCaller.Fixture,
                new CreateWebhookInput(f.General.Id, f.Guild.Member("alice"), "theirs", AvatarHash: null)
            )
            .Value!.Webhook;
        using var hook = new WebhookClient(created.Id, created.Token, new WebhookClientConfiguration { Client = f.Rest });

        var sent = await hook.ExecuteAsync(new() { Content = emojis.Sent }, wait: true, cancellationToken: Ct);

        Assert.Equal(emojis.Sent, sent!.Content);
    }

    // PAR-PERM-06B: what an interaction writes is not judged yet, even without the bit in its app_permissions.
    [Fact]
    [Parity("callback:4")]
    public async Task InteractionResponse_WithoutThePermission_IsNotJudgedYet()
    {
        await using var f = Plain(Writer | Permissions.UseApplicationCommands);
        var emojis = Emojis.Seed(f.Discord, f.Guild);
        RestMessage? response = null;

        await f
            .Discord.Interactions.SlashCommand("ping", f.Guild.Member("alice"), f.General.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    await interaction.SendResponseAsync(InteractionCallback.Message(emojis.Sent), cancellationToken: Ct);
                    response = await interaction.GetResponseAsync(cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(emojis.Sent, response!.Content);
    }
}
