using Enx.NetCord.Testing.State;
using Enx.NetCord.Testing.Tests.Rest.Threads;
using NetCord;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.AuditLog.AuditLogTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;
using static Enx.NetCord.Testing.Tests.State.StateTestSupport;

namespace Enx.NetCord.Testing.Tests.Rest.AuditLog;

/// <summary>
/// The entries of the threads (M4-REST-08E): actions 110 to 112, the <c>threads</c> list of the read, and what writes none, the archival
/// by the clock first.
/// </summary>
public sealed class ThreadAuditLogTests
{
    private const string Modify = "PATCH /channels/{channel_id}";
    private const string Log = "GET /guilds/{guild_id}/audit-logs";

    [Fact]
    [Parity(CreateKey)]
    [Parity(Modify)]
    [Parity(DeleteKey)]
    public async Task CreateModifyDeleteThread_Bot_WritesEntriesWithItsFields()
    {
        await using var f = ThreadTestContext.Create();

        var thread = await f.Rest.CreateGuildThreadAsync(
            f.General.Id,
            new GuildThreadProperties("topic") { ChannelType = ChannelType.PublicGuildThread },
            Reason("new"),
            Ct
        );
        await f.Rest.ModifyGuildChannelAsync(
            thread.Id,
            o =>
            {
                o.Name = "renamed";
                o.Archived = true;
                o.Locked = true;
            },
            Reason("closed"),
            Ct
        );
        await f.Rest.DeleteChannelAsync(thread.Id, Reason("gone"), Ct);

        var log = await ReadLogAsync(f.Rest, f.Guild.Id);
        Assert.Equal([AuditLogEvent.ThreadCreate, AuditLogEvent.ThreadUpdate, AuditLogEvent.ThreadDelete], log.Select(e => e.ActionType));
        Assert.All(log, entry => Assert.Equal((f.Discord.ApplicationId, thread.Id), (entry.UserId!.Value, entry.TargetId!.Value)));
        Assert.Equal(["new", "closed", "gone"], log.Select(entry => entry.Reason));
        Assert.Equal(
            [
                "type: none -> 11",
                "flags: none -> 0",
                "name: none -> \"topic\"",
                $"parent_id: none -> \"{f.General.Id}\"",
                "rate_limit_per_user: none -> 0",
                $"owner_id: none -> \"{f.Discord.ApplicationId}\"",
                "archived: none -> false",
                "auto_archive_duration: none -> 1440",
                "locked: none -> false",
            ],
            ChangesOf(log[0])
        );
        Assert.Equal(["name: \"topic\" -> \"renamed\"", "archived: false -> true", "locked: false -> true"], ChangesOf(log[1]));
        Assert.Contains("name: \"renamed\" -> none", ChangesOf(log[2]));
        Assert.Contains("archived: true -> none", ChangesOf(log[2]));
    }

    [Fact]
    [Parity(CreateFromMessageKey)]
    [Parity(CreateKey)]
    public async Task CreateThread_FromAMessageOrPrivate_WritesOneEntryEach()
    {
        await using var f = ThreadTestContext.Create();
        var origin = (await f.SendAsync(f.General.Id)).Id;
        await f.SendAsync(f.General.Id);

        var fromMessage = await f.CreateThreadFromMessageAsync(origin);
        var secret = await f.CreateThreadAsync("secret", ChannelType.PrivateGuildThread);

        var log = await ReadLogAsync(f.Rest, f.Guild.Id);
        Assert.Equal([AuditLogEvent.ThreadCreate, AuditLogEvent.ThreadCreate], log.Select(entry => entry.ActionType));
        Assert.Equal([fromMessage.Id, secret.Id], log.Select(entry => entry.TargetId!.Value));
        Assert.Contains("type: none -> 12", ChangesOf(log[1]));
        Assert.Contains("invitable: none -> true", ChangesOf(log[1]));
    }

    [Fact]
    [Parity(CreateKey)]
    public async Task CreateForumPost_Bot_WritesAThreadEntryWithItsTags()
    {
        await using var f = ThreadTestContext.Create();
        var forum = f.Guild.ForumChannel("help");
        var tag = forum.Tag("bug");

        var post = await f.Rest.CreateForumGuildThreadAsync(
            forum.Id,
            new("broken", new() { Content = "it broke" }) { AppliedTags = [tag] },
            Reason("asked"),
            Ct
        );

        var entry = Assert.Single(await ReadLogAsync(f.Rest, f.Guild.Id));
        Assert.Equal((AuditLogEvent.ThreadCreate, post.Id, "asked"), (entry.ActionType, entry.TargetId!.Value, entry.Reason!));
        Assert.Contains($"applied_tags: none -> [\"{tag}\"]", ChangesOf(entry));
    }

    [Fact]
    [Parity(Log)]
    public async Task GetAuditLog_ThreadStillThere_IsListedAndArchivedWhenDue()
    {
        await using var f = ThreadTestContext.Create();
        var kept = await f.CreateThreadAsync("kept");
        var removed = await f.CreateThreadAsync("removed");
        await f.Rest.DeleteChannelAsync(removed.Id, cancellationToken: Ct);
        f.Clock.Advance(TimeSpan.FromDays(2));

        // The read is the first operation since the thread became due.
        var log = await ReadLogAsync(f.Rest, f.Guild.Id);

        var listed = Assert.Single(log[0].Data.Threads.Values);
        Assert.Equal((kept.Id, "kept"), (listed.Id, listed.Name));
        Assert.True(listed.Metadata.Archived);
        Assert.DoesNotContain(log, entry => entry.ActionType == AuditLogEvent.ThreadUpdate);
    }

