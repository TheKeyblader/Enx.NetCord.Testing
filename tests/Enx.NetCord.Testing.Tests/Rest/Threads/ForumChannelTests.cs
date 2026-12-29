using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The tags, flags and reaction emoji of a forum or media channel, set at its creation and by <c>PATCH /channels/{channel_id}</c>.</summary>
public sealed class ForumChannelTests
{
    private const string CreateChannelKey = "POST /guilds/{guild_id}/channels";
    private const string PatchKey = "PATCH /channels/{channel_id}";

    private static async Task<ForumGuildChannel> ModifyForumAsync(ThreadTestContext f, ulong id, Action<GuildChannelOptions> change) =>
        Assert.IsType<ForumGuildChannel>(await f.Rest.ModifyGuildChannelAsync(id, change, cancellationToken: Ct));

    [Fact]
    [Parity(CreateChannelKey)]
    public async Task CreateChannel_Forum_KeepsItsTagsAndReactionEmoji()
    {
        await using var f = ThreadTestContext.Create();
        var emoji = f.Guild.Emoji("bug");

        var created = Assert.IsType<ForumGuildChannel>(
            await f.Rest.CreateGuildChannelAsync(
                f.Guild.Id,
                new GuildChannelProperties("support", ChannelType.ForumGuildChannel)
                {
                    AvailableTags =
                    [
                        new ForumTagProperties("bug") { EmojiId = emoji, Moderated = true },
                        new ForumTagProperties("idea") { EmojiName = "💡" },
                    ],
                    DefaultReactionEmoji = EmojiProperties.Standard("👍"),
                },
                cancellationToken: Ct
            )
        );
        var read = Assert.IsType<ForumGuildChannel>(await f.Rest.GetChannelAsync(created.Id, cancellationToken: Ct));

        Assert.Equal(["bug", "idea"], read.AvailableTags.Select(t => t.Name));
        Assert.Equal((true, emoji), (read.AvailableTags[0].Moderated, read.AvailableTags[0].EmojiId!.Value));
        Assert.Equal("💡", read.AvailableTags[1].EmojiName);
        Assert.Equal(2, read.AvailableTags.Select(t => t.Id).Distinct().Count());
        Assert.Equal("👍", read.DefaultReactionEmoji!.EmojiName);
    }

    [Fact]
    [Parity(CreateChannelKey)]
    [Parity("40061")]
    public async Task CreateChannel_ForumWithTwoTagsOfOneName_Returns40061AndCreatesNothing()
    {
        await using var f = ThreadTestContext.Create();

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40061, () =>
            f.Rest.CreateGuildChannelAsync(
                f.Guild.Id,
                new GuildChannelProperties("support", ChannelType.ForumGuildChannel)
                {
                    AvailableTags = [new ForumTagProperties("a"), new ForumTagProperties("a")],
                },
                cancellationToken: Ct
            )
        );

