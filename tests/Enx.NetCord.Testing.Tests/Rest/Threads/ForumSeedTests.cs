using Enx.NetCord.Testing.State;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary><c>Tag</c> and <c>Post</c> of a seeded forum or media channel.</summary>
public sealed class ForumSeedTests
{
    [Fact]
    public async Task Tag_AddsTagsAfterTheOthersAndAnnouncesTheChannel()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        using var subscription = f.Discord.State.SubscribeGateway();

        var bug = forum.Tag("bug", id: 123456789012345678);
        var staff = forum.Tag("staff", moderated: true);

        var read = Assert.IsType<ForumGuildChannel>(await f.Rest.GetChannelAsync(forum.Id, cancellationToken: Ct));
        Assert.Equal([(bug, "bug", false), (staff, "staff", true)], read.AvailableTags.Select(t => (t.Id, t.Name, t.Moderated)));
        Assert.Equal(123456789012345678UL, bug);
        Assert.All(Drain(subscription), c => Assert.IsType<ChannelUpdated>(c));
    }

    [Fact]
    public async Task Tag_RefusesBadArgumentsAndWritesNothing()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        for (var i = 0; i < 20; i++)
        {
            forum.Tag($"t{i}");
        }

        using var subscription = f.Discord.State.SubscribeGateway();

        Assert.Throws<ArgumentNullException>(() => forum.Tag(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => forum.Tag(string.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => forum.Tag(new string('a', 21)));
        Assert.Throws<ArgumentOutOfRangeException>(() => forum.Tag("x", id: 0));
        Assert.Throws<InvalidOperationException>(() => forum.Tag("one too many"));
        Assert.Throws<InvalidOperationException>(() => f.Guild.ForumChannel("other").Tag("x", id: forum.Id));
        var media = f.Guild.MediaChannel("media");
        media.Tag("a");
        Assert.Throws<InvalidOperationException>(() => media.Tag("a"));

        Assert.Equal(
            20,
            Assert.IsType<ForumGuildChannel>(await f.Rest.GetChannelAsync(forum.Id, cancellationToken: Ct)).AvailableTags.Count
        );
        Assert.Single(Drain(subscription), c => c is ChannelUpdated);
    }

    [Fact]
    public async Task Post_CreatesTheThreadAndItsFirstMessageWithOneId()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        await f.Rest.ModifyGuildChannelAsync(forum.Id, o => o.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);

        var post = forum.Post("It crashes", "Steps", f.Alice, options: new() { AppliedTagIds = [bug] });
        // The seed is not held to REQUIRE_TAG.
        var untagged = forum.Post("Other", "x", f.Alice, id: 123456789012345678, options: new() { Archived = true });

        var read = Assert.IsType<PublicGuildThread>(await f.GetThreadAsync(post.Id));
        Assert.Equal((f.Alice, "It crashes"), (read.OwnerId, read.Name));
        Assert.Equal([bug], read.AppliedTags!);
        Assert.Equal("Steps", (await f.Rest.GetMessageAsync(post.Id, post.Id, cancellationToken: Ct)).Content);
        Assert.Equal(123456789012345678UL, untagged.Id);
        Assert.True((await f.GetThreadAsync(untagged.Id)).Metadata.Archived);
        post.Message("me too", f.Alice);
        Assert.Equal(1, (await f.GetThreadAsync(post.Id)).MessageCount);
    }

    [Fact]
    public async Task Post_RefusesBadArgumentsAndWritesNothing()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var stranger = f.Discord.Seed.User("bob");

        Assert.Throws<ArgumentNullException>(() => forum.Post(null!, "c", f.Alice));
        Assert.Throws<ArgumentNullException>(() => forum.Post("t", null!, f.Alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => forum.Post("t", string.Empty, f.Alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => forum.Post("t", new string('a', 2001), f.Alice));
        Assert.Throws<ArgumentException>(() => forum.Post("t", "c", f.Alice, options: new() { Invitable = false }));
        Assert.Throws<ArgumentException>(() => forum.Post("t", "c", f.Alice, options: new() { AppliedTagIds = [1, 2, 3, 4, 5, 6] }));
        Assert.Throws<InvalidOperationException>(() => forum.Post("t", "c", f.Alice, options: new() { AppliedTagIds = [42] }));
        Assert.Throws<InvalidOperationException>(() => forum.Post("t", "c", stranger));
        Assert.Throws<ArgumentException>(() => f.General.Thread("t", f.Alice, options: new() { AppliedTagIds = [] }));

        Assert.Empty(await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct));
    }
}
