using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The threads of the seed (ADR 0020, « API publique »), read through the real client.</summary>
public sealed class ThreadSeedTests
{
    [Fact]
    [Parity(GetKey)]
    public async Task Thread_Seeded_IsAPublicThreadOwnedByTheMemberWithNoRequestRecorded()
    {
        await using var f = ThreadTestContext.Create();

        var seeded = f.General.Thread("topic", f.Alice, id: 4242);

        Assert.Empty(f.Discord.Recorded.Requests);
        Assert.Equal(4242ul, seeded.Id);
        var thread = await f.GetThreadAsync(seeded.Id);
        Assert.IsType<PublicGuildThread>(thread);
        Assert.Equal(("topic", f.Alice, f.General.Id), (thread.Name, thread.OwnerId, thread.ParentId));
        Assert.Equal(1, thread.UserCount);
        Assert.Null(thread.CurrentUser);
        Assert.Equal((MessageType)18, Assert.Single(await f.MessagesAsync(f.General.Id)).Type);
    }

    [Fact]
    [Parity(GetKey)]
    public async Task Thread_SeededInAnAnnouncementChannel_IsAnAnnouncementThread()
    {
        await using var f = ThreadTestContext.Create();

        var seeded = f.News.Thread("topic", f.Alice);

        Assert.IsType<AnnouncementGuildThread>(await f.GetThreadAsync(seeded.Id));
    }

    [Fact]
    [Parity(GetKey)]
    public async Task PrivateThread_SeededWithSettings_ShowsThem()
    {
        await using var f = ThreadTestContext.Create();

        var seeded = f.General.PrivateThread(
            "staff",
            f.Alice,
            options: new SeededThreadOptions
            {
                AutoArchiveDuration = 60,
                Slowmode = 10,
                Invitable = false,
            }
        );

        var thread = Assert.IsType<PrivateGuildThread>(await f.GetThreadAsync(seeded.Id));
        Assert.Equal((ThreadArchiveDuration.OneHour, 10), (thread.Metadata.AutoArchiveDuration, thread.Slowmode));
        Assert.False(thread.Metadata.Invitable);
    }

