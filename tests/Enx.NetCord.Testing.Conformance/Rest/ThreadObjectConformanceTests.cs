using System.Net;
using System.Text.Json;
using Enx.NetCord.Testing.Conformance.Contract;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Rest;

/// <summary>
/// The thread object of every route that returns one, the thread lists and the thread members, read through the real NetCord
/// <see cref="RestClient"/> and checked against the OpenAPI contract and the fields <c>resources/channel.mdx</c> documents.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ThreadObjectConformanceTests
{
    private const string CreateKey = "POST /channels/{channel_id}/threads";
    private const string CreateFromMessageKey = "POST /channels/{channel_id}/messages/{message_id}/threads";
    private const string GetKey = "GET /channels/{channel_id}";
    private const string ModifyKey = "PATCH /channels/{channel_id}";
    private const string DeleteKey = "DELETE /channels/{channel_id}";
    private const string GetMemberKey = "GET /channels/{channel_id}/thread-members/{user_id}";
    private const string ListMembersKey = "GET /channels/{channel_id}/thread-members";
    private const string ActiveKey = "GET /guilds/{guild_id}/threads/active";
    private const string PublicArchivedKey = "GET /channels/{channel_id}/threads/archived/public";
    private const string PrivateArchivedKey = "GET /channels/{channel_id}/threads/archived/private";
    private const string GetMessageKey = "GET /channels/{channel_id}/messages/{message_id}";

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement LastResponse(FakeDiscord discord) => discord.Recorded.Requests[^1].ResponseBody!.Value;

    [Theory]
    [Parity(CreateKey)]
    [InlineData(false, ChannelType.PublicGuildThread, ChannelType.PublicGuildThread)]
    [InlineData(false, ChannelType.PrivateGuildThread, ChannelType.PrivateGuildThread)]
    [InlineData(true, null, ChannelType.AnnouncementGuildThread)]
    public async Task CreateGuildThreadAsync_WithoutMessage_ReturnsTheDocumentedThread(
        bool announcement,
        ChannelType? requested,
        ChannelType expected
    )
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = announcement ? guild.AnnouncementChannel("news") : guild.TextChannel("general");
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            parent.Id,
            new GuildThreadProperties("topic") { ChannelType = requested },
            cancellationToken: Ct
        );

        Assert.Equal(
            (ThreadType(expected), "topic", parent.Id, discord.ApplicationId),
            (thread.GetType(), thread.Name, thread.ParentId, thread.OwnerId)
        );
        Assert.Equal((0, 0), (thread.MessageCount, thread.TotalMessageSent));
        Assert.False(thread.Metadata.Archived);
        Assert.False(thread.Metadata.Locked);
        Assert.NotEqual(default, thread.Metadata.CreateTimestamp);
        Assert.Equal(expected is ChannelType.PrivateGuildThread ? true : null, thread.Metadata.Invitable);
        var wire = LastResponse(discord);
        ThreadShape.Thread(wire, thread.Id, expected, guild.Id, parent.Id);
        Assert.False(wire.TryGetProperty("message", out _)); // only a post has a nested message
        ContractAssert.Conforms(discord, CreateKey);
    }

    [Theory]
    [Parity(CreateFromMessageKey)]
    [InlineData(false, ChannelType.PublicGuildThread)]
    [InlineData(true, ChannelType.AnnouncementGuildThread)]
    public async Task CreateGuildThreadAsync_FromAMessage_SharesTheMessageIdAndTakesTheTypeOfTheParent(
        bool announcement,
        ChannelType expected
    )
    {
        // channel.mdx, « Start Thread from Message ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = announcement ? guild.AnnouncementChannel("news") : guild.TextChannel("general");
        var origin = parent.Message("look", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var thread = await rest.CreateGuildThreadAsync(
            parent.Id,
            origin,
            new GuildThreadFromMessageProperties("topic"),
            cancellationToken: Ct
        );

        Assert.Equal((ThreadType(expected), origin, parent.Id), (thread.GetType(), thread.Id, thread.ParentId));
        ThreadShape.Thread(LastResponse(discord), origin, expected, guild.Id, parent.Id);
        ContractAssert.Conforms(discord, CreateFromMessageKey);
    }

    [Theory]
    [Parity(GetKey)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task GetChannelAsync_Thread_HasTheThreadMemberOnlyWhenTheBotJoined(bool isPrivate, bool joined)
    {
        // channel.mdx, « Get Channel », and threads.mdx, « Syncing for the current user ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = isPrivate ? general.PrivateThread("topic", alice) : general.Thread("topic", alice);
        if (joined)
        {
            seeded.AddMember(discord.ApplicationId);
        }

        using var rest = discord.CreateRestClient();

        var thread = Assert.IsAssignableFrom<GuildThread>(await rest.GetChannelAsync(seeded.Id, cancellationToken: Ct));

        var type = isPrivate ? ChannelType.PrivateGuildThread : ChannelType.PublicGuildThread;
        var wire = LastResponse(discord);
        ThreadShape.Thread(wire, seeded.Id, type, guild.Id, general.Id);
        Assert.Equal(joined, wire.TryGetProperty("member", out var member));
        Assert.Equal(joined, thread.CurrentUser is not null);
        if (joined)
        {
            ThreadShape.Member(member, seeded.Id, discord.ApplicationId);
        }

        ContractAssert.Conforms(discord, GetKey);
    }

    [Theory]
    [Parity(ModifyKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifyGuildChannelAsync_ThreadArchivedAndLocked_ReturnsTheNewMetadata(bool isPrivate)
    {
        // threads.mdx, « Thread Fields »: archive_timestamp changes when the thread is archived or unarchived.
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = isPrivate ? general.PrivateThread("topic", alice) : general.Thread("topic", alice);
        var type = isPrivate ? ChannelType.PrivateGuildThread : ChannelType.PublicGuildThread;
        using var rest = discord.CreateRestClient();
        if (isPrivate)
        {
            var closed = Assert.IsAssignableFrom<GuildThread>(
                await rest.ModifyGuildChannelAsync(seeded.Id, options => options.Invitable = false, cancellationToken: Ct)
            );
            Assert.False(closed.Metadata.Invitable);
        }

        clock.Advance(TimeSpan.FromMinutes(5));
        var archived = Assert.IsAssignableFrom<GuildThread>(
            await rest.ModifyGuildChannelAsync(
                seeded.Id,
                options =>
                    options.WithName("renamed").WithArchived(true).WithLocked(true).WithAutoArchiveDuration(ThreadArchiveDuration.OneHour),
                cancellationToken: Ct
            )
        );

        Assert.Equal(("renamed", true, true), (archived.Name, archived.Metadata.Archived, archived.Metadata.Locked));
        Assert.Equal(ThreadArchiveDuration.OneHour, archived.Metadata.AutoArchiveDuration);
        Assert.Equal(Start.AddMinutes(5), archived.Metadata.ArchiveTimestamp);
        ThreadShape.Thread(LastResponse(discord), seeded.Id, type, guild.Id, general.Id);

        clock.Advance(TimeSpan.FromMinutes(5));
        var reopened = Assert.IsAssignableFrom<GuildThread>(
            await rest.ModifyGuildChannelAsync(seeded.Id, options => options.WithArchived(false).WithLocked(false), cancellationToken: Ct)
        );

        Assert.Equal((false, false), (reopened.Metadata.Archived, reopened.Metadata.Locked));
        Assert.Equal(Start.AddMinutes(10), reopened.Metadata.ArchiveTimestamp);
        ThreadShape.Thread(LastResponse(discord), seeded.Id, type, guild.Id, general.Id);
        ContractAssert.Conforms(discord, ModifyKey);
    }

    [Theory]
    [Parity(DeleteKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteChannelAsync_Thread_ReturnsTheDocumentedThread(bool isPrivate)
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var seeded = isPrivate ? general.PrivateThread("topic", alice) : general.Thread("topic", alice);
        var type = isPrivate ? ChannelType.PrivateGuildThread : ChannelType.PublicGuildThread;
        using var rest = discord.CreateRestClient();

        var deleted = await rest.DeleteChannelAsync(seeded.Id, cancellationToken: Ct);

        Assert.Equal((ThreadType(type), seeded.Id), (deleted.GetType(), deleted.Id));
        ThreadShape.Thread(LastResponse(discord), seeded.Id, type, guild.Id, general.Id);
        ContractAssert.Conforms(discord, DeleteKey);
    }

    [Theory]
    [Parity(GetMemberKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetGuildThreadUserAsync_WithMember_AddsTheGuildMemberOnlyWhenAsked(bool withMember)
    {
        // channel.mdx, « Thread Member Structure »: member only with with_member=true.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        thread.AddMember(bob);
        using var rest = discord.CreateRestClient();

        var user = await rest.GetGuildThreadUserAsync(thread.Id, bob, withMember, cancellationToken: Ct);

        Assert.Equal((bob, thread.Id), (user.Id, user.ThreadId));
        Assert.NotEqual(default, user.JoinTimestamp);
        var wire = LastResponse(discord);
        ThreadShape.Member(wire, thread.Id, bob);
        Assert.Equal(withMember, wire.TryGetProperty("member", out var member));
        if (withMember)
        {
            Assert.Equal(bob, Assert.IsType<GuildThreadUser>(user).GuildUser.Id);
            Assert.Equal(ThreadShape.Id(bob), member.GetProperty("user").GetProperty("id").GetString());
        }
        else
        {
            Assert.IsNotType<GuildThreadUser>(user);
        }

        ContractAssert.Conforms(discord, GetMemberKey);
    }

    [Fact]
    [Parity(GetMemberKey)]
    [Parity("10007")]
    public async Task GetGuildThreadUserAsync_NotInTheThread_Returns404WithTheDiscordErrorEnvelope()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var rest = discord.CreateRestClient();

        var exception = await Assert.ThrowsAsync<RestException>(() => rest.GetGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct));

        // Hypothesis, UR-205: the docs say « 404 » without a code.
        Assert.Equal((HttpStatusCode.NotFound, 10007), (exception.StatusCode, exception.Error!.Code));
        ContractAssert.Conforms(discord, GetMemberKey);
    }

    [Fact]
    [Parity(ListMembersKey)]
    public async Task GetGuildThreadUsersAsync_WithMember_PaginatesAndCarriesTheGuildMembers()
    {
        // channel.mdx, « List Thread Members »: paginated with with_member=true, by after and limit.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var carol = guild.Member("carol");
        var thread = guild.TextChannel("general").Thread("topic", alice);
        thread.AddMember(bob);
        thread.AddMember(carol);
        using var rest = discord.CreateRestClient();

        var users = new List<ThreadUser>();
        await foreach (
            var user in rest.GetGuildThreadUsersAsync(thread.Id, new() { WithGuildUsers = true, BatchSize = 2 }).WithCancellation(Ct)
        )
        {
            users.Add(user);
        }

        Assert.Equal(new[] { alice, bob, carol }.Order(), users.Select(static user => user.Id).Order());
        Assert.All(users, static user => Assert.Equal(user.Id, Assert.IsType<GuildThreadUser>(user).GuildUser.Id));
        var pages = discord.Recorded.Requests;
        Assert.Equal(2, pages.Count);
        Assert.Contains(pages[1].Query, static pair => pair.Key == "after");
        foreach (var member in pages.SelectMany(static page => page.ResponseBody!.Value.EnumerateArray()))
        {
            ThreadShape.Member(member, thread.Id, ulong.Parse(member.GetProperty("user_id").GetString()!));
            Assert.Equal(
                member.GetProperty("user_id").GetString(),
                member.GetProperty("member").GetProperty("user").GetProperty("id").GetString()
            );
        }

        ContractAssert.Conforms(discord, ListMembersKey);
    }

    [Fact]
    [Parity(ListMembersKey)]
    public async Task GetGuildThreadUsersAsync_WithoutMember_HasNoGuildMember()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", alice);
        thread.AddMember(bob);
        using var rest = discord.CreateRestClient();

        var users = new List<ThreadUser>();
        await foreach (var user in rest.GetGuildThreadUsersAsync(thread.Id).WithCancellation(Ct))
        {
            users.Add(user);
        }

        Assert.Equal(new[] { alice, bob }.Order(), users.Select(static user => user.Id).Order());
        Assert.All(LastResponse(discord).EnumerateArray().ToArray(), static member => Assert.False(member.TryGetProperty("member", out _)));
        ContractAssert.Conforms(discord, ListMembersKey);
    }

    [Fact]
    [Parity(ActiveKey)]
    public async Task GetActiveGuildThreadsAsync_ReturnsTheActiveThreadsAndTheMembersOfTheJoinedOnes()
    {
        // guild.mdx, « List Active Guild Threads »: public and private, by descending ID, one member per joined thread.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var open = general.Thread("open", alice);
        var staff = general.PrivateThread("staff", alice);
        staff.AddMember(discord.ApplicationId);
        var announcements = guild.AnnouncementChannel("news");
        var news = announcements.Thread("news", alice);
        general.Thread("archived", alice, options: new() { Archived = true });
        using var rest = discord.CreateRestClient();

        var threads = await rest.GetActiveGuildThreadsAsync(guild.Id, cancellationToken: Ct);

        Assert.Equal([news.Id, staff.Id, open.Id], threads.Select(static thread => thread.Id));
        Assert.Equal([staff.Id], threads.Where(static thread => thread.CurrentUser is not null).Select(static thread => thread.Id));
        var wire = LastResponse(discord);
        var items = wire.GetProperty("threads").EnumerateArray().ToArray();
        ThreadShape.Thread(items[0], news.Id, ChannelType.AnnouncementGuildThread, guild.Id, announcements.Id);
        ThreadShape.Thread(items[1], staff.Id, ChannelType.PrivateGuildThread, guild.Id, general.Id);
        ThreadShape.Thread(items[2], open.Id, ChannelType.PublicGuildThread, guild.Id, general.Id);
        ThreadShape.Member(Assert.Single(wire.GetProperty("members").EnumerateArray().ToArray()), staff.Id, discord.ApplicationId);
        ContractAssert.Conforms(discord, ActiveKey);
    }

    [Theory]
    [Parity(PublicArchivedKey)]
    [InlineData(false, ChannelType.PublicGuildThread)]
    [InlineData(true, ChannelType.AnnouncementGuildThread)]
    public async Task GetPublicArchivedGuildThreadsAsync_PaginatesByArchiveTimestampWithHasMore(bool announcement, ChannelType type)
    {
        // channel.mdx, « List Public Archived Threads »: archive_timestamp descending, members of the joined threads, has_more.
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var parent = announcement ? guild.AnnouncementChannel("news") : guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = parent.Thread("first", alice);
        var second = parent.Thread("second", alice);
        var third = parent.Thread("third", alice);
        first.AddMember(discord.ApplicationId);
        foreach (var thread in new[] { second, first, third })
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            thread.Archive();
        }

        using var rest = discord.CreateRestClient();

        var threads = new List<GuildThread>();
        await foreach (var thread in rest.GetPublicArchivedGuildThreadsAsync(parent.Id, new() { BatchSize = 2 }).WithCancellation(Ct))
        {
            threads.Add(thread);
        }

        Assert.Equal([third.Id, first.Id, second.Id], threads.Select(static thread => thread.Id));
        Assert.All(threads, static thread => Assert.True(thread.Metadata.Archived));
        Assert.Equal([first.Id], threads.Where(static thread => thread.CurrentUser is not null).Select(static thread => thread.Id));
        AssertPages(discord, type, guild.Id, parent.Id, first.Id);
        ContractAssert.Conforms(discord, PublicArchivedKey);
    }

    [Fact]
    [Parity(PrivateArchivedKey)]
    public async Task GetPrivateArchivedGuildThreadsAsync_PaginatesByArchiveTimestampWithHasMore()
    {
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var first = general.PrivateThread("first", alice);
        var second = general.PrivateThread("second", alice);
        var third = general.PrivateThread("third", alice);
        general.Thread("public", alice).Archive();
        first.AddMember(discord.ApplicationId);
        foreach (var thread in new[] { second, first, third })
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            thread.Archive();
        }

        using var rest = discord.CreateRestClient();

        var threads = new List<GuildThread>();
        await foreach (var thread in rest.GetPrivateArchivedGuildThreadsAsync(general.Id, new() { BatchSize = 2 }).WithCancellation(Ct))
        {
            threads.Add(thread);
        }

        // Only the private ones (« Returns archived threads in the channel that are of type PRIVATE_THREAD »).
        Assert.Equal([third.Id, first.Id, second.Id], threads.Select(static thread => thread.Id));
        Assert.All(threads, static thread => Assert.IsType<PrivateGuildThread>(thread));
        AssertPages(discord, ChannelType.PrivateGuildThread, guild.Id, general.Id, first.Id);
        ContractAssert.Conforms(discord, PrivateArchivedKey);
    }

    [Theory]
    [Parity(GetMessageKey)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetMessageAsync_WithAThread_EmbedsTheThreadAndTheMemberOfTheBot(bool joined)
    {
        // message.mdx, « Message Structure »: « the thread that was started from this message, includes thread member object ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var origin = general.Message("look", alice);
        var seeded = general.ThreadFromMessage(origin, "topic", alice);
        if (joined)
        {
            seeded.AddMember(discord.ApplicationId);
        }

        using var rest = discord.CreateRestClient();

        var message = await rest.GetMessageAsync(general.Id, origin, cancellationToken: Ct);

        Assert.Equal((origin, "topic"), (message.StartedThread!.Id, message.StartedThread.Name));
        Assert.Equal(joined, message.StartedThread.CurrentUser is not null);
        var thread = LastResponse(discord).GetProperty("thread");
        ThreadShape.Thread(thread, origin, ChannelType.PublicGuildThread, guild.Id, general.Id);
        Assert.Equal(joined, thread.TryGetProperty("member", out var member));
        if (joined)
        {
            ThreadShape.Member(member, origin, discord.ApplicationId);
        }

        ContractAssert.Conforms(discord, GetMessageKey);
    }

    /// <summary>Two pages: <c>has_more</c> then not, the member of the joined thread only, every thread in the documented shape.</summary>
    private static void AssertPages(FakeDiscord discord, ChannelType type, ulong guildId, ulong parentId, ulong joinedId)
    {
        var pages = discord.Recorded.Requests.Select(static request => request.ResponseBody!.Value).ToArray();
        Assert.Equal([true, false], pages.Select(static page => page.GetProperty("has_more").GetBoolean()));
        foreach (var page in pages)
        {
            foreach (var thread in page.GetProperty("threads").EnumerateArray())
            {
                ThreadShape.Thread(thread, ulong.Parse(thread.GetProperty("id").GetString()!), type, guildId, parentId);
            }
        }

        var members = pages.SelectMany(static page => page.GetProperty("members").EnumerateArray()).ToArray();
        ThreadShape.Member(Assert.Single(members), joinedId, discord.ApplicationId);
    }

    private static Type ThreadType(ChannelType type) =>
        type switch
        {
            ChannelType.PublicGuildThread => typeof(PublicGuildThread),
            ChannelType.PrivateGuildThread => typeof(PrivateGuildThread),
            _ => typeof(AnnouncementGuildThread),
        };
}
