using System.Text;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;
using static Enx.NetCord.Testing.Tests.Rest.Users.UsersTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The <c>message</c> object of a post: read as a message sent to a channel is, its permissions read in the forum.</summary>
public sealed class ForumPostMessageTests
{
    private static Task<ForumGuildThread> CreateAsync(ThreadTestContext f, ulong forumId, ForumGuildThreadMessageProperties message) =>
        f.Rest.CreateForumGuildThreadAsync(forumId, new ForumGuildThreadProperties("title", message), cancellationToken: Ct);

    [Theory]
    [Parity(CreateKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreatePost_MentionEveryone_IsJudgedInTheForum(bool allowedInTheForum)
    {
        var writer = Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessages;
        // The guild grants the opposite of the forum: only the overwrite of the forum can give the expected result.
        await using var f = ThreadTestContext.CreatePlain(writer | (allowedInTheForum ? 0 : Permissions.MentionEveryone));
        var forum = f.Guild.ForumChannel("support");
        forum.SetPermissionOverwrite(
            f.Guild.Id,
            allow: allowedInTheForum ? Permissions.MentionEveryone : 0,
            deny: allowedInTheForum ? 0 : Permissions.MentionEveryone
        );

        var post = await CreateAsync(f, forum.Id, new() { Content = "@everyone" });

        Assert.Equal(allowedInTheForum, post.Message.MentionEveryone);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_Flags_KeepsTheOnesAPostMayHave()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        var post = await CreateAsync(
            f,
            forum.Id,
            new()
            {
                Content = "x",
                Flags =
                    MessageFlags.SuppressEmbeds | MessageFlags.SuppressNotifications | MessageFlags.Crossposted | MessageFlags.Ephemeral,
            }
        );

        Assert.Equal(MessageFlags.SuppressEmbeds | MessageFlags.SuppressNotifications, post.Message.Flags);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50035")]
    public async Task CreatePost_InvalidEmbed_IsReportedUnderMessageEmbeds()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            CreateAsync(f, forum.Id, new() { Embeds = [new EmbedProperties { Title = new string('x', 257) }] })
        );

        Assert.Equal("BASE_TYPE_MAX_LENGTH", Assert.Single(FieldErrors(exception, "message", "embeds", "0", "title")).Code);
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50035")]
    public async Task CreatePost_ComponentsV2_ShowsItsComponentsOnly()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        ForumGuildThreadMessageProperties Message(string? content) =>
            new()
            {
                Content = content,
                Flags = MessageFlags.IsComponentsV2,
                Components = [new TextDisplayProperties("v2")],
            };

        var exception = await Assert.ThrowsAsync<RestException>(() => CreateAsync(f, forum.Id, Message("no")));
        var post = await CreateAsync(f, forum.Id, Message(null));

        Assert.NotEmpty(FieldErrors(exception, "message", "content"));
        Assert.Equal(MessageFlags.IsComponentsV2, post.Message.Flags);
        Assert.IsType<TextDisplay>(Assert.Single(post.Message.Components));
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_WithAStickerOfTheGuild_CarriesIt()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        var sticker = f.Guild.Sticker("wave");

        var post = await CreateAsync(f, forum.Id, new() { StickerIds = [sticker] });

        Assert.Equal(sticker, Assert.Single(post.Message.Stickers).Id);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreatePost_FieldsAPostMessageHasNot_AreIgnored()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("support");
        const string body = """{"name":"title","message":{"content":"x","tts":true,"nonce":"n","message_reference":{"message_id":"42"}}}""";
        using var content = new StringContent(body, Encoding.UTF8, "application/json");

        await f.Rest.SendRequestAsync(HttpMethod.Post, content, $"/channels/{forum.Id}/threads", cancellationToken: Ct);

        var message = f.LastResponse().GetProperty("message");
        Assert.False(message.GetProperty("tts").GetBoolean());
        Assert.False(message.TryGetProperty("nonce", out _));
        Assert.False(message.TryGetProperty("message_reference", out _));
        Assert.Equal(0, message.GetProperty("type").GetInt32());
    }
}
