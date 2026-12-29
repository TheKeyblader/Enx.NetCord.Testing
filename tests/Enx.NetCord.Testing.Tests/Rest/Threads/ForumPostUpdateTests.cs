using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary><c>PATCH /channels/{channel_id}</c> on a post: its tags and its pin.</summary>
public sealed class ForumPostUpdateTests
{
    private const string PatchKey = "PATCH /channels/{channel_id}";
    private const string CreateKey = ThreadTestContext.CreateKey;

    private static async Task<PublicGuildThread> ModifyPostAsync(ThreadTestContext f, ulong id, Action<GuildChannelOptions> change) =>
        Assert.IsType<PublicGuildThread>(await f.ModifyAsync(id, change));

    private static bool IsPinned(ThreadTestContext f) => (f.LastResponse().GetProperty("flags").GetInt32() & (1 << 1)) != 0;

    [Fact]
    [Parity(PatchKey)]
    [Parity("10087")]
    [Parity("40067")]
    public async Task ModifyChannel_PostTags_AreCheckedAgainstTheForum()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        var idea = forum.Tag("idea");
        var post = forum.Post("t", "c", f.Alice, options: new() { AppliedTagIds = [bug] });
        await f.Rest.ModifyGuildChannelAsync(forum.Id, o => o.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);

