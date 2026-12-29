using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The lazy archival of a thread, and what an archived or a locked thread refuses (ADR 0020, § 5).</summary>
public sealed class ThreadArchiveTests
{
    private const string PatchKey = "PATCH /channels/{channel_id}";
    private const string AddMemberKey = "PUT /channels/{channel_id}/thread-members/{user_id}";
    private static readonly ReactionEmojiProperties Thumb = new("👍");

    [Fact]
    [Parity(GetKey)]
    public async Task Thread_IsArchivedOnceItsDurationElapsedWithoutActivity()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 }).Id;

        f.Clock.Advance(TimeSpan.FromMinutes(30));
        await f.SendAsync(thread);
        f.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.False((await f.GetThreadAsync(thread)).Metadata.Archived);
        f.Clock.Advance(TimeSpan.FromMinutes(5));

        // archive_timestamp is when the thread was due, not when the fake noticed.
        var read = await f.GetThreadAsync(thread);
        Assert.True(read.Metadata.Archived);
        Assert.Equal(Start.AddMinutes(90), read.Metadata.ArchiveTimestamp);
    }

    [Fact]
    [Parity(GetKey)]
    public async Task Threads_ArchivedAtTheSameInstant_HaveStrictlyIncreasingArchiveTimestamps()
    {
        await using var f = ThreadTestContext.Create();
        var options = new SeededThreadOptions { AutoArchiveDuration = 60 };
        var first = f.General.Thread("first", f.Alice, options: options).Id;
        var second = f.General.Thread("second", f.Alice, options: options).Id;
        var elsewhere = f.News.Thread("elsewhere", f.Alice, options: options).Id;
        f.Clock.Advance(TimeSpan.FromHours(2));

        var due = Start.AddHours(1);
        Assert.Equal(due.AddSeconds(1), (await f.GetThreadAsync(second)).Metadata.ArchiveTimestamp);
        Assert.Equal(due, (await f.GetThreadAsync(first)).Metadata.ArchiveTimestamp);
        Assert.Equal(due, (await f.GetThreadAsync(elsewhere)).Metadata.ArchiveTimestamp);
    }

    [Theory]
    [Parity(SendKey)]
    [InlineData("bot")]
    [InlineData("seed")]
    public async Task SendMessage_InAnArchivedThread_UnarchivesIt(string sender)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 });
        f.Clock.Advance(TimeSpan.FromHours(3));

        if (sender == "bot")
        {
            await f.SendAsync(thread.Id);
        }
        else
        {
            thread.Message("back", f.Alice);
        }

        var read = await f.GetThreadAsync(thread.Id);
        Assert.False(read.Metadata.Archived);
        Assert.Equal(Start.AddHours(3), read.Metadata.ArchiveTimestamp);
        Assert.Equal(1, read.MessageCount);
    }

    [Fact]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity("PUT /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("50083")]
    public async Task ArchivedThread_TakesNoEditNorPinNorReaction()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        var message = (await f.SendAsync(thread)).Id;
        await f.ModifyAsync(thread, options => options.Archived = true);

        foreach (
            var call in new Func<Task>[]
            {
                () => f.Rest.ModifyMessageAsync(thread, message, options => options.Content = "new", cancellationToken: Ct),
                () => f.Rest.PinMessageAsync(thread, message, cancellationToken: Ct),
                () => f.Rest.UnpinMessageAsync(thread, message, cancellationToken: Ct),
                () => f.Rest.AddMessageReactionAsync(thread, message, Thumb, cancellationToken: Ct),
            }
        )
        {
            await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, call);
        }

        var unchanged = Assert.Single(await f.MessagesAsync(thread));
        Assert.Equal("hello", unchanged.Content);
        Assert.False(unchanged.IsPinned);
        Assert.Empty(unchanged.Reactions);
    }

    [Fact]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions/{emoji_name}/@me")]
    [Parity("POST /channels/{channel_id}/typing")]
    public async Task ArchivedThread_StillTakesDeletionsAndTyping_AndStaysArchived()
    {
        await using var f = ThreadTestContext.Create();
        var thread = (await f.CreateThreadAsync()).Id;
        var message = (await f.SendAsync(thread)).Id;
        await f.Rest.AddMessageReactionAsync(thread, message, Thumb, cancellationToken: Ct);
        await f.ModifyAsync(thread, options => options.Archived = true);

        await f.Rest.TriggerTypingAsync(thread, cancellationToken: Ct);
        await f.Rest.DeleteCurrentUserMessageReactionAsync(thread, message, Thumb, cancellationToken: Ct);
        await f.Rest.DeleteMessageAsync(thread, message, cancellationToken: Ct);

        Assert.True((await f.GetThreadAsync(thread)).Metadata.Archived);
        Assert.Empty(await f.MessagesAsync(thread));
    }

    [Fact]
    [Parity(SendKey)]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}")]
    [Parity("POST /channels/{channel_id}/messages/bulk-delete")]
    [Parity("DELETE /channels/{channel_id}/messages/{message_id}/reactions")]
    [Parity("160005")]
    public async Task ArchivedAndLockedThread_IsClosedWithoutManageThreads()
    {
        const Permissions Writer = PublicWriter | Permissions.AddReactions | Permissions.ManageMessages;
        await using var f = ThreadTestContext.CreatePlain(Writer | Permissions.ManageThreads);
        var thread = (await f.CreateThreadAsync()).Id;
        var first = (await f.SendAsync(thread)).Id;
        var second = (await f.SendAsync(thread)).Id;
        await f.Rest.AddMessageReactionAsync(thread, first, Thumb, cancellationToken: Ct);
        await f.ModifyAsync(thread, options => options.WithArchived(true).WithLocked(true));
        f.Grant(Writer);

        foreach (
            var call in new Func<Task>[]
            {
                () => f.SendAsync(thread),
                () => f.Rest.DeleteMessageAsync(thread, first, cancellationToken: Ct),
                () => f.Rest.DeleteMessagesAsync(thread, [first, second], cancellationToken: Ct),
                () => f.Rest.DeleteCurrentUserMessageReactionAsync(thread, first, Thumb, cancellationToken: Ct),
                () => f.Rest.DeleteAllMessageReactionsAsync(thread, first, cancellationToken: Ct),
                () => f.Rest.DeleteAllMessageReactionsForEmojiAsync(thread, first, Thumb, cancellationToken: Ct),
            }
        )
        {
            await AssertRefusedAsync(HttpStatusCode.Forbidden, 160005, call);
        }

        // An archived thread takes no reaction, whatever its lock.
        await AssertRefusedAsync(
            HttpStatusCode.BadRequest,
            50083,
            () => f.Rest.AddMessageReactionAsync(thread, second, Thumb, cancellationToken: Ct)
        );
        Assert.Equal(2, (await f.MessagesAsync(thread)).Count);
        Assert.True((await f.GetThreadAsync(thread)).Metadata.Archived);

        // With MANAGE_THREADS, a message opens it again, and it stays locked.
        f.Grant(Writer | Permissions.ManageThreads);
        await f.SendAsync(thread);
        var read = await f.GetThreadAsync(thread);
        Assert.Equal((false, true), (read.Metadata.Archived, read.Metadata.Locked));
    }

    [Fact]
    [Parity(SendKey)]
    [Parity("PATCH /channels/{channel_id}/messages/{message_id}")]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    [Parity(AddMemberKey)]
    [Parity("160005")]
    public async Task LockedActiveThread_TakesNoWriting_ButStillDeletionsAndReactions()
    {
        const Permissions Writer = PublicWriter | Permissions.AddReactions | Permissions.PinMessages;
        await using var f = ThreadTestContext.CreatePlain(Writer | Permissions.ManageThreads);
        var thread = (await f.CreateThreadAsync()).Id;
        var message = (await f.SendAsync(thread)).Id;
        await f.ModifyAsync(thread, options => options.Locked = true);
        f.Grant(Writer);

        foreach (
            var call in new Func<Task>[]
            {
                () => f.SendAsync(thread),
                () => f.Rest.ModifyMessageAsync(thread, message, options => options.Content = "new", cancellationToken: Ct),
                () => f.Rest.PinMessageAsync(thread, message, cancellationToken: Ct),
                () => f.Rest.UnpinMessageAsync(thread, message, cancellationToken: Ct),
                () => f.Rest.AddGuildThreadUserAsync(thread, f.Alice, cancellationToken: Ct),
            }
        )
        {
            await AssertRefusedAsync(HttpStatusCode.Forbidden, 160005, call);
        }

        await f.Rest.AddMessageReactionAsync(thread, message, Thumb, cancellationToken: Ct);
        await f.Rest.DeleteCurrentUserMessageReactionAsync(thread, message, Thumb, cancellationToken: Ct);
        await f.Rest.DeleteMessageAsync(thread, message, cancellationToken: Ct);
        Assert.Empty(await f.MessagesAsync(thread));
    }

    [Theory]
    [Parity(AddMemberKey)]
    [Parity("PUT /channels/{channel_id}/thread-members/@me")]
    [Parity("DELETE /channels/{channel_id}/thread-members/@me")]
    [Parity("DELETE /channels/{channel_id}/thread-members/{user_id}")]
    [InlineData("add")]
    [InlineData("remove")]
    [InlineData("join")]
    [InlineData("leave")]
    public async Task ArchivedThread_TakesMemberChangesAndStaysArchived(string gesture)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var other = f.Guild.Member("bob");
        if (gesture == "leave")
        {
            thread.AddMember(f.Discord.ApplicationId);
        }

        await f.ModifyAsync(thread.Id, options => options.Archived = true);

        await (
            gesture switch
            {
                "add" => f.Rest.AddGuildThreadUserAsync(thread.Id, other, cancellationToken: Ct),
                "remove" => f.Rest.DeleteGuildThreadUserAsync(thread.Id, f.Alice, cancellationToken: Ct),
                "join" => f.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct),
                _ => f.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct),
            }
        );

        Assert.True((await f.GetThreadAsync(thread.Id)).Metadata.Archived);
    }

    [Fact]
    [Parity(PatchKey)]
    [Parity("50083")]
    public async Task RefusedOperation_OnADueThread_StillArchivesIt()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 }).Id;
        f.Clock.Advance(TimeSpan.FromHours(2));

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50083, () => f.ModifyAsync(thread, options => options.Name = "x"));

        Assert.True((await f.GetThreadAsync(thread)).Metadata.Archived);
    }
}
