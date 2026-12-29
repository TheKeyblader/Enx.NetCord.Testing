using System.Net;
using System.Text;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary><c>POST /channels/{channel_id}/threads</c> in a forum or media channel: a post and its first message.</summary>
public sealed class ForumPostTests
{
    private static ForumGuildThreadProperties Post(string content = "body", params ulong[] tags) =>
        new("title", new ForumGuildThreadMessageProperties { Content = content }) { AppliedTags = tags.Length == 0 ? null : tags };

    private static Task<ForumGuildThread> CreateAsync(ThreadTestContext f, ulong forumId, ForumGuildThreadProperties post) =>
        f.Rest.CreateForumGuildThreadAsync(forumId, post, cancellationToken: Ct);

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_ReturnsTheThreadWithItsMemberAndFirstMessage()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        var post = await CreateAsync(f, forum.Id, Post());
        var json = f.LastResponse();

        Assert.Equal(f.Discord.ApplicationId, post.OwnerId);
        Assert.Equal("title", post.Name);
        Assert.Equal(forum.Id, post.ParentId);
        Assert.Equal(("body", post.Id), (post.Message.Content, post.Message.Id));
        Assert.Equal(post.Id, post.Message.ChannelId);
        Assert.Empty(post.AppliedTags!);
        Assert.Equal((int)ChannelType.PublicGuildThread, json.GetProperty("type").GetInt32());
        Assert.Equal(0, json.GetProperty("message_count").GetInt32());
        Assert.Equal(0, json.GetProperty("total_message_sent").GetInt32());
        Assert.Equal(post.Id.ToString(), json.GetProperty("last_message_id").GetString());
        Assert.Equal(f.Discord.ApplicationId.ToString(), json.GetProperty("member").GetProperty("user_id").GetString());
        Assert.False(json.GetProperty("message").TryGetProperty("thread", out _));

