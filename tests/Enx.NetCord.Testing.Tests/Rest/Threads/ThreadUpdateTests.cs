using System.Net;
using Enx.NetCord.Testing.Rest;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary><c>PATCH /channels/{channel_id}</c> on a thread: the fields, their bounds and what each takes of the bot.</summary>
public sealed class ThreadUpdateTests
{
    private const string PatchKey = "PATCH /channels/{channel_id}";

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_Thread_ChangesItsFieldsAndReadsThemBack()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync(type: ChannelType.PrivateGuildThread);
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        var changed = await f.ModifyAsync(
            thread.Id,
            options =>
            {
                options.Name = "renamed";
                options.Slowmode = 30;
                options.AutoArchiveDuration = ThreadArchiveDuration.OneHour;
                options.Invitable = false;
            }
        );
        var read = await f.GetThreadAsync(thread.Id);

        foreach (var current in new[] { changed, read })
        {
            Assert.Equal(("renamed", 30), (current.Name, current.Slowmode));
            Assert.Equal(ThreadArchiveDuration.OneHour, current.Metadata.AutoArchiveDuration);
            Assert.False(current.Metadata.Invitable);
            Assert.False(current.Metadata.Archived);
            Assert.Equal(Start.AddMinutes(5), current.Metadata.ArchiveTimestamp);
        }
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_ThreadRename_WritesAChannelNameChangeMessageInTheThread()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        await f.ModifyAsync(thread.Id, options => options.Name = "renamed");
        // The same name again changes nothing, so it announces nothing.
        await f.ModifyAsync(thread.Id, options => options.Name = "renamed");

        var message = Assert.Single(await f.MessagesAsync(thread.Id));
        Assert.Equal((MessageType.NameChange, "renamed"), (message.Type, message.Content));
        Assert.Equal(f.Discord.ApplicationId, message.Author.Id);
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_Thread_ArchivesAndUnarchivesItWithItsArchiveTimestamp()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();
        f.Clock.Advance(TimeSpan.FromMilliseconds(61_500));

        var archived = await f.ModifyAsync(thread.Id, options => options.Archived = true);
        f.Clock.Advance(TimeSpan.FromMinutes(1));
        var reopened = await f.ModifyAsync(thread.Id, options => options.Archived = false);

        // The time of an archival is cut to the second; the others are the clock's.
        Assert.True(archived.Metadata.Archived);
        Assert.Equal(Start.AddSeconds(61), archived.Metadata.ArchiveTimestamp);
        Assert.False(reopened.Metadata.Archived);
        Assert.Equal(Start.AddMilliseconds(121_500), reopened.Metadata.ArchiveTimestamp);
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_Thread_IgnoresNullsAndTheFieldsAThreadHasNot()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();
        using var body = new StringContent(
            """{"name":null,"archived":null,"locked":null,"auto_archive_duration":null,"type":0,"topic":"no","flags":2,"invitable":false,"applied_tags":[]}""",
            System.Text.Encoding.UTF8,
            "application/json"
        );

        await f.Rest.SendRequestAsync(HttpMethod.Patch, body, $"/channels/{thread.Id}", cancellationToken: Ct);