    [Fact]
    [Parity(GetKey)]
    public async Task ThreadFromMessage_Seeded_TakesTheIdOfTheMessage()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);

        var seeded = f.General.ThreadFromMessage(origin, "follow up", f.Alice);

        Assert.Equal(origin, seeded.Id);
        Assert.Equal((MessageType)21, Assert.Single(await f.MessagesAsync(seeded.Id)).Type);
    }

    [Fact]
    [Parity(SendKey)]
    public async Task Gestures_Seeded_ActOnTheMessagesOfTheThread()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");

        var kept = thread.Message("v1", f.Alice);
        var removed = thread.Message("bye", f.Alice);
        thread.EditMessage(kept, "v2");
        thread.Reaction(kept, "👍", bob);
        thread.Reaction(kept, "🎉", bob);
        thread.RemoveReaction(kept, "🎉", bob);
        thread.Pin(kept, bob);
        thread.Typing(bob);
        thread.DeleteMessage(removed);

        var message = await f.Rest.GetMessageAsync(thread.Id, kept, cancellationToken: Ct);
        Assert.Equal(("v2", true), (message.Content, message.IsPinned));
        Assert.Equal("👍", Assert.Single(message.Reactions).Emoji.Name);
        Assert.DoesNotContain(await f.MessagesAsync(thread.Id), m => m.Id == removed);

        // Alice owns the thread; Bob joined it as the author of the system message of their pin, not by reacting or typing.
        Assert.Equal(2, (await f.GetThreadAsync(thread.Id)).UserCount);
    }

    [Fact]
    public async Task Thread_SeededBadArguments_ThrowBeforeAnythingIsWritten()
    {
        await using var f = ThreadTestContext.Create();

        Assert.Throws<ArgumentNullException>(() => f.General.Thread(null!, f.Alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.General.Thread(string.Empty, f.Alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.General.Thread(new string('a', 101), f.Alice));
        Assert.Throws<ArgumentOutOfRangeException>(() => f.General.Thread("t", f.Alice, id: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            f.General.Thread("t", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 61 })
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            f.General.Thread("t", f.Alice, options: new SeededThreadOptions { Slowmode = 21601 })
        );
        Assert.Throws<ArgumentException>(() => f.General.Thread("t", f.Alice, options: new SeededThreadOptions { Invitable = false }));

        Assert.Empty(await f.MessagesAsync(f.General.Id));
    }

    [Theory]
    [Parity(GetKey)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Thread_SeededArchivedOrLocked_ShowsIt(bool archived, bool locked)
    {
        await using var f = ThreadTestContext.Create();

        var seeded = f.General.Thread("topic", f.Alice, options: new SeededThreadOptions { Archived = archived, Locked = locked });

        var thread = await f.GetThreadAsync(seeded.Id);
        Assert.Equal((archived, locked), (thread.Metadata.Archived, thread.Metadata.Locked));
        Assert.Equal(Start, thread.Metadata.ArchiveTimestamp);
    }

    [Fact]
    [Parity(GetKey)]
    public async Task ArchiveAndUnarchive_Seeded_SetTheArchivalAndTheLockWithNoRequestRecorded()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);

        foreach (
            var (gesture, expected) in new (Action Gesture, (bool Archived, bool Locked) Expected)[]
            {
                (() => thread.Archive(), (true, false)),
                (() => thread.Archive(locked: true), (true, true)),
                (() => thread.Unarchive(locked: true), (false, true)),
                (() => thread.Unarchive(), (false, false)),
                (() => thread.Unarchive(locked: true), (false, true)),
            }
        )
        {
            var recorded = f.Discord.Recorded.Requests.Count;
            f.Clock.Advance(TimeSpan.FromMinutes(1));

            gesture();

            Assert.Equal(recorded, f.Discord.Recorded.Requests.Count);
            var metadata = (await f.GetThreadAsync(thread.Id)).Metadata;
            Assert.Equal(expected, (metadata.Archived, metadata.Locked));
        }
    }

    [Fact]
    public async Task ArchiveAndUnarchive_WithoutEffect_Throw()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var due = f.General.Thread("due", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 });

        Assert.Throws<InvalidOperationException>(() => thread.Unarchive());
        thread.Archive();
        Assert.Throws<InvalidOperationException>(() => thread.Archive());

        // A due thread is archived before the gesture, which then has nothing left to do.
        f.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Throws<InvalidOperationException>(() => due.Archive());
        Assert.True((await f.GetThreadAsync(due.Id)).Metadata.Archived);

        await f.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        Assert.Throws<InvalidOperationException>(() => thread.Unarchive());
    }

    [Fact]
    [Parity("50083")]
    public async Task Gestures_OnAnArchivedThread_AreRefusedButAMessageReopensIt()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var message = thread.Message("hello", f.Alice);
        thread.Archive(locked: true);

        Assert.Throws<InvalidOperationException>(() => thread.EditMessage(message, "new"));
        Assert.Throws<InvalidOperationException>(() => thread.Pin(message, f.Alice));
        Assert.Throws<InvalidOperationException>(() => thread.Reaction(message, "👍", f.Alice));

        thread.Message("back", f.Alice);

        var read = await f.GetThreadAsync(thread.Id);
        Assert.Equal((false, true), (read.Metadata.Archived, read.Metadata.Locked));
    }

    [Fact]
    public async Task Thread_SeededRefusedByTheState_ThrowsInvalidOperation()
    {
        await using var f = ThreadTestContext.Create();
        var origin = f.General.Message("look", f.Alice);
        f.General.ThreadFromMessage(origin, "once", f.Alice);

        Assert.Throws<InvalidOperationException>(() => f.General.ThreadFromMessage(origin, "twice", f.Alice));
        Assert.Throws<InvalidOperationException>(() => f.General.ThreadFromMessage(424242, "t", f.Alice));
        Assert.Throws<InvalidOperationException>(() => f.General.Thread("t", ownerId: 424242));
        Assert.Throws<InvalidOperationException>(() => f.News.PrivateThread("t", f.Alice));
        Assert.Throws<InvalidOperationException>(() => f.General.Thread("t", f.Alice, id: origin));
    }
}
