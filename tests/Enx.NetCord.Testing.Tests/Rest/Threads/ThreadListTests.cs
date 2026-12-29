using System.Net;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The lists of threads: the active ones of a guild, the archived ones of a channel (ADR 0020, § 5).</summary>
public sealed class ThreadListTests
{
    private const string ActiveKey = "GET /guilds/{guild_id}/threads/active";
    private const string PublicKey = "GET /channels/{channel_id}/threads/archived/public";
    private const string PrivateKey = "GET /channels/{channel_id}/threads/archived/private";

    [Fact]
    [Parity(ActiveKey)]
    public async Task GetActiveGuildThreads_ListsTheActiveThreadsByDescendingIdWithTheBotsMemberships()
    {
        await using var f = ThreadTestContext.Create();
        var joined = (await f.CreateThreadAsync("joined")).Id;
        var other = f.News.Thread("other", f.Alice).Id;
        var archived = (await f.CreateThreadAsync("archived")).Id;
        await f.ModifyAsync(archived, options => options.Archived = true);
        f.General.Thread("due", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 });
        f.Clock.Advance(TimeSpan.FromHours(2));

        var threads = await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct);

        Assert.Equal([other, joined], threads.Select(thread => thread.Id));
        Assert.Null(threads[0].CurrentUser);
        Assert.NotNull(threads[1].CurrentUser);
    }

    [Fact]
    [Parity(ActiveKey)]
    public async Task GetActiveGuildThreads_LeavesOutTheThreadsTheBotDoesNotSee()
    {
        await using var f = ThreadTestContext.CreatePlain(Permissions.ViewChannel);
        var seen = f.General.Thread("seen", f.Alice).Id;
        var secret = f.General.PrivateThread("secret", f.Alice);

        Assert.Equal([seen], (await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct)).Select(t => t.Id));

        secret.AddMember(f.Discord.ApplicationId);
        Assert.Equal(
            [secret.Id, seen],
            (await f.Rest.GetActiveGuildThreadsAsync(f.Guild.Id, cancellationToken: Ct)).Select(t => t.Id)
        );
    }

    [Fact]
    [Parity(ActiveKey)]
    [Parity("10004")]
    [Parity("50001")]
    public async Task GetActiveGuildThreads_UnknownGuildOrGuildWithoutTheBot_IsRefused()
    {
        await using var f = ThreadTestContext.Create();
        var outside = f.Discord.Seed.Guild("Other", withBot: false);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10004, () => f.Rest.GetActiveGuildThreadsAsync(999, cancellationToken: Ct));
        await NoAccess(() => f.Rest.GetActiveGuildThreadsAsync(outside.Id, cancellationToken: Ct));
    }

    [Theory]
    [Parity(PublicKey)]
    [Parity(PrivateKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetArchivedThreads_PagesEveryThreadMostRecentlyArchivedFirst(bool isPrivate)
    {
        await using var f = ThreadTestContext.Create();
        var options = new SeededThreadOptions { AutoArchiveDuration = 60 };
        var expected = new List<ulong>();
        for (var i = 0; i < 5; i++)
        {
            var thread = isPrivate
                ? f.General.PrivateThread($"t{i}", f.Alice, options: options)
                : f.General.Thread($"t{i}", f.Alice, options: options);
            expected.Add(thread.Id);
        }

        // One of the other kind, and one still active: neither is listed.
        _ = isPrivate ? f.General.Thread("other", f.Alice, options: options) : f.General.PrivateThread("other", f.Alice, options: options);
        f.Clock.Advance(TimeSpan.FromHours(2));
        f.General.Thread("active", f.Alice);
        expected.Reverse();

        // The five were due at the same instant with a frozen clock; NetCord pages by archive_timestamp written to the second.
        var pagination = new PaginationProperties<DateTimeOffset> { BatchSize = 2 };
        var listed = new List<ulong>();
        var threads = isPrivate
            ? f.Rest.GetPrivateArchivedGuildThreadsAsync(f.General.Id, pagination)
            : f.Rest.GetPublicArchivedGuildThreadsAsync(f.General.Id, pagination);
        await foreach (var thread in threads.WithCancellation(Ct))
        {
            Assert.True(thread.Metadata.Archived);
            listed.Add(thread.Id);
        }

        Assert.Equal(expected, listed);
    }

    [Fact]
    [Parity(PublicKey)]
    public async Task GetArchivedThreads_AFullPageOfTheDefaultSize_EndsTheIteration()
    {
        await using var f = ThreadTestContext.Create();
        var options = new SeededThreadOptions { AutoArchiveDuration = 60 };
        for (var i = 0; i < 100; i++)
        {
            f.General.Thread($"t{i}", f.Alice, options: options);
        }

        f.Clock.Advance(TimeSpan.FromHours(2));
        var count = 0;
        await foreach (var _ in f.Rest.GetPublicArchivedGuildThreadsAsync(f.General.Id).WithCancellation(Ct))
        {
            count++;
        }

        Assert.Equal(100, count);
    }

    [Fact]
    [Parity(PublicKey)]
    public async Task GetArchivedThreads_ReturnsHasMoreTheBotsMembershipsAndTheDefaultPage()
    {
        await using var f = ThreadTestContext.Create();
        var ids = new List<ulong>();
        for (var i = 0; i < 51; i++)
        {
            ids.Add(f.General.Thread($"t{i}", f.Alice, options: new SeededThreadOptions { AutoArchiveDuration = 60 }).Id);
        }

        var joined = (await f.CreateThreadAsync("joined")).Id;
        await f.ModifyAsync(joined, options => options.Archived = true);
        f.Clock.Advance(TimeSpan.FromHours(2));

        await f.Rest.SendRequestAsync(HttpMethod.Get, $"/channels/{f.General.Id}/threads/archived/public", cancellationToken: Ct);

        var response = f.LastResponse();
        Assert.Equal(50, response.GetProperty("threads").GetArrayLength());
        Assert.True(response.GetProperty("has_more").GetBoolean());
        // The bot's thread was archived first, before the others were due: it is on the second page.
        Assert.Equal(0, response.GetProperty("members").GetArrayLength());

        await f.Rest.SendRequestAsync(
            HttpMethod.Get,
            $"/channels/{f.General.Id}/threads/archived/public",
            $"?limit=100&before={Start.AddMinutes(30):yyyy-MM-ddTHH:mm:ss}",
            cancellationToken: Ct
        );
        response = f.LastResponse();
        Assert.Equal(joined.ToString(), Assert.Single(response.GetProperty("threads").EnumerateArray()).GetProperty("id").GetString());
        Assert.Equal(joined.ToString(), Assert.Single(response.GetProperty("members").EnumerateArray()).GetProperty("id").GetString());
        Assert.False(response.GetProperty("has_more").GetBoolean());
    }

    /// <summary>
    /// NetCord's "joined" list asks this route, not <c>…/users/@me/threads/archived/private</c>, with a thread ID as <c>before</c>: the fake
    /// answers as the route does, every private archived thread, then refuses the cursor of the second page.
    /// </summary>
    [Fact]
    [Parity(PrivateKey)]
    public async Task GetJoinedPrivateArchivedThreads_ReachesThePrivateList_WhoseCursorIsADate()
    {
        await using var f = ThreadTestContext.Create();
        for (var i = 0; i < 3; i++)
        {
            f.General.PrivateThread($"t{i}", f.Alice, options: new SeededThreadOptions { Archived = true });
        }

        var listed = 0;
        await AssertRefusedAsync(
            HttpStatusCode.BadRequest,
            50035,
            async () =>
            {
                var pagination = new PaginationProperties<ulong> { BatchSize = 2 };
                await foreach (var _ in f.Rest.GetJoinedPrivateArchivedGuildThreadsAsync(f.General.Id, pagination).WithCancellation(Ct))
                {
                    listed++;
                }
            }
        );

        Assert.Equal(2, listed);
    }

    [Theory]
    [Parity(PublicKey)]
    [Parity(PrivateKey)]
    [Parity("50035")]
    [InlineData("public", "?limit=1", "limit")]
    [InlineData("public", "?limit=101", "limit")]
    [InlineData("private", "?before=123456789", "before")]
    public async Task GetArchivedThreads_InvalidQuery_Returns50035(string kind, string query, string field)
    {
        await using var f = ThreadTestContext.Create();

        await AssertRefusedAsync(
            HttpStatusCode.BadRequest,
            50035,
            () =>
                f.Rest.SendRequestAsync(HttpMethod.Get, $"/channels/{f.General.Id}/threads/archived/{kind}", query, cancellationToken: Ct)
        );
        Assert.True(f.LastResponse().GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    [Parity(PublicKey)]
    [Parity("10003")]
    [Parity("50024")]
    public async Task GetArchivedThreads_UnknownChannelOrChannelWithoutThreads_IsRefused()
    {
        await using var f = ThreadTestContext.Create();
        var voice = f.Guild.VoiceChannel("voice");
        var thread = f.General.Thread("topic", f.Alice);

        Task List(ulong id) =>
            f.Rest.SendRequestAsync(HttpMethod.Get, $"/channels/{id}/threads/archived/public", cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => List(999));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () => List(voice.Id));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () => List(thread.Id));
    }

    [Fact]
    [Parity(PublicKey)]
    [Parity(PrivateKey)]
    [Parity("50013")]
    public async Task GetArchivedThreads_TakesReadMessageHistory_AndManageThreadsForThePrivateOnes()
    {
        await using var f = ThreadTestContext.CreatePlain(Permissions.ViewChannel);
        Task List(string kind) =>
            f.Rest.SendRequestAsync(HttpMethod.Get, $"/channels/{f.General.Id}/threads/archived/{kind}", cancellationToken: Ct);

        await Missing(() => List("public"));
        await Missing(() => List("private"));

        f.Grant(Permissions.ViewChannel | Permissions.ReadMessageHistory);
        await List("public");
        await Missing(() => List("private"));

        f.Grant(Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.ManageThreads);
        await List("private");
    }
}