        // Read back: the thread, its message, the active list and the last post of the forum.
        Assert.IsType<PublicGuildThread>(await f.GetThreadAsync(post.Id));
        Assert.Equal("body", (await f.Rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct)).Content);
        Assert.Equal("body", Assert.Single(await f.MessagesAsync(post.Id)).Content);
        Assert.Contains(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct), t => t.Id == post.Id);
        Assert.IsType<ForumGuildChannel>(await f.Rest.GetChannelAsync(forum.Id, cancellationToken: Ct));
        Assert.Equal(post.Id.ToString(), f.LastResponse().GetProperty("last_message_id").GetString());
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_InAMediaChannel_Works()
    {
        await using var f = ThreadTestContext.Create();
        var media = f.Guild.MediaChannel("media");

        var post = await CreateAsync(f, media.Id, Post());

        Assert.Equal(media.Id, post.ParentId);
        Assert.Equal("body", post.Message.Content);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_WithAFile_SendsItAsMultipart()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var message = new ForumGuildThreadMessageProperties
        {
            Attachments =
            [
                new AttachmentProperties("log.txt", new MemoryStream(Encoding.UTF8.GetBytes("boom"))) { Description = "the log" },
            ],
        };

        var post = await CreateAsync(f, forum.Id, new ForumGuildThreadProperties("title", message));

        var attachment = Assert.Single(post.Message.Attachments);
        Assert.Equal(("log.txt", 4, "the log"), (attachment.FileName, attachment.Size, attachment.Description));
        var read = await f.Rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct);
        Assert.Equal(attachment.Id, Assert.Single(read.Attachments).Id);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_TakesTheThreadDefaultsOfTheForum()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        await f.Rest.ModifyGuildChannelAsync(
            forum.Id,
            options =>
            {
                options.DefaultThreadSlowmode = 30;
                options.DefaultAutoArchiveDuration = ThreadArchiveDuration.ThreeDays;
            },
            cancellationToken: Ct
        );

        var inherited = await CreateAsync(f, forum.Id, Post());
        var own = await CreateAsync(
            f,
            forum.Id,
            new ForumGuildThreadProperties("own", new ForumGuildThreadMessageProperties { Content = "x" })
            {
                Slowmode = 0,
                AutoArchiveDuration = ThreadArchiveDuration.OneHour,
            }
        );

        Assert.Equal((30, ThreadArchiveDuration.ThreeDays), (inherited.Slowmode, inherited.Metadata.AutoArchiveDuration));
        Assert.Equal((0, ThreadArchiveDuration.OneHour), (own.Slowmode, own.Metadata.AutoArchiveDuration));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("10087")]
    public async Task CreatePost_WithAnUnknownTag_Returns10087AndCreatesNothing()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10087, () => CreateAsync(f, forum.Id, Post("body", 42)));

        Assert.Empty(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("40067")]
    public async Task CreatePost_InAForumThatRequiresATag_NeedsOne()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        await f.Rest.ModifyGuildChannelAsync(forum.Id, options => options.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, () => CreateAsync(f, forum.Id, Post()));
        var post = await CreateAsync(f, forum.Id, Post("body", tag, tag));

        Assert.Equal([tag], post.AppliedTags!);
        Assert.Single(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task CreatePost_TakesSendMessagesOnly_AndManageThreadsForAModeratedTag()
    {
        await using var f = ThreadTestContext.CreatePlain(Permissions.ViewChannel | Permissions.ReadMessageHistory);
        var forum = f.Guild.ForumChannel("support");
        var moderated = forum.Tag("staff", moderated: true);

        await Missing(() => CreateAsync(f, forum.Id, Post()));
        f.Grant(Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.CreatePublicThreads);
        await Missing(() => CreateAsync(f, forum.Id, Post()));

        // CREATE_PUBLIC_THREADS is ignored: SEND_MESSAGES alone opens a post.
        var writer = Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages;
        f.Grant(writer);
        await CreateAsync(f, forum.Id, Post());
        await Missing(() => CreateAsync(f, forum.Id, Post("body", moderated)));
        f.Grant(writer | Permissions.ManageThreads);
        var post = await CreateAsync(f, forum.Id, Post("body", moderated));

        Assert.Equal([moderated], post.AppliedTags!);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50013")]
    public async Task CreatePost_WithAFileWithoutAttachFiles_Returns50013AndCreatesNothing()
    {
        await using var f = ThreadTestContext.CreatePlain(Permissions.ViewChannel | Permissions.SendMessages);
        var forum = f.Guild.ForumChannel("support");
        var message = new ForumGuildThreadMessageProperties { Attachments = [new AttachmentProperties("a.txt", new MemoryStream([1]))] };

        await Missing(() => CreateAsync(f, forum.Id, new ForumGuildThreadProperties("title", message)));

        Assert.Empty(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50006")]
    public async Task CreatePost_WithAnEmptyMessage_Returns50006()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50006, () =>
            CreateAsync(f, forum.Id, new ForumGuildThreadProperties("title", new ForumGuildThreadMessageProperties()))
        );
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50035")]
    public async Task CreatePost_WithAnInvalidBody_Returns50035OnEachField()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        var content = await Assert.ThrowsAsync<RestException>(() => CreateAsync(f, forum.Id, Post(new string('x', 2001))));
        var tags = await Assert.ThrowsAsync<RestException>(() => CreateAsync(f, forum.Id, Post("body", 1, 2, 3, 4, 5, 6)));
        // A thread without a message is what the other kinds of parent take.
        var missing = await Assert.ThrowsAsync<RestException>(() =>
            f.Rest.CreateGuildThreadAsync(forum.Id, new GuildThreadProperties("x"), cancellationToken: Ct)
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(content, "message", "content")).Code);
        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(tags, "applied_tags")).Code);
        Assert.Equal("BASE_TYPE_REQUIRED", Assert.Single(FieldErrors(missing, "message")).Code);
        Assert.Empty(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("10003")]
    public async Task CreatePost_InAnUnknownChannel_Returns10003()
    {
        await using var f = ThreadTestContext.Create();

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => CreateAsync(f, 42, Post()));
    }

    [Fact]
    [Parity("POST /channels/{channel_id}/messages")]
    [Parity("50008")]
    public async Task SendMessage_InAForum_IsStillRefused()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50008, () => f.SendAsync(forum.Id));
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task PostMessages_AreCounted_TheFirstOneExcluded()
    {
        await using var f = ThreadTestContext.Create();
        var post = await CreateAsync(f, f.Guild.ForumChannel("support").Id, Post());

        var reply = await f.SendAsync(post.Id);
        var counted = await f.GetThreadAsync(post.Id);
        await f.Rest.DeleteMessageAsync(post.Id, post.Id, cancellationToken: Ct);
        await f.Rest.DeleteMessageAsync(post.Id, reply.Id, cancellationToken: Ct);
        var emptied = await f.GetThreadAsync(post.Id);

        Assert.Equal((1, 1), (counted.MessageCount, counted.TotalMessageSent));
        // Deleting the first message keeps the post.
        Assert.Equal((0, 1), (emptied.MessageCount, emptied.TotalMessageSent));
    }
}