        var read = await f.GetThreadAsync(thread.Id);
        Assert.Equal(("topic", ThreadArchiveDuration.OneDay), (read.Name, read.Metadata.AutoArchiveDuration));
        Assert.Equal((false, false), (read.Metadata.Archived, read.Metadata.Locked));
        Assert.Empty(await f.MessagesAsync(thread.Id));
    }

    [Theory]
    [Parity(PatchKey)]
    [Parity("50035")]
    [InlineData("""{"name":""}""", "name")]
    [InlineData("""{"name":"x","auto_archive_duration":61}""", "auto_archive_duration")]
    [InlineData("""{"rate_limit_per_user":21601}""", "rate_limit_per_user")]
    [InlineData("""{"archived":"maybe"}""", "archived")]
    [InlineData("""{"locked":2}""", "locked")]
    [InlineData("""{"flags":"x"}""", "flags")]
    [InlineData("""{"applied_tags":[1,2,3,4,5,6]}""", "applied_tags")]
    public async Task ModifyChannel_ThreadInvalidBody_Returns50035AndChangesNothing(string json, string field)
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();
        using var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        await AssertRefusedAsync(
            HttpStatusCode.BadRequest,
            50035,
            () => f.Rest.SendRequestAsync(HttpMethod.Patch, body, $"/channels/{thread.Id}", cancellationToken: Ct)
        );

        Assert.True(f.LastResponse().GetProperty("errors").TryGetProperty(field, out _));
        Assert.Equal("topic", (await f.GetThreadAsync(thread.Id)).Name);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("10003")]
    [Parity("50001")]
    public async Task ModifyChannel_UnknownOrUnseenThread_IsRefused()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter);
        var hidden = f.General.PrivateThread("secret", f.Alice);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => f.ModifyAsync(999, options => options.Name = "x"));
        await NoAccess(() => f.ModifyAsync(hidden.Id, options => options.Name = "x"));
    }

    [Theory]
    [Parity(PatchKey)]
    [Parity("50013")]
    // The creator, who may write in the thread: what threads.mdx asks of an edit.
    [InlineData("""{"name":"x"}""", true, Permissions.SendMessagesInThreads)]
    [InlineData("""{"archived":true}""", true, Permissions.SendMessagesInThreads)]
    [InlineData("""{"auto_archive_duration":60}""", true, Permissions.SendMessagesInThreads)]
    // Someone else's thread also takes MANAGE_THREADS.
    [InlineData("""{"name":"x"}""", false, Permissions.SendMessagesInThreads | Permissions.ManageThreads)]
    [InlineData("""{"archived":true}""", false, Permissions.SendMessagesInThreads | Permissions.ManageThreads)]
    [InlineData("""{"applied_tags":[1]}""", false, Permissions.SendMessagesInThreads | Permissions.ManageThreads)]
    // Moderation takes MANAGE_THREADS, creator or not.
    [InlineData("""{"locked":true}""", true, Permissions.ManageThreads)]
    [InlineData("""{"rate_limit_per_user":5}""", true, Permissions.ManageThreads)]
    [InlineData("""{"invitable":false}""", true, Permissions.ManageThreads)]
    [InlineData("""{"flags":2}""", true, Permissions.ManageThreads)]
    public async Task ModifyChannel_Thread_TakesThePermissionsOfEachField(string json, bool ownThread, Permissions needed)
    {
        const Permissions Base = Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.CreatePublicThreads;
        await using var f = ThreadTestContext.CreatePlain(Base);
        var thread = ownThread ? (await f.CreateThreadAsync()).Id : f.General.Thread("topic", f.Alice).Id;
        Task Modify()
        {
            var body = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            return f.Rest.SendRequestAsync(HttpMethod.Patch, body, $"/channels/{thread}", cancellationToken: Ct);
        }

        foreach (var missing in new[] { Permissions.SendMessagesInThreads, Permissions.ManageThreads }.Where(bit => needed.HasFlag(bit)))
        {
            f.Grant(Base | (needed & ~missing));
            await Missing(Modify);
        }

        f.Grant(Base | needed);
        await Modify();
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("50013")]
    public async Task ModifyChannel_ArchivedThread_IsUnarchivedByWhoMayWriteInIt()
    {
        const Permissions Base = Permissions.ViewChannel | Permissions.ReadMessageHistory;
        await using var f = ThreadTestContext.CreatePlain(Base);
        var thread = f.General.Thread("topic", f.Alice).Id;
        f.Clock.Advance(TimeSpan.FromDays(2));
        Task Unarchive() => f.ModifyAsync(thread, options => options.Archived = false);

        await Missing(Unarchive);

        f.Grant(Base | Permissions.SendMessagesInThreads);
        await Unarchive();
        Assert.False((await f.GetThreadAsync(thread)).Metadata.Archived);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("160005")]
    public async Task ModifyChannel_LockedThread_IsClosedWithoutManageThreads()
    {
        await using var f = ThreadTestContext.CreatePlain(PublicWriter | Permissions.ManageThreads);
        var thread = (await f.CreateThreadAsync()).Id;
        await f.ModifyAsync(thread, options => options.Locked = true);
        f.Grant(PublicWriter);

        foreach (
            var change in new Action<GuildChannelOptions>[]
            {
                options => options.Name = "x",
                options => options.Archived = false,
                options => options.Locked = false,
                options => { },
            }
        )
        {
            await AssertRefusedAsync(HttpStatusCode.Forbidden, 160005, () => f.ModifyAsync(thread, change));
        }

        f.Grant(PublicWriter | Permissions.ManageThreads);
        Assert.False((await f.ModifyAsync(thread, options => options.Locked = false)).Metadata.Locked);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("50083")]
    public async Task ModifyChannel_ArchivedThread_TakesNoChangeWithoutBeingUnarchived()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        await f.ModifyAsync(thread, options => options.Archived = true);

        foreach (
            var change in new Action<GuildChannelOptions>[]
            {
                options => options.Name = "x",
                options => options.Locked = true,
                options => options.Slowmode = 5,
                options => options.WithArchived(true).WithAutoArchiveDuration(ThreadArchiveDuration.OneHour),
            }
        )
        {
            await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () => f.ModifyAsync(thread, change));
        }

        // Nothing to change is accepted, and so is any change that unarchives it.
        await f.ModifyAsync(thread, options => options.Archived = true);
        var reopened = await f.ModifyAsync(thread, options => options.WithArchived(false).WithName("x"));
        Assert.Equal(("x", false), (reopened.Name, reopened.Metadata.Archived));
    }

    [Fact]
    [Parity(PatchKey)]
    public async Task ModifyChannel_Thread_AnInjectedEffectAnswersInItsPlace()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        using var rule = f.Discord.Rest.Intercept(PatchKey, RestEffect.Error(HttpStatusCode.BadGateway));

        var refused = await Assert.ThrowsAsync<RestException>(() => f.ModifyAsync(thread, options => options.Name = "x"));

        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Equal("topic", (await f.GetThreadAsync(thread)).Name);
    }
}
