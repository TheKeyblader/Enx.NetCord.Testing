using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Tests.Facade;

/// <summary>
/// <c>discord.Messages.In</c> (M5-ERGO-01A, amendment 12E of ADR 0012): what a user sees in a channel, and what the bot wrote there, after
/// requests made through the real NetCord <see cref="RestClient"/>.
/// </summary>
public sealed class ChannelMessagesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_MessagesOfTheBot_HaveWhatWasSentAndAreInAllAndSent()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var command = general.Message("!report", guild.Member("alice"));

        var text = await rest.SendMessageAsync(general.Id, "hello", cancellationToken: Ct);
        var report = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Embeds = [new EmbedProperties { Title = "Report" }],
                Attachments = [new AttachmentProperties("report.csv", new MemoryStream("a;b"u8.ToArray()))],
                MessageReference = MessageReferenceProperties.Reply(command),
            },
            cancellationToken: Ct
        );

        var messages = discord.Messages.In(general.Id);

        Assert.Equal(general.Id, messages.ChannelId);
        Assert.Equal([command, text.Id, report.Id], messages.All.Select(m => m.Id));
        Assert.Equal([text.Id, report.Id], messages.Sent.Select(m => m.Id));
        Assert.All(messages.Sent, sent => Assert.Contains(messages.All, m => ReferenceEquals(m, sent)));
        Assert.Equal("hello", messages.Sent[0].Content);
        var sentReport = messages.Sent[1];
        Assert.Equal("Report", Assert.Single(sentReport.Embeds).Title);
        Assert.Equal("report.csv", Assert.Single(sentReport.Attachments).FileName);
        Assert.Equal(MessageType.Reply, sentReport.Type);
        Assert.Equal("!report", sentReport.ReferencedMessage!.Content);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_EditedAndDeletedMessages_ShowsTheCurrentContentAndForgetsTheDeleted()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var ids = new List<ulong>();
        foreach (var content in new[] { "kept", "deleted", "bulk 1", "bulk 2" })
        {
            ids.Add((await rest.SendMessageAsync(general.Id, content, cancellationToken: Ct)).Id);
        }

        var before = discord.Messages.In(general.Id);
        await rest.ModifyMessageAsync(general.Id, ids[0], o => o.Content = "edited", cancellationToken: Ct);
        await rest.DeleteMessageAsync(general.Id, ids[1], cancellationToken: Ct);
        await rest.DeleteMessagesAsync(general.Id, [ids[2], ids[3]], cancellationToken: Ct);

        var after = discord.Messages.In(general.Id);

        var only = Assert.Single(after.All);
        Assert.Equal((ids[0], "edited"), (only.Id, only.Content));
        Assert.NotNull(only.EditedAt);
        Assert.Equal(["kept", "deleted", "bulk 1", "bulk 2"], before.All.Select(m => m.Content));
        Assert.Null(before.All[0].EditedAt);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_MessagesOfOthersAndSystemMessages_AreInAllOnly()
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var question = general.Message("question", guild.Member("alice"));
        await rest.PinMessageAsync(general.Id, question, cancellationToken: Ct);

        var messages = discord.Messages.In(general.Id);

        Assert.Equal(2, messages.All.Count);
        Assert.Equal(MessageType.MessagePinned, messages.All[1].Type);
        Assert.Equal(discord.ApplicationId, messages.All[1].Author.Id);
        Assert.Empty(messages.Sent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Parity("harness:channel-messages")]
    public async Task In_MessageOfAWebhookOfTheBot_IsSent(bool wait)
    {
        await using var discord = FakeDiscord.Create();
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var webhook = await rest.CreateWebhookAsync(general.Id, new WebhookProperties("hook"), cancellationToken: Ct);

        await rest.ExecuteWebhookAsync(
            webhook.Id,
            webhook.Token,
            new WebhookMessageProperties { Content = "from the webhook" },
            wait,
            cancellationToken: Ct
        );

        var sent = Assert.Single(discord.Messages.In(general.Id).Sent);
        Assert.Equal(("from the webhook", webhook.Id), (sent.Content, sent.Author.Id));
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_ResponseAndFollowupsOfAnInteraction_AreSentButNeverTheEphemeralOnes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");

        await discord
            .Interactions.SlashCommand("ping", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("public", cancellationToken: Ct);
                    await i.SendFollowupMessageAsync(
                        new InteractionMessageProperties { Content = "secret", Flags = MessageFlags.Ephemeral },
                        cancellationToken: Ct
                    );
                },
                cancellationToken: Ct
            );

        var messages = discord.Messages.In(general.Id);

        Assert.Equal(["pong", "public"], messages.Sent.Select(m => m.Content));
        Assert.Equal(["pong", "public"], messages.All.Select(m => m.Content));
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_DeferredResponse_IsSentOnlyOnceCompletedUnderTheSameId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        Interaction kept = null!;
        await discord
            .Interactions.SlashCommand("ping", guild.Member("alice"), general.Id)
            .ExecuteAsync(
                i =>
                {
                    kept = i;
                    return i.SendResponseAsync(InteractionCallback.DeferredMessage(), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        var deferred = discord.Messages.In(general.Id);
        var waiting = discord.Messages.WaitForAsync(general.Id, c => c.Sent.Count == 1, Ct);

        var loading = Assert.Single(deferred.All);
        Assert.True(loading.Flags.HasFlag(MessageFlags.Loading));
        Assert.Equal(discord.ApplicationId, loading.Author.Id);
        deferred.ShouldNotHaveSent();
        Assert.Throws<FakeDiscordAssertionException>(() => deferred.ShouldHaveSentOnce());
        Assert.False(waiting.IsCompleted);

        await kept.SendFollowupMessageAsync("done", cancellationToken: Ct);

        var completed = (await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct)).ShouldHaveSentOnce();
        Assert.Equal((loading.Id, "done"), (completed.Id, completed.Content));
    }

    public static TheoryData<string> MessageableKinds =>
        new() { "announcement", "voice", "stage", "thread", "post", "dm", "group", "dm-without-bot", "hidden", "guild-without-bot" };

    [Theory]
    [MemberData(nameof(MessageableKinds))]
    [Parity("harness:channel-messages")]
    public async Task In_EveryChannelThatTakesMessages_IsReadWithoutAnyAccessCheck(string kind)
    {
        await using var discord = FakeDiscord.Create();
        var (channel, message, author) = SeedMessage(discord, kind);

        var messages = discord.Messages.In(channel);

        var read = messages.All.Single(m => m.Id == message);
        Assert.Equal(("hello", author), (read.Content, read.Author.Id));
        Assert.Empty(messages.Sent);
        Assert.Empty(discord.Recorded.Requests);
    }

    private static (ulong Channel, ulong Message, ulong Author) SeedMessage(FakeDiscord discord, string kind)
    {
        if (kind is "dm" or "group" or "dm-without-bot")
        {
            var alice = discord.Seed.User("alice");
            var channel = kind switch
            {
                "dm" => discord.Seed.DMChannel(alice),
                "group" => discord.Seed.GroupDMChannel([alice]),
                _ => discord.Seed.DMChannelBetween(alice, discord.Seed.User("bob")),
            };
            return (channel.Id, channel.Message("hello", alice), alice);
        }

        var guild = discord.Seed.Guild("Test", withBot: kind != "guild-without-bot", botPermissions: default);
        var member = guild.Member("alice");
        switch (kind)
        {
            case "announcement":
                var news = guild.AnnouncementChannel("news");
                return (news.Id, news.Message("hello", member), member);
            case "voice":
                var voice = guild.VoiceChannel("voice");
                return (voice.Id, voice.Message("hello", member), member);
            case "stage":
                var stage = guild.StageChannel("stage");
                return (stage.Id, stage.Message("hello", member), member);
            case "thread":
                var thread = guild.TextChannel("general").Thread("thread", member);
                return (thread.Id, thread.Message("hello", member), member);
            case "post":
                var post = guild.ForumChannel("forum").Post("post", "hello", member);

                // The starter message of a forum post has the ID of the post.
                return (post.Id, post.Id, member);
            default:
                var general = guild.TextChannel("general");
                if (kind == "hidden")
                {
                    general.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
                }

                return (general.Id, general.Message("hello", member), member);
        }
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_ThreadStartedFromAMessage_ListsItsStarterFirst()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var origin = general.Message("origin", alice);
        var thread = general.ThreadFromMessage(origin, "thread", alice);
        var reply = thread.Message("in the thread", alice);

        var messages = discord.Messages.In(thread.Id);

        Assert.Equal([origin, reply], messages.All.Select(m => m.Id));
        Assert.Equal(MessageType.ThreadStarterMessage, messages.All[0].Type);
        Assert.Equal("origin", messages.All[0].ReferencedMessage!.Content);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_BotWithoutTheMessageContentIntent_ReadsTheContentOfOthersWhole()
    {
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { PrivilegedIntents = default });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.Message("secret", guild.Member("alice"));

        Assert.Equal("secret", Assert.Single(discord.Messages.In(general.Id).All).Content);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_ConnectedBot_AddsNoJournalEntryAndNoFrame()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        general.Message("hello", guild.Member("alice"));
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames.Count;
        var requests = discord.Recorded.Requests.Count;

        discord.Messages.In(general.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(frames, discord.Recorded.GatewayFrames.Count);
        Assert.Equal(requests, discord.Recorded.Requests.Count);
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_ThreadThatIsDue_ArchivesItAndDispatchesItsUpdate()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").Thread("thread", alice);
        thread.Message("hello", alice);
        using var client = discord.CreateGatewayClient();
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        clock.Advance(TimeSpan.FromDays(8));
        discord.Messages.In(thread.Id);
        await discord.Gateway.FlushAsync(Ct);

        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("THREAD_UPDATE");
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_PollThatIsDue_EndsItAndShowsItsResult()
    {
        var clock = new FakeTimeProvider(VirtualTimeProvider.DefaultNow);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        using var rest = discord.CreateRestClient();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        var poll = await rest.SendMessageAsync(
            general.Id,
            new MessageProperties
            {
                Poll = new MessagePollProperties(
                    new MessagePollMediaProperties { Text = "Q" },
                    [new MessagePollAnswerProperties(new MessagePollMediaProperties { Text = "A" })]
                ),
            },
            cancellationToken: Ct
        );
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        await discord.Gateway.FlushAsync(Ct);

        clock.Advance(TimeSpan.FromDays(30));
        var messages = discord.Messages.In(general.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([poll.Id, messages.All[1].Id], messages.All.Select(m => m.Id));
        Assert.True(messages.All[0].Poll!.Results!.IsFinalized);
        Assert.Equal(46, (int)messages.All[1].Type);

        // The result is a system message: the bot did not write it.
        Assert.Equal(poll.Id, Assert.Single(messages.Sent).Id);
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_UPDATE");
        discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_CREATE");
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_UnknownChannel_Throws()
    {
        await using var discord = FakeDiscord.Create();

        var error = Assert.Throws<InvalidOperationException>(() => discord.Messages.In(42));

        Assert.Equal("No channel of this fake has the ID 42.", error.Message);
    }

    [Theory]
    [InlineData("category", "category")]
    [InlineData("forum", "forum channel")]
    [InlineData("media", "media channel")]
    [Parity("harness:channel-messages")]
    public async Task In_ChannelThatHoldsNoMessage_Throws(string kind, string name)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var channel = kind switch
        {
            "category" => guild.Category("category").Id,
            "forum" => guild.ForumChannel("forum").Id,
            _ => guild.MediaChannel("media").Id,
        };

        var error = Assert.Throws<InvalidOperationException>(() => discord.Messages.In(channel));

        Assert.Equal(
            $"Channel {channel} is a {name} and holds no message. For a forum or media channel, pass the ID of a post, which is a thread.",
            error.Message
        );
    }

    [Fact]
    [Parity("harness:channel-messages")]
    public async Task In_DisposedFake_Throws()
    {
        var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general").Id;
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Messages.In(general));
    }
}