    [Fact]
    [Parity(Log)]
    // VIEW_AUDIT_LOG alone decides what the list holds, not what the bot sees (hypothesis, UR-243).
    public async Task GetAuditLog_PrivateAndHiddenThreads_ListsEachOnceByAscendingId()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild(
            "Test",
            botPermissions: Permissions.ViewChannel
                | Permissions.ViewAuditLog
                | Permissions.CreatePublicThreads
                | Permissions.CreatePrivateThreads
                | Permissions.SendMessagesInThreads
        );
        var general = guild.TextChannel("general");
        var staff = guild.TextChannel("staff");
        using var rest = discord.CreateRestClient();
        Task<GuildThread> CreateAsync(ulong parentId, string name, ChannelType type) =>
            rest.CreateGuildThreadAsync(parentId, new GuildThreadProperties(name) { ChannelType = type }, cancellationToken: Ct);
        var first = await CreateAsync(general.Id, "first", ChannelType.PublicGuildThread);
        var secret = await CreateAsync(general.Id, "secret", ChannelType.PrivateGuildThread);
        var hidden = await CreateAsync(staff.Id, "hidden", ChannelType.PublicGuildThread);
        // The entry of the oldest thread is the newest one: the list follows the IDs of the threads, not the order of the entries.
        await rest.ModifyGuildChannelAsync(first.Id, o => o.Name = "renamed", cancellationToken: Ct);
        await rest.LeaveGuildThreadAsync(secret.Id, cancellationToken: Ct);
        staff.SetPermissionOverwrite(discord.ApplicationId, deny: Permissions.ViewChannel);
        await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(secret.Id, cancellationToken: Ct));
        await Assert.ThrowsAsync<RestException>(() => rest.GetChannelAsync(hidden.Id, cancellationToken: Ct));

        var log = await ReadLogAsync(rest, guild.Id);

        var listed = discord.Recorded.Requests[^1].ResponseBody!.Value.GetProperty("threads");
        Assert.Equal(
            [$"{first.Id}", $"{secret.Id}", $"{hidden.Id}"],
            listed.EnumerateArray().Select(thread => thread.GetProperty("id").GetString()!)
        );
        Assert.Equal(3, log[0].Data.Threads.Count);
    }

    [Fact]
    [Parity(Modify)]
    public async Task ModifyChannel_WhileAThreadIsDue_WritesTheEntryOfTheRequestOnly()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();
        // Subscribing runs the pass too: subscribe while nothing is due, so that the request is what archives the thread.
        using var subscription = f.Discord.State.SubscribeGateway();
        f.Clock.Advance(TimeSpan.FromDays(2));

        await f.Rest.ModifyGuildChannelAsync(f.General.Id, o => o.Name = "lobby", cancellationToken: Ct);

        // The request archived the thread, and the clock signs nothing.
        Assert.Contains(Drain(subscription), change => change is ThreadUpdated { Thread.Id: var id } && id == thread.Id);
        var log = await ReadLogAsync(f.Rest, f.Guild.Id);
        Assert.Equal([AuditLogEvent.ThreadCreate, AuditLogEvent.ChannelUpdate], log.Select(entry => entry.ActionType));
    }

    [Fact]
    [Parity(Modify)]
    [Parity(SendKey)]
    public async Task Thread_UnchangedPatchMembersMessagesAndParentDeletion_WriteNothingAboutIt()
    {
        await using var f = ThreadTestContext.Create();
        var thread = await f.CreateThreadAsync();

        await f.Rest.ModifyGuildChannelAsync(thread.Id, o => o.Name = "topic", cancellationToken: Ct);
        await f.Rest.AddGuildThreadUserAsync(thread.Id, f.Alice, cancellationToken: Ct);
        await f.Rest.DeleteGuildThreadUserAsync(thread.Id, f.Alice, cancellationToken: Ct);
        await f.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);
        f.Clock.Advance(TimeSpan.FromDays(2));
        await f.SendAsync(thread.Id);
        await f.Rest.DeleteChannelAsync(f.General.Id, cancellationToken: Ct);

        var log = await ReadLogAsync(f.Rest, f.Guild.Id);
        Assert.Equal([AuditLogEvent.ThreadCreate, AuditLogEvent.ChannelDelete], log.Select(entry => entry.ActionType));
        Assert.Empty(log[0].Data.Threads);
    }

    [Fact]
    public async Task SeedBuilders_ThreadAndPost_WriteNothing()
    {
        await using var f = ThreadTestContext.Create();

        var thread = f.General.Thread("seeded", f.Alice);
        f.Guild.ForumChannel("help").Post("title", "content", f.Alice);
        thread.Archive();

        Assert.Empty(await ReadLogAsync(f.Rest, f.Guild.Id));
    }
}
