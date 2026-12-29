using System.Net;
using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Assertions;
using Enx.NetCord.Testing.Tests.Rest.Threads;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Interactions;

/// <summary>
/// An incoming webhook in the threads of its channel (ADR 0020, § 9): <c>thread_id</c>, and <c>thread_name</c> with <c>applied_tags</c> in a
/// forum or media channel. The hypotheses are T27, to confirm (UR-208; UR-231 in an archived thread).
/// </summary>
public sealed class WebhookThreadTests
{
    private const string ExecuteRoute = "POST /webhooks/{webhook_id}/{webhook_token}";
    private const string GetRoute = "GET /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string EditRoute = "PATCH /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";
    private const string DeleteRoute = "DELETE /webhooks/{webhook_id}/{webhook_token}/messages/{message_id}";

    private static Task<IncomingWebhook> HookAsync(ThreadTestContext f, ulong channelId) =>
        f.Rest.CreateWebhookAsync(channelId, new WebhookProperties("hook"), cancellationToken: Ct);

    private static async Task<RestMessage> SendAsync(
        ThreadTestContext f,
        IncomingWebhook hook,
        WebhookMessageProperties message,
        ulong? threadId = null
    ) => (await f.Rest.ExecuteWebhookAsync(hook.Id, hook.Token, message, wait: true, threadId: threadId, cancellationToken: Ct))!;

