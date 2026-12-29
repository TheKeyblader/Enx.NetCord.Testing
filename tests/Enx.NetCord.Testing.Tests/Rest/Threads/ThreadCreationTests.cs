using System.Net;
using System.Text;
using System.Text.Json;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The two routes that create a thread (ADR 0020, § 2), through the real NetCord <see cref="RestClient"/>.</summary>
public sealed class ThreadCreationTests
{
    private const int HasThread = 1 << 5;

    [Fact]
    [Parity(CreateKey)]
    [Parity(GetKey)]
    public async Task CreateGuildThread_PublicInATextChannel_ReturnsTheThreadWithItsCreatorAsMember()
    {
        await using var f = ThreadTestContext.Create();

        var thread = await f.CreateThreadAsync("release notes");

        var wire = f.LastResponse();
        Assert.Equal(HttpStatusCode.Created, f.Discord.Recorded.Requests[^1].StatusCode);
        Assert.IsType<PublicGuildThread>(thread);
        Assert.Equal("release notes", thread.Name);
        Assert.Equal((f.Guild.Id, f.General.Id), (thread.GuildId, thread.ParentId));
        Assert.Equal(f.Discord.ApplicationId, thread.OwnerId);
        Assert.Equal((0, 0, 1), (thread.MessageCount, thread.TotalMessageSent, thread.UserCount));
        Assert.Equal(Start, thread.CurrentUser!.JoinTimestamp);
        Assert.Equal(
            f.Discord.ApplicationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            wire.GetProperty("member").GetProperty("user_id").GetString()
        );
        Assert.False(thread.Metadata.Archived);
        Assert.False(thread.Metadata.Locked);
        Assert.Equal(Start, thread.Metadata.ArchiveTimestamp);
        Assert.Equal(Start, thread.Metadata.CreateTimestamp);
        Assert.Equal(ThreadArchiveDuration.OneDay, thread.Metadata.AutoArchiveDuration);
        Assert.Equal(0, thread.Slowmode);
        Assert.False(wire.GetProperty("thread_metadata").TryGetProperty("invitable", out _));
        Assert.False(wire.TryGetProperty("permission_overwrites", out _));
        Assert.False(wire.TryGetProperty("position", out _));
        Assert.Equal(
            thread.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            wire.GetProperty("member").GetProperty("id").GetString()
        );

        var read = await f.GetThreadAsync(thread.Id);
        Assert.Equal((thread.Name, thread.ParentId, thread.OwnerId), (read.Name, read.ParentId, read.OwnerId));
        Assert.NotNull(read.CurrentUser);

        var channels = await f.Rest.GetGuildChannelsAsync(f.Guild.Id, cancellationToken: Ct);
        Assert.DoesNotContain(channels, channel => channel.Id == thread.Id);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateGuildThread_PublicThread_AddsTheThreadCreatedMessageWithTheIdOfTheThread()
    {
        await using var f = ThreadTestContext.Create();

        var thread = await f.CreateThreadAsync("release notes");

        var system = Assert.Single(await f.MessagesAsync(f.General.Id));
        Assert.Equal(thread.Id, system.Id);
        Assert.Equal((MessageType)18, system.Type);
        Assert.Equal("release notes", system.Content);
        Assert.Equal(f.Discord.ApplicationId, system.Author.Id);
        Assert.Equal((MessageFlags)HasThread, system.Flags);
        Assert.Equal(thread.Id, system.MessageReference!.ChannelId);
        Assert.Equal(thread.Id, system.StartedThread!.Id);

        var listed = f.LastResponse()[0];
        Assert.False(listed.GetProperty("message_reference").TryGetProperty("message_id", out _));
        Assert.Equal(
            f.Guild.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            listed.GetProperty("message_reference").GetProperty("guild_id").GetString()
        );

        var channel = await f.Rest.GetChannelAsync(f.General.Id, cancellationToken: Ct);
        Assert.Equal(thread.Id, Assert.IsType<TextGuildChannel>(channel, exactMatch: false).LastMessageId);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateGuildThread_Private_IsInvitableByDefaultAndAddsNoSystemMessage()
    {
        await using var f = ThreadTestContext.Create();

        var thread = await f.CreateThreadAsync("staff", type: null);

        Assert.IsType<PrivateGuildThread>(thread);
        Assert.True(thread.Metadata.Invitable);
        Assert.Empty(await f.MessagesAsync(f.General.Id));

        var closed = await f.Rest.CreateGuildThreadAsync(
            f.General.Id,
            new GuildThreadProperties("closed") { ChannelType = ChannelType.PrivateGuildThread, Invitable = false },
            cancellationToken: Ct
        );
        Assert.False(closed.Metadata.Invitable);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateGuildThread_InAnAnnouncementChannel_IsAnAnnouncementThread()
    {
        await using var f = ThreadTestContext.Create();

        var thread = await f.Rest.CreateGuildThreadAsync(f.News.Id, new GuildThreadProperties("topic"), cancellationToken: Ct);

        Assert.IsType<AnnouncementGuildThread>(thread);
        Assert.Equal(f.News.Id, thread.ParentId);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateGuildThread_Settings_ComeFromTheRequestThenFromTheParent()
    {
        await using var f = ThreadTestContext.Create();
        await f.Rest.ModifyGuildChannelAsync(
            f.General.Id,
            options =>
            {
                options.DefaultAutoArchiveDuration = ThreadArchiveDuration.ThreeDays;
                options.DefaultThreadSlowmode = 30;
            },
            cancellationToken: Ct
        );

        var inherited = await f.CreateThreadAsync("inherited");
        var given = await f.Rest.CreateGuildThreadAsync(
            f.General.Id,
            new GuildThreadProperties("given")
            {
                ChannelType = ChannelType.PublicGuildThread,
                AutoArchiveDuration = ThreadArchiveDuration.OneHour,
                Slowmode = 5,
            },
            cancellationToken: Ct
        );

        Assert.Equal((ThreadArchiveDuration.ThreeDays, 30), (inherited.Metadata.AutoArchiveDuration, inherited.Slowmode));
        Assert.Equal((ThreadArchiveDuration.OneHour, 5), (given.Metadata.AutoArchiveDuration, given.Slowmode));
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    public async Task CreateGuildThread_FromTheLastMessage_TakesItsIdMarksItAndAddsNoSystemMessage()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look at this", f.Alice);

        var thread = await f.CreateThreadFromMessageAsync(origin, "follow up");

        Assert.Equal(HttpStatusCode.Created, f.Discord.Recorded.Requests[^1].StatusCode);
        Assert.IsType<PublicGuildThread>(thread);
        Assert.Equal((origin, "follow up", f.Discord.ApplicationId), (thread.Id, thread.Name, thread.OwnerId));

        var message = Assert.Single(await f.MessagesAsync(f.General.Id));
        Assert.Equal((MessageFlags)HasThread, message.Flags);
        Assert.Equal(thread.Id, message.StartedThread!.Id);
        Assert.Equal("follow up", message.StartedThread.Name);
        Assert.Null(message.EditedAt);
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    public async Task CreateGuildThread_FromAnOlderMessage_AddsTheThreadCreatedMessageWithANewId()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("first", f.Alice);
        var later = f.General.Message("second", f.Alice);

        var thread = await f.CreateThreadFromMessageAsync(origin);

        var messages = await f.MessagesAsync(f.General.Id);
        Assert.Equal(3, messages.Count);
        var system = messages[0];
        Assert.Equal((MessageType)18, system.Type);
        Assert.True(system.Id > later);
        Assert.NotEqual(thread.Id, system.Id);
        Assert.Equal(thread.Id, system.MessageReference!.ChannelId);
        Assert.Equal(default, system.Flags);
        Assert.Null(system.StartedThread);
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    public async Task CreateGuildThread_FromAMessage_ShowsTheStarterMessageFirstInTheThread()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look at this", f.Alice);
        var thread = await f.CreateThreadFromMessageAsync(origin);
        var answer = (await f.SendAsync(thread.Id, "answer")).Id;

        var messages = await f.MessagesAsync(thread.Id);

        Assert.Equal([answer, origin], messages.Select(message => message.Id));
        var starter = messages[1];
        Assert.Equal((MessageType)21, starter.Type);
        Assert.Equal(string.Empty, starter.Content);
        Assert.Equal(thread.Id, starter.ChannelId);
        Assert.Equal(f.Alice, starter.Author.Id);
        Assert.Equal((f.General.Id, origin), (starter.MessageReference!.ChannelId, starter.MessageReference.MessageId));
        Assert.Equal("look at this", starter.ReferencedMessage!.Content);

        var read = await f.Rest.GetMessageAsync(thread.Id, origin, cancellationToken: Ct);
        Assert.Equal((MessageType)21, read.Type);

        await f.Rest.DeleteMessageAsync(f.General.Id, origin, cancellationToken: Ct);

        var orphaned = await f.Rest.GetMessageAsync(thread.Id, origin, cancellationToken: Ct);
        Assert.Null(orphaned.ReferencedMessage);
        Assert.Equal(f.Discord.ApplicationId, orphaned.Author.Id);
        Assert.Equal(thread.Id, (await f.GetThreadAsync(thread.Id)).Id);
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("160004")]
    public async Task CreateGuildThread_FromAMessageThatHadAThread_Returns160004EvenOnceTheThreadIsDeleted()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        await f.CreateThreadFromMessageAsync(origin);

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 160004, () => f.CreateThreadFromMessageAsync(origin));

        await f.Rest.DeleteChannelAsync(origin, cancellationToken: Ct);
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 160004, () => f.CreateThreadFromMessageAsync(origin));
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("50068")]
    public async Task CreateGuildThread_FromASystemMessage_Returns50068()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50068, () => f.CreateThreadFromMessageAsync(thread.Id));
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("10008")]
    public async Task CreateGuildThread_FromAMessageOfAnotherChannel_Returns10008()
    {
        await using var f = ThreadTestContext.Create();
        var elsewhere = f.Guild.TextChannel("other").Message("there", f.Alice);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => f.CreateThreadFromMessageAsync(elsewhere));
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10008, () => f.CreateThreadFromMessageAsync(424242));
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity(CreateFromMessageKey)]
    [Parity("10003")]
    [Parity("http:401")]
    public async Task CreateGuildThread_UnknownChannelOrWrongToken_IsRefused()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () =>
            f.Rest.CreateGuildThreadAsync(424242, new GuildThreadProperties("x"), cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () =>
            f.Rest.CreateGuildThreadAsync(424242, origin, new GuildThreadFromMessageProperties("x"), cancellationToken: Ct)
        );

        using var anonymous = f.Discord.CreateAnonymousRestClient();
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            anonymous.CreateGuildThreadAsync(f.General.Id, new GuildThreadProperties("x"), cancellationToken: Ct)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
    }

    [Theory]
    [Parity(CreateKey)]
    [Parity("50024")]
    [InlineData("voice")]
    [InlineData("stage")]
    [InlineData("category")]
    [InlineData("thread")]
    public async Task CreateGuildThread_InAChannelThatTakesNone_Returns50024(string parent)
    {
        // For a thread as parent: UR-215.
        await using var f = ThreadTestContext.Create();
        var parentId = parent switch
        {
            "voice" => f.Guild.VoiceChannel("voice").Id,
            "stage" => f.Guild.StageChannel("stage").Id,
            "category" => f.Guild.Category("category").Id,
            _ => (await f.CreateThreadAsync()).Id,
        };

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () =>
            f.Rest.CreateGuildThreadAsync(parentId, new GuildThreadProperties("x"), cancellationToken: Ct)
        );
    }

    [Theory]
    [Parity(CreateKey)]
    [Parity("50035")]
    [InlineData("""{}""", "name", "BASE_TYPE_REQUIRED")]
    [InlineData("""{"name":""}""", "name", "BASE_TYPE_BAD_LENGTH")]
    [InlineData("""{"name":"x","auto_archive_duration":61}""", "auto_archive_duration", "ENUM_TYPE_COERCE")]
    [InlineData("""{"name":"x","rate_limit_per_user":21601}""", "rate_limit_per_user", "NUMBER_TYPE_MAX")]
    [InlineData("""{"name":"x","type":0}""", "type", "BASE_TYPE_CHOICES")]
    [InlineData("""{"name":"x","type":10}""", "type", "BASE_TYPE_CHOICES")]
    [InlineData("""{"name":"x","type":99}""", "type", "ENUM_TYPE_COERCE")]
    public async Task CreateGuildThread_InvalidBody_Returns50035OnTheField(string body, string field, string code)
    {
        await using var f = ThreadTestContext.Create();

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var exception = await Assert.ThrowsAsync<RestException>(() =>
            f.Rest.SendRequestAsync(HttpMethod.Post, content, $"/channels/{f.General.Id}/threads", cancellationToken: Ct)
        );

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal(50035, exception.Error!.Code);
        var errors = f.LastResponse().GetProperty("errors").GetProperty(field).GetProperty("_errors");
        Assert.Equal(code, errors[0].GetProperty("code").GetString());
    }

    [Fact]
    [Parity(CreateKey)]
    [Parity("50035")]
    public async Task CreateGuildThread_PrivateInAnAnnouncementChannel_Returns50035WithTheAnnouncementThreadOnly()
    {
        await using var f = ThreadTestContext.Create();

        var exception = await Assert.ThrowsAsync<RestException>(() =>
            f.Rest.CreateGuildThreadAsync(
                f.News.Id,
                new GuildThreadProperties("x") { ChannelType = ChannelType.PrivateGuildThread },
                cancellationToken: Ct
            )
        );

        Assert.Equal(50035, exception.Error!.Code);
        var error = f.LastResponse().GetProperty("errors").GetProperty("type").GetProperty("_errors")[0];
        Assert.Contains("10", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("11", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity("50035")]
    public async Task CreateGuildThread_FromAMessageWithoutAName_Returns50035AndCreatesNothing()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);

        var exception = await Assert.ThrowsAsync<RestException>(() => f.CreateThreadFromMessageAsync(origin, string.Empty));

        Assert.Equal(50035, exception.Error!.Code);
        Assert.Null(Assert.Single(await f.MessagesAsync(f.General.Id)).StartedThread);
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateGuildThread_InAForum_IsNotImplemented()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("forum");

        Task Create() => f.Rest.CreateGuildThreadAsync(forum.Id, new GuildThreadProperties("x"), cancellationToken: Ct);

        await Assert.ThrowsAsync<NotSupportedException>(Create);

        // An injected effect answers first, as for any route.
        using var rule = f.Discord.Rest.Intercept(CreateKey, RestEffect.Error(HttpStatusCode.BadGateway));
        Assert.Equal(HttpStatusCode.BadGateway, (await Assert.ThrowsAsync<RestException>(Create)).StatusCode);
    }
}