        var changed = await ModifyPostAsync(f, post.Id, o => o.AppliedTags = [idea, bug, idea]);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10087, () => ModifyPostAsync(f, post.Id, o => o.AppliedTags = [42]));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, () => ModifyPostAsync(f, post.Id, o => o.AppliedTags = []));
        // Without applied_tags the requirement is not judged.
        var renamed = await ModifyPostAsync(f, post.Id, o => o.Name = "renamed");

        Assert.Equal([idea, bug], changed.AppliedTags!);
        Assert.Equal([idea, bug], renamed.AppliedTags!);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("50013")]
    public async Task ModifyChannel_PostModeratedTag_TakesManageThreadsToAddOrRemoveIt()
    {
        var writer =
            Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages | Permissions.SendMessagesInThreads;
        await using var f = ThreadTestContext.CreatePlain(writer);
        var forum = f.Guild.ForumChannel("support");
        var plain = forum.Tag("plain");
        var moderated = forum.Tag("staff", moderated: true);
        var post = forum.Post("t", "c", f.Discord.ApplicationId);
        var tagged = forum.Post("t", "c", f.Discord.ApplicationId, options: new() { AppliedTagIds = [moderated] });

        await Missing(() => ModifyPostAsync(f, post.Id, o => o.AppliedTags = [moderated]));
        await Missing(() => ModifyPostAsync(f, tagged.Id, o => o.AppliedTags = [plain]));
        // A moderated tag that stays is no change to it.
        var kept = await ModifyPostAsync(f, tagged.Id, o => o.AppliedTags = [moderated, plain]);
        f.Grant(writer | Permissions.ManageThreads);
        var added = await ModifyPostAsync(f, post.Id, o => o.AppliedTags = [moderated]);

        Assert.Equal([moderated, plain], kept.AppliedTags!);
        Assert.Equal([moderated], added.AppliedTags!);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity(CreateKey)]
    [Parity("40066")]
    [Parity("40067")]
    public async Task RequireTag_WithModeratedTagsOnly_TellsWhoCannotSetThem()
    {
        var writer =
            Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages | Permissions.SendMessagesInThreads;
        await using var f = ThreadTestContext.CreatePlain(writer | Permissions.ManageChannels);
        var forum = f.Guild.ForumChannel("support");
        var staff = forum.Tag("staff", moderated: true);
        var tagged = forum.Post("t", "c", f.Discord.ApplicationId, options: new() { AppliedTagIds = [staff] });
        await f.Rest.ModifyGuildChannelAsync(forum.Id, o => o.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);
        f.Grant(writer);
        ForumGuildThreadProperties Untagged() => new("title", new ForumGuildThreadMessageProperties { Content = "body" });
        Task Create() => f.Rest.CreateForumGuildThreadAsync(forum.Id, Untagged(), cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40066, Create);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40066, () => ModifyPostAsync(f, tagged.Id, o => o.AppliedTags = []));
        f.Grant(writer | Permissions.ManageThreads);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, Create);
        f.Grant(writer);
        forum.Tag("plain");
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, Create);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("40067")]
    public async Task RequireTag_InAForumWithoutAnyTag_Returns40067()
    {
        var writer = Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages;
        await using var f = ThreadTestContext.CreatePlain(writer | Permissions.ManageChannels);
        var forum = f.Guild.ForumChannel("support");
        await f.Rest.ModifyGuildChannelAsync(forum.Id, o => o.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);
        var post = new ForumGuildThreadProperties("title", new ForumGuildThreadMessageProperties { Content = "body" });

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40067, () =>
            f.Rest.CreateForumGuildThreadAsync(forum.Id, post, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("30047")]
    public async Task ModifyChannel_PostPinned_OneByForum()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var first = forum.Post("a", "c", f.Alice);
        var second = forum.Post("b", "c", f.Alice);
        var elsewhere = f.Guild.ForumChannel("other").Post("c", "c", f.Alice);

        await ModifyPostAsync(f, first.Id, o => o.Flags = ChannelFlags.Pinned);
        var pinned = IsPinned(f);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 30047, () => ModifyPostAsync(f, second.Id, o => o.Flags = ChannelFlags.Pinned));
        await ModifyPostAsync(f, elsewhere.Id, o => o.Flags = ChannelFlags.Pinned);
        // Pinning the pinned post again is accepted.
        await ModifyPostAsync(f, first.Id, o => o.Flags = ChannelFlags.Pinned);
        await ModifyPostAsync(f, first.Id, o => o.Flags = default(ChannelFlags));
        var unpinned = !IsPinned(f);
        await ModifyPostAsync(f, second.Id, o => o.Flags = ChannelFlags.Pinned);

        Assert.True(pinned);
        Assert.True(unpinned);
        Assert.True(IsPinned(f));
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_PostArchived_LosesItsPinAndRefusesANewOne()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var post = forum.Post("a", "c", f.Alice);
        await ModifyPostAsync(f, post.Id, o => o.Flags = ChannelFlags.Pinned);

        var archived = await ModifyPostAsync(f, post.Id, o => o.Archived = true);
        var stillPinned = IsPinned(f);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () => ModifyPostAsync(f, post.Id, o => o.Flags = ChannelFlags.Pinned));
        var reopened = await ModifyPostAsync(f, post.Id, o =>
        {
            o.Archived = false;
            o.Flags = ChannelFlags.Pinned;
        });

        Assert.True(archived.Metadata.Archived);
        Assert.False(stillPinned);
        Assert.False(reopened.Metadata.Archived);
        Assert.True(IsPinned(f));
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_PostUnpinnedLongAfterItsLastActivity_WaitsAFullDelayFromThen()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var post = forum.Post("a", "c", f.Alice, options: new() { AutoArchiveDuration = 60 });
        await ModifyPostAsync(f, post.Id, o => o.Flags = ChannelFlags.Pinned);
        f.Clock.Advance(TimeSpan.FromDays(3));

        var stillActive = await f.GetThreadAsync(post.Id);
        await ModifyPostAsync(f, post.Id, o => o.Flags = default(ChannelFlags));
        f.Clock.Advance(TimeSpan.FromMinutes(59));
        var waiting = await f.GetThreadAsync(post.Id);
        f.Clock.Advance(TimeSpan.FromMinutes(2));
        var archived = await f.GetThreadAsync(post.Id);

        Assert.False(stillActive.Metadata.Archived);
        Assert.False(waiting.Metadata.Archived);
        Assert.True(archived.Metadata.Archived);
        Assert.Equal(Start.AddDays(3).AddHours(1), archived.Metadata.ArchiveTimestamp);
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_ThreadOfATextChannel_IgnoresTagsAndPin()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        await f.ModifyAsync(thread.Id, o =>
        {
            o.Flags = ChannelFlags.Pinned;
            o.AppliedTags = [42];
        });

        Assert.Equal(0, f.LastResponse().GetProperty("flags").GetInt32());
        Assert.False(f.LastResponse().TryGetProperty("applied_tags", out _));
    }
}