        var channels = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);
        Assert.DoesNotContain(channels, c => c is ForumGuildChannel);
    }

    [Fact]
    [Parity(CreateChannelKey)]
    [Parity(PatchKey)]
    [Parity("40061")]
    public async Task ForumTags_AreJudgedBeforeTheOverwrites_AtCreationAsInAnUpdate()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        ForumTagProperties[] twice = [new("a"), new("a")];
        PermissionOverwriteProperties[] stranger = [new(42, PermissionOverwriteType.Role) { Denied = Permissions.ViewChannel }];

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40061, () =>
            f.Rest.CreateGuildChannelAsync(
                f.Guild.Id,
                new GuildChannelProperties("other", ChannelType.ForumGuildChannel)
                {
                    AvailableTags = twice,
                    PermissionOverwrites = stranger,
                },
                cancellationToken: Ct
            )
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40061, () =>
            f.Rest.ModifyGuildChannelAsync(
                forum.Id,
                options =>
                {
                    options.AvailableTags = twice;
                    options.PermissionOverwrites = stranger;
                },
                cancellationToken: Ct
            )
        );
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("10014")]
    public async Task ModifyChannel_ForumTags_KeepsTheDeletedEmojiOfAKeptTag()
    {
        await using var f = ThreadTestContext.Create();
        var emoji = f.Guild.Emoji("bug");
        var other = f.Guild.Emoji("other");
        var forum = f.Guild.ForumChannel("support");
        var created = await ModifyForumAsync(f, forum.Id, o => o.AvailableTags = [new ForumTagProperties("bug") { EmojiId = emoji }]);
        var tag = created.AvailableTags[0].Id;
        await f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, emoji, cancellationToken: Ct);
        await f.Rest.DeleteGuildEmojiAsync(f.Guild.Id, other, cancellationToken: Ct);

        // The list as read, sent back with a new tag.
        var changed = await ModifyForumAsync(f, forum.Id, o =>
            o.AvailableTags = [new ForumTagProperties("bug") { Id = tag, EmojiId = emoji }, new ForumTagProperties("new")]
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () =>
            ModifyForumAsync(f, forum.Id, o => o.AvailableTags = [new ForumTagProperties("bug") { Id = tag, EmojiId = other }])
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () =>
            ModifyForumAsync(f, forum.Id, o => o.AvailableTags = [new ForumTagProperties("copy") { EmojiId = emoji }])
        );

        Assert.Equal(["bug", "new"], changed.AvailableTags.Select(t => t.Name));
        Assert.Equal(emoji, changed.AvailableTags[0].EmojiId);
    }

    [Theory]
    [Parity(PatchKey)]
    [InlineData(ChannelType.ForumGuildChannel, 16)]
    [InlineData(ChannelType.MediaForumGuildChannel, 16 | (1 << 15))]
    public async Task ModifyChannel_HideMediaDownloadOptions_IsWrittenOnAMediaChannelOnly(ChannelType type, int written)
    {
        await using var f = ThreadTestContext.Create();
        var id = type == ChannelType.ForumGuildChannel ? f.Guild.ForumChannel("support").Id : f.Guild.MediaChannel("media").Id;

        await f.Rest.ModifyGuildChannelAsync(id, o => o.Flags = ChannelFlags.RequireTag | (ChannelFlags)(1 << 15), cancellationToken: Ct);

        Assert.Equal(written, f.LastResponse().GetProperty("flags").GetInt32());
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_ForumTags_KeepsTheIdsItIsGivenAndTakesRemovedTagsOffThePosts()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var bug = forum.Tag("bug");
        var idea = forum.Tag("idea");
        var post = forum.Post("t", "c", f.Alice, options: new() { AppliedTagIds = [bug, idea] });

        var changed = await ModifyForumAsync(f, forum.Id, options =>
            options.AvailableTags = [new ForumTagProperties("renamed") { Id = bug }, new ForumTagProperties("new")]
        );

        Assert.Equal(["renamed", "new"], changed.AvailableTags.Select(t => t.Name));
        Assert.Equal(bug, changed.AvailableTags[0].Id);
        Assert.NotEqual(idea, changed.AvailableTags[1].Id);
        Assert.Equal([bug], Assert.IsType<PublicGuildThread>(await f.GetThreadAsync(post.Id)).AppliedTags!);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("10087")]
    [Parity("10014")]
    [Parity("40061")]
    public async Task ModifyChannel_ForumTags_RefusesBadTagsAndChangesNothing()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var bug = forum.Tag("bug");

        Task Modify(params ForumTagProperties[] tags) =>
            f.Rest.ModifyGuildChannelAsync(forum.Id, options => options.AvailableTags = tags, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10087, () => Modify(new ForumTagProperties("x") { Id = 42 }));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10087, () =>
            Modify(new ForumTagProperties("x") { Id = bug }, new ForumTagProperties("y") { Id = bug })
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () => Modify(new ForumTagProperties("x") { EmojiId = 42 }));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 10014, () =>
            f.Rest.ModifyGuildChannelAsync(
                forum.Id,
                options => options.DefaultReactionEmoji = EmojiProperties.Custom(42),
                cancellationToken: Ct
            )
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 40061, () => Modify(new ForumTagProperties("x"), new ForumTagProperties("x")));

        var read = Assert.IsType<ForumGuildChannel>(await f.Rest.GetChannelAsync(forum.Id, cancellationToken: Ct));
        Assert.Equal("bug", Assert.Single(read.AvailableTags).Name);
        Assert.Null(read.DefaultReactionEmoji);
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_ForumFlags_KeepsRequireTagAndIgnoresTheOtherBits()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        var required = await ModifyForumAsync(f, forum.Id, o => o.Flags = ChannelFlags.RequireTag | (ChannelFlags)(1 << 1));
        var requiredFlags = f.LastResponse().GetProperty("flags").GetInt32();
        var untouched = await ModifyForumAsync(f, forum.Id, o => o.Name = "help");
        var untouchedFlags = f.LastResponse().GetProperty("flags").GetInt32();
        await ModifyForumAsync(f, forum.Id, o => o.Flags = default(ChannelFlags));

        Assert.Equal(("support", "help"), (required.Name, untouched.Name));
        Assert.Equal((16, 16, 0), (requiredFlags, untouchedFlags, f.LastResponse().GetProperty("flags").GetInt32()));
    }
}