    private static WebhookMessageProperties Post(params ulong[] tags) =>
        new()
        {
            Content = "body",
            ThreadName = "title",
            AppliedTags = tags.Length == 0 ? null : tags,
        };

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_ThreadId_SendsInTheThreadWithoutJoiningIt()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice).Id;
        var hook = await HookAsync(f, f.General.Id);

        var sent = await SendAsync(f, hook, "in", thread);

        Assert.Equal((thread, hook.Id, "in"), (sent.ChannelId, sent.Author.Id, sent.Content));
        Assert.Equal("in", (await f.Rest.GetMessageAsync(thread, sent.Id, cancellationToken: Ct)).Content);
        Assert.DoesNotContain(await f.MessagesAsync(f.General.Id), m => m.Id == sent.Id);
        var read = await f.GetThreadAsync(thread);
        Assert.Equal((sent.Id, 1, 1), (read.LastMessageId, read.MessageCount, read.UserCount));
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ExecuteAsync_ArchivedThread_UnarchivesItEvenLocked(bool locked, bool due)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new() { AutoArchiveDuration = 60 });
        var hook = await HookAsync(f, f.General.Id);
        if (due)
        {
            f.Clock.Advance(TimeSpan.FromHours(2));
        }
        else
        {
            thread.Archive(locked);
        }

        await SendAsync(f, hook, "back", thread.Id);

        var metadata = (await f.GetThreadAsync(thread.Id)).Metadata;
        Assert.Equal((false, locked), (metadata.Archived, metadata.Locked));

        // The message is activity: the delay starts again from it.
        f.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False((await f.GetThreadAsync(thread.Id)).Metadata.Archived);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await f.GetThreadAsync(thread.Id)).Metadata.Archived);
    }

    [Fact]
    [Parity(GetRoute)]
    [Parity(EditRoute)]
    [Parity(DeleteRoute)]
    [Parity("10008")]
    [Parity("10003")]
    public async Task WebhookMessage_IsFoundOnlyWithItsOwnThread()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice).Id;
        var other = f.General.Thread("other", f.Alice).Id;
        var elsewhere = f.News.Thread("elsewhere", f.Alice).Id;
        var hook = await HookAsync(f, f.General.Id);
        var inThread = (await SendAsync(f, hook, "in", thread)).Id;
        var inChannel = (await SendAsync(f, hook, "out")).Id;

        foreach (var call in Calls(f, hook))
        {
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => call(inThread, null));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => call(inThread, other));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => call(inChannel, thread));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => call(inThread, elsewhere));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => call(inThread, f.General.Id));
            await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => call(inThread, 999));
        }

        // The read, the edit, then the deletion.
        foreach (var call in Calls(f, hook))
        {
            await call(inThread, thread);
            await call(inChannel, null);
        }

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => f.Rest.GetMessageAsync(thread, inThread, cancellationToken: Ct));
        Assert.Equal(0, (await f.GetThreadAsync(thread)).MessageCount);
    }

    private static Func<ulong, ulong?, Task>[] Calls(ThreadTestContext f, IncomingWebhook hook) =>
        [
            (id, thread) => f.Rest.GetWebhookMessageAsync(hook.Id, hook.Token, id, thread, cancellationToken: Ct),
            (id, thread) =>
                f.Rest.ModifyWebhookMessageAsync(hook.Id, hook.Token, id, m => m.Content = "new", thread, cancellationToken: Ct),
            (id, thread) => f.Rest.DeleteWebhookMessageAsync(hook.Id, hook.Token, id, thread, cancellationToken: Ct),
        ];

    // threads.mdx: no message is edited in an archived thread, and messages can still be deleted. The lock is not judged for a token.
    [Theory]
    [Parity(EditRoute)]
    [Parity(DeleteRoute)]
    [Parity("50083")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebhookMessage_InAnArchivedThread_IsReadAndDeletedButNotEdited(bool locked)
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageWebhooks);
        var thread = f.General.Thread("topic", f.Alice);
        var hook = await HookAsync(f, f.General.Id);
        var sent = (await SendAsync(f, hook, "in", thread.Id)).Id;
        thread.Archive(locked);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () => Calls(f, hook)[1](sent, thread.Id));
        Assert.Equal("in", (await f.Rest.GetWebhookMessageAsync(hook.Id, hook.Token, sent, thread.Id, cancellationToken: Ct)).Content);
        await f.Rest.DeleteWebhookMessageAsync(hook.Id, hook.Token, sent, thread.Id, cancellationToken: Ct);

        Assert.True((await f.GetThreadAsync(thread.Id)).Metadata.Archived);
    }

    [Fact]
    [Parity(EditRoute)]
    public async Task ModifyWebhookMessage_InALockedActiveThread_IsNotStoppedByTheLock()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageWebhooks);
        var thread = f.General.Thread("topic", f.Alice, options: new() { Locked = true });
        var hook = await HookAsync(f, f.General.Id);
        var sent = (await SendAsync(f, hook, "in", thread.Id)).Id;

        await Calls(f, hook)[1](sent, thread.Id);

        Assert.Equal("new", (await f.Rest.GetMessageAsync(thread.Id, sent, cancellationToken: Ct)).Content);
    }

    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ThreadName_CreatesAPostOwnedByTheWebhook(bool media)
    {
        await using var f = ThreadTestContext.Create();
        var forum = media ? f.Guild.MediaChannel("media") : f.Guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        var hook = await HookAsync(f, forum.Id);

        // A tag sent twice is applied once, as for the bot (hypothesis).
        var sent = await SendAsync(f, hook, Post(bug, bug));

        // The first message of a post has its ID, and the author is no member.
        Assert.Equal((sent.Id, hook.Id, "body"), (sent.ChannelId, sent.Author.Id, sent.Content));
        var post = Assert.IsType<PublicGuildThread>(await f.GetThreadAsync(sent.Id));
        Assert.Equal(("title", forum.Id, hook.Id), (post.Name, post.ParentId, post.OwnerId));
        Assert.Equal([bug], post.AppliedTags!);
        Assert.Equal((0, 0), (post.UserCount, post.MessageCount));
        Assert.Equal("body", Assert.Single(await f.MessagesAsync(post.Id)).Content);
        Assert.Contains(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct), t => t.Id == post.Id);

        // The post is a thread of the channel of the webhook, which then writes in it.
        var second = await SendAsync(f, hook, "more", post.Id);
        Assert.Equal(post.Id, second.ChannelId);
        Assert.Equal("body", (await f.Rest.GetWebhookMessageAsync(hook.Id, hook.Token, post.Id, post.Id, cancellationToken: Ct)).Content);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("40067")]
    [Parity("10087")]
    public async Task ExecuteAsync_ThreadName_JudgesTheTagsButNoPermission()
    {
        // The bot of the webhook may neither write in the forum nor moderate it.
        await using var f = ThreadTestContext.CreatePlain(
            Permissions.ViewChannel | Permissions.ManageWebhooks | Permissions.ManageChannels
        );
        var forum = f.Guild.ForumChannel("support");
        var staff = forum.Tag("staff", moderated: true);
        await f.Rest.ModifyGuildChannelAsync(forum.Id, c => c.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);
        var hook = await HookAsync(f, forum.Id);

        // Every tag is moderated: a webhook, which may apply them, is told that one is required (40067), not 40066.
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, () => SendAsync(f, hook, Post()));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10087, () => SendAsync(f, hook, Post(42)));
        Assert.Empty(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
        var post = await SendAsync(f, hook, Post(staff));

        Assert.Equal([staff], Assert.IsType<PublicGuildThread>(await f.GetThreadAsync(post.Id)).AppliedTags!);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_ThreadNameAndFile_LinksTheFileToThePost()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var hook = await HookAsync(f, forum.Id);
        var message = Post();
        message.Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1, 2, 3]))];

        var sent = await SendAsync(f, hook, message);

        Assert.Contains($"/attachments/{sent.Id}/", Assert.Single(sent.Attachments).Url, StringComparison.Ordinal);
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("220001")]
    [Parity("220002")]
    [Parity("220003")]
    [Parity("10003")]
    public async Task ExecuteAsync_ThreadFieldsThatDoNotFit_WriteNothing()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var post = forum.Post("title", "body", f.Alice).Id;
        var thread = f.General.Thread("topic", f.Alice).Id;
        var inForum = await HookAsync(f, forum.Id);
        var inText = await HookAsync(f, f.General.Id);
        var threads = (await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct)).Count;

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 220001, () => SendAsync(f, inForum, "x"));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 220002, () => SendAsync(f, inForum, Post(), post));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 220002, () => SendAsync(f, inText, Post(), 999));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 220003, () => SendAsync(f, inText, Post()));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => SendAsync(f, inForum, "x", thread));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => SendAsync(f, inText, "x", post));

        Assert.Equal(threads, (await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct)).Count);
        Assert.Equal(0, (await f.GetThreadAsync(post)).MessageCount);
    }

    // Hypothesis: without a thread_name, applied_tags mean nothing and are ignored.
    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_AppliedTagsWithoutThreadName_AreIgnored()
    {
        await using var f = ThreadTestContext.Create();
        var hook = await HookAsync(f, f.General.Id);

        var sent = await SendAsync(f, hook, new WebhookMessageProperties { Content = "x", AppliedTags = [42] });

        Assert.Equal(f.General.Id, sent.ChannelId);
    }

    // What the webhook writes in a thread is limited by its bot as in the parent channel (ADR 0019, § 2; ADR 0020, § 4).
    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_InAThreadOrAPost_FollowsTheOverwritesOfTheParent(bool allowed)
    {
        const Permissions Filtered = Permissions.MentionEveryone | Permissions.SendTtsMessages;
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageWebhooks);
        var forum = f.Guild.ForumChannel("support");
        if (allowed)
        {
            f.General.SetPermissionOverwrite(f.Guild.Id, allow: Filtered);
            forum.SetPermissionOverwrite(f.Guild.Id, allow: Filtered);
        }

        var thread = f.General.Thread("topic", f.Alice).Id;
        var loud = new WebhookMessageProperties { Content = "@everyone", Tts = true };
        var post = Post();
        (post.Content, post.Tts) = ("@everyone", true);

        var inThread = await SendAsync(f, await HookAsync(f, f.General.Id), loud, thread);
        var first = await SendAsync(f, await HookAsync(f, forum.Id), post);

        Assert.Equal((allowed, allowed), (inThread.MentionEveryone, inThread.IsTts));
        Assert.Equal((allowed, allowed), (first.MentionEveryone, first.IsTts));
    }

    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("THREAD_CREATE")]
    [Parity("THREAD_UPDATE")]
    public async Task ExecuteAsync_GatewayClient_ReceivesThePostAndTheUnarchiving()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var hook = await HookAsync(f, forum.Id);
        using var client = await GatewayFrameAssertionTestSupport.StartAsync(f.Discord);
        var before = f.Discord.Recorded.GatewayFrames.Count;

        var post = (await SendAsync(f, hook, Post())).Id;
        await f.Rest.ModifyGuildChannelAsync(post, c => c.Archived = true, cancellationToken: Ct);
        await SendAsync(f, hook, "back", post);
        await f.Discord.Gateway.FlushAsync(Ct);

        // No THREAD_MEMBERS_UPDATE: the webhook is no member (UR-208).
        var frames = f.Discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null).ToList();
        Assert.Equal(
            ["THREAD_CREATE", "MESSAGE_CREATE", "THREAD_UPDATE", "THREAD_UPDATE", "MESSAGE_CREATE"],
            frames.Select(frame => frame.EventName)
        );
        Assert.Equal(hook.Id.ToString(), frames[0].Data!.Value.GetProperty("owner_id").GetString());
        Assert.False(frames[3].Data!.Value.GetProperty("thread_metadata").GetProperty("archived").GetBoolean());
        Assert.False(client.Cache.Guilds[f.Guild.Id].ActiveThreads[post].Metadata.Archived);
    }

    // The token writes where the bot sees nothing, and the Gateway keeps it to itself (ADR 0020, § 8).
    [Fact]
    [Parity(ExecuteRoute)]
    [Parity("THREAD_CREATE")]
    [Parity("THREAD_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task ExecuteAsync_ThreadsTheBotDoesNotSee_DispatchesNothing()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageWebhooks);
        var secret = f.General.PrivateThread("secret", f.Alice);
        secret.Archive();
        var forum = f.Guild.ForumChannel("support");
        var inText = await HookAsync(f, f.General.Id);
        var inForum = await HookAsync(f, forum.Id);
        forum.SetPermissionOverwrite(f.Guild.Id, deny: Permissions.ViewChannel);
        using var client = await GatewayFrameAssertionTestSupport.StartAsync(f.Discord);
        var before = f.Discord.Recorded.GatewayFrames.Count;

        var sent = await SendAsync(f, inText, "in", secret.Id);
        await Calls(f, inText)[1](sent.Id, secret.Id);
        await Calls(f, inText)[2](sent.Id, secret.Id);
        var post = await SendAsync(f, inForum, Post());
        await f.Discord.Gateway.FlushAsync(Ct);

        Assert.DoesNotContain(f.Discord.Recorded.GatewayFrames.Skip(before), frame => frame.EventName is not null);
        Assert.False(f.Discord.State.FindChannel(secret.Id)!.Thread!.Archived);
        Assert.Equal(inForum.Id, f.Discord.State.FindChannel(post.Id)!.Thread!.OwnerId);
    }

    // The webhook moved: its messages of the old channel are still read, those of a thread it left behind are not (UR-187, UR-208).
    [Fact]
    [Parity(GetRoute)]
    public async Task WebhookMessage_OfAThreadLeftByTheWebhook_IsNoLongerFound()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice).Id;
        var hook = await HookAsync(f, f.General.Id);
        var inThread = (await SendAsync(f, hook, "in", thread)).Id;
        var inChannel = (await SendAsync(f, hook, "out")).Id;

        await f.Rest.ModifyWebhookAsync(hook.Id, w => w.ChannelId = f.News.Id, cancellationToken: Ct);

        var read = Calls(f, hook)[0];
        await read(inChannel, null);
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => read(inThread, thread));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => read(inThread, null));
    }

    // ----- The state: the order of the facts, one instant, and what a failing generator leaves behind ----------------------------------

    private static List<StateChange> Drain(ChangeSubscription subscription)
    {
        var changes = new List<StateChange>();
        while (subscription.Reader.TryRead(out var change))
        {
            changes.Add(change);
        }

        return changes;
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_InADueThread_ArchivesItUnarchivesItThenSends()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new() { AutoArchiveDuration = 60 }).Id;
        var hook = await HookAsync(f, f.General.Id);
        using var subscription = f.Discord.State.SubscribeGateway();
        f.Clock.Advance(TimeSpan.FromHours(2));

        await SendAsync(f, hook, "back", thread);

        Assert.Collection(
            Drain(subscription),
            c => Assert.True(Assert.IsType<ThreadUpdated>(c).Thread.Thread!.Archived),
            c =>
            {
                var updated = Assert.IsType<ThreadUpdated>(c);
                Assert.True(updated.Unarchived);
                Assert.Equal(f.Clock.GetUtcNow(), updated.Thread.Thread!.ArchiveTimestamp);
            },
            c => Assert.Null(Assert.IsType<MessageCreated>(c).AuthorMember)
        );
    }

    [Fact]
    [Parity(ExecuteRoute)]
    public async Task ExecuteAsync_ThreadName_PublishesTheThreadThenItsMessage()
    {
        await using var f = ThreadTestContext.Create();
        var hook = await HookAsync(f, f.Guild.ForumChannel("support").Id);
        using var subscription = f.Discord.State.SubscribeGateway();

        var sent = await SendAsync(f, hook, Post());

        Assert.Collection(
            Drain(subscription),
            c => Assert.Equal((sent.Id, 0), (Assert.IsType<ThreadCreated>(c).Thread.Id, ((ThreadCreated)c).Thread.Thread!.MemberCount)),
            c => Assert.Equal(sent.Id, Assert.IsType<MessageCreated>(c).Message.Id)
        );
    }

    // The generator gives the ID of the message, then fails on the one of its attachment.
    [Theory]
    [Parity(ExecuteRoute)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_GeneratorFailsOnTheAttachment_LeavesNothingBehind(bool post)
    {
        var ids = new FailingGenerator();
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { SnowflakeGenerator = ids });
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var parent = post ? guild.ForumChannel("support").Id : 0;
        SeededThread? thread = null;
        if (!post)
        {
            var general = guild.TextChannel("general");
            (parent, thread) = (general.Id, general.Thread("topic", alice));
            thread.Archive();
        }

        using var rest = discord.CreateRestClient();
        var hook = await rest.CreateWebhookAsync(parent, new WebhookProperties("hook"), cancellationToken: Ct);
        using var subscription = discord.State.SubscribeGateway();
        var message = post ? Post() : new WebhookMessageProperties { Content = "back" };
        message.Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1]))];
        ids.Remaining = 1;

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
            rest.ExecuteWebhookAsync(hook.Id, hook.Token, message, wait: true, threadId: thread?.Id, cancellationToken: Ct)
        );

        Assert.Equal(0, ids.Remaining);
        Assert.Empty(Drain(subscription));
        Assert.Null(discord.State.FindChannel(thread?.Id ?? parent)!.LastMessageId);
        if (thread is not null)
        {
            Assert.True(discord.State.FindChannel(thread.Id)!.Thread!.Archived);
        }
    }

    /// <summary>Gives the ordinary IDs until <see cref="Remaining"/> runs out, then throws.</summary>
    private sealed class FailingGenerator : ISnowflakeGenerator
    {
        private readonly DefaultSnowflakeGenerator _ids = new();

        public int? Remaining { get; set; }

        public ulong Next(DateTimeOffset timestamp)
        {
            if (Remaining == 0)
            {
                throw new InvalidOperationException("no more IDs");
            }

            Remaining--;
            return _ids.Next(timestamp);
        }
    }
}
