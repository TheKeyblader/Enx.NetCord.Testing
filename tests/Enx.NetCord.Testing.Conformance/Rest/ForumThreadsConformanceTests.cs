using System.Net;
using System.Text;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// Posts of forum and media channels and the forum channel object, through the real NetCord <see cref="RestClient"/>, against the OpenAPI
/// contract and <c>resources/channel.mdx</c> / <c>topics/threads.mdx</c>. The <c>message</c> of a post response is outside the spec
/// (<see cref="ContractExceptions"/>), so it is validated on its own against <c>MessageResponse</c>.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ForumThreadsConformanceTests
{
    private const string CreateKey = "POST /channels/{channel_id}/threads";
    private const string CreateChannelKey = "POST /guilds/{guild_id}/channels";
    private const string GetKey = "GET /channels/{channel_id}";
    private const string ModifyKey = "PATCH /channels/{channel_id}";
    private const string ActiveKey = "GET /guilds/{guild_id}/threads/active";
    private const string PublicArchivedKey = "GET /channels/{channel_id}/threads/archived/public";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement LastResponse(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    private static string[] Ids(JsonElement array) => [.. array.EnumerateArray().Select(static id => id.GetString()!)];

    [Theory]
    [Parity(CreateKey)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CreateForumGuildThreadAsync_JsonOrMultipart_ReturnsThePostWithItsNestedMessage(bool media, bool withFile)
    {
        // channel.mdx, « Start Thread in Forum or Media Channel »: a PUBLIC_THREAD « with a nested message object ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = media ? guild.MediaChannel("gallery") : guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        using var rest = discord.CreateRestClient();
        var message = new ForumGuildThreadMessageProperties { Content = "first message" };
        if (withFile)
        {
            // A file cannot travel in a JSON body: NetCord sends multipart/form-data.
            message.Attachments = [new AttachmentProperties("note.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello")))];
        }

        var post = await rest.CreateForumGuildThreadAsync(
            forum.Id,
            new ForumGuildThreadProperties("broken", message) { AppliedTags = [tag] },
            cancellationToken: Ct
        );

        Assert.Equal(("broken", forum.Id, discord.ApplicationId), (post.Name, post.ParentId, post.OwnerId));
        Assert.Equal([tag], post.AppliedTags);
        // « The id of the thread and of its first message are the same » (topics/threads.mdx, « Creating Threads in Forum and Media Channels »).
        Assert.Equal((post.Id, post.Id, "first message"), (post.Message.Id, post.Message.ChannelId, post.Message.Content));
        Assert.Equal(withFile ? ["note.txt"] : [], post.Message.Attachments.Select(static attachment => attachment.FileName));
        // channel.mdx, « Channel Structure »: message_count does not include the initial message.
        Assert.Equal(0, post.MessageCount);

        var wire = LastResponse(discord);
        ThreadShape.Thread(wire, post.Id, ChannelType.PublicGuildThread, guild.Id, forum.Id);
        Assert.Equal([ThreadShape.Id(tag)], Ids(wire.GetProperty("applied_tags")));
        ThreadShape.Conforms(wire.GetProperty("message"), "MessageResponse");
        ContractAssert.Conforms(discord, CreateKey);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("40067")]
    public async Task CreateForumGuildThreadAsync_TagRequiredAndNoneGiven_Returns40067WithTheDiscordErrorEnvelope()
    {
        // channel.mdx, « Channel Flags »: REQUIRE_TAG.
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("support");
        forum.Tag("bug");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(forum.Id, options => options.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            rest.CreateForumGuildThreadAsync(forum.Id, new ForumGuildThreadProperties("t", "body"), cancellationToken: Ct)
        );

        // Hypothesis, UR-207: the code is documented, the HTTP status is not.
        Assert.Equal((HttpStatusCode.BadRequest, 40067), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, CreateKey);
    }

    [Fact]
    [Parity(CreateChannelKey)]
    [Parity(ModifyKey)]
    [Parity(GetKey)]
    public async Task GetChannelAsync_Forum_ReturnsItsTagsFlagsAndDefaults()
    {
        // channel.mdx, « Channel Structure », « Forum Tag Object » and « Default Reaction Object ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var rest = discord.CreateRestClient();

        var created = Assert.IsAssignableFrom<ForumGuildChannel>(
            await rest.CreateGuildChannelAsync(
                guild.Id,
                new GuildChannelProperties("support", ChannelType.ForumGuildChannel)
                {
                    AvailableTags = [new("bug") { EmojiName = "🐛", Moderated = true }, new("plain")],
                    DefaultReactionEmoji = EmojiProperties.Standard("👍"),
                    DefaultSortOrder = SortOrderType.CreationDate,
                    DefaultForumLayout = ForumLayoutType.ListView,
                    DefaultThreadSlowmode = 30,
                },
                cancellationToken: Ct
            )
        );
        await rest.ModifyGuildChannelAsync(created.Id, options => options.Flags = ChannelFlags.RequireTag, cancellationToken: Ct);

        var forum = Assert.IsAssignableFrom<ForumGuildChannel>(await rest.GetChannelAsync(created.Id, cancellationToken: Ct));

        Assert.Equal(["bug", "plain"], forum.AvailableTags.Select(static tag => tag.Name));
        Assert.Equal(("🐛", true), (forum.AvailableTags[0].EmojiName, forum.AvailableTags[0].Moderated));
        Assert.False(forum.AvailableTags[1].Moderated);
        Assert.Equal("👍", forum.DefaultReactionEmoji!.EmojiName);
        Assert.Equal((SortOrderType.CreationDate, ForumLayoutType.ListView), (forum.DefaultSortOrder, forum.DefaultForumLayout));
        Assert.Equal(30, forum.DefaultThreadSlowmode);
        Assert.Equal(ChannelFlags.RequireTag, forum.Flags);

        var wire = LastResponse(discord);
        foreach (var tag in wire.GetProperty("available_tags").EnumerateArray())
        {
            Assert.Equal(["emoji_id", "emoji_name", "id", "moderated", "name"], ThreadShape.Names(tag).Order(StringComparer.Ordinal));
            Assert.True(
                tag.GetProperty("emoji_id").ValueKind == JsonValueKind.Null || tag.GetProperty("emoji_name").ValueKind == JsonValueKind.Null
            );
        }

        var reaction = wire.GetProperty("default_reaction_emoji");
        Assert.Equal(JsonValueKind.Null, reaction.GetProperty("emoji_id").ValueKind);
        Assert.Equal("👍", reaction.GetProperty("emoji_name").GetString());
        ContractAssert.Conforms(discord, CreateChannelKey, ModifyKey, GetKey);
    }

    [Fact]
    [Parity(GetKey)]
    [Parity(CreateKey)]
    public async Task GetChannelAsync_ForumAfterAPost_HasItsIdAsLastMessageId()
    {
        // channel.mdx: last_message_id of a forum is the ID of the last thread created in it; default_thread_rate_limit_per_user is copied
        // to rate_limit_per_user of the thread at creation (topics/threads.mdx, « Forum and Media Channel Fields »).
        await using var discord = FakeDiscord.Create();
        var forum = discord.Seed.Guild("Test").ForumChannel("support");
        using var rest = discord.CreateRestClient();
        await rest.ModifyGuildChannelAsync(forum.Id, options => options.DefaultThreadSlowmode = 15, cancellationToken: Ct);

        var post = await rest.CreateForumGuildThreadAsync(forum.Id, new ForumGuildThreadProperties("t", "body"), cancellationToken: Ct);
        var read = Assert.IsAssignableFrom<ForumGuildChannel>(await rest.GetChannelAsync(forum.Id, cancellationToken: Ct));

        Assert.Equal(post.Id, read.LastThreadId);
        Assert.Equal(15, post.Slowmode);
        ContractAssert.Conforms(discord, CreateKey, GetKey);
    }

    [Fact]
    [Parity(ModifyKey)]
    public async Task ModifyGuildChannelAsync_Post_PinsTagsAndUnpinsOnArchival()
    {
        // topics/threads.mdx, « Forum and Media Channel Thread Fields »: PINNED in flags; archiving unsets it.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        var seeded = forum.Post("t", "body", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var pinned = Assert.IsAssignableFrom<PublicGuildThread>(
            await rest.ModifyGuildChannelAsync(
                seeded.Id,
                options => options.WithFlags(ChannelFlags.Pinned).WithAppliedTags([tag]),
                cancellationToken: Ct
            )
        );

        Assert.Equal(ChannelFlags.Pinned, pinned.Flags);
        Assert.Equal([tag], pinned.AppliedTags);
        Assert.Equal([ThreadShape.Id(tag)], Ids(LastResponse(discord).GetProperty("applied_tags")));

        var archived = Assert.IsAssignableFrom<PublicGuildThread>(
            await rest.ModifyGuildChannelAsync(seeded.Id, options => options.Archived = true, cancellationToken: Ct)
        );

        Assert.Equal((true, (ChannelFlags)0), (archived.Metadata.Archived, archived.Flags));
        ThreadShape.Thread(LastResponse(discord), seeded.Id, ChannelType.PublicGuildThread, guild.Id, forum.Id);
        ContractAssert.Conforms(discord, ModifyKey);
    }

    [Fact]
    [Parity(ActiveKey)]
    [Parity(PublicArchivedKey)]
    public async Task ThreadLists_Posts_CarryTheirAppliedTags()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        var alice = guild.Member("alice");
        var open = forum.Post("open", "body", alice, options: new() { AppliedTagIds = [tag] });
        var closed = forum.Post("closed", "body", alice, options: new() { AppliedTagIds = [tag], Archived = true });
        using var rest = discord.CreateRestClient();

        var active = await rest.GetActiveGuildThreadsAsync(guild.Id, cancellationToken: Ct);

        var post = Assert.IsAssignableFrom<PublicGuildThread>(Assert.Single(active));
        Assert.Equal((open.Id, tag), (post.Id, Assert.Single(post.AppliedTags!)));
        var item = Assert.Single(LastResponse(discord).GetProperty("threads").EnumerateArray().ToArray());
        ThreadShape.Thread(item, open.Id, ChannelType.PublicGuildThread, guild.Id, forum.Id);
        Assert.Equal([ThreadShape.Id(tag)], Ids(item.GetProperty("applied_tags")));

        var archived = new List<GuildThread>();
        await foreach (var thread in rest.GetPublicArchivedGuildThreadsAsync(forum.Id).WithCancellation(Ct))
        {
            archived.Add(thread);
        }

        Assert.Equal(closed.Id, Assert.Single(archived).Id);
        item = Assert.Single(LastResponse(discord).GetProperty("threads").EnumerateArray().ToArray());
        ThreadShape.Thread(item, closed.Id, ChannelType.PublicGuildThread, guild.Id, forum.Id);
        Assert.Equal([ThreadShape.Id(tag)], Ids(item.GetProperty("applied_tags")));
        ContractAssert.Conforms(discord, ActiveKey, PublicArchivedKey);
    }
}
