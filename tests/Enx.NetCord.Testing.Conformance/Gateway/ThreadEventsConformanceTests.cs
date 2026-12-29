using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;

namespace Enx.NetCord.Testing.Conformance.Gateway;

/// <summary>
/// The thread events received by the real NetCord <see cref="GatewayClient"/>, their <c>d</c> checked against
/// <c>events/gateway-events.mdx</c> and <c>topics/threads.mdx</c>, and the channel object inside them against the <c>ThreadResponse</c> schema.
/// The order of the events is asserted only where the docs give it. Every thread here is one the bot sees.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class ThreadEventsConformanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A guard, not a delay: a barrier of the fake that never completes fails the test instead of blocking it.
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, bool guildMembers = true)
    {
        var intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | (guildMembers ? GatewayIntents.GuildUsers : 0);
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct).WaitAsync(Guard, Ct);
        return client;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct).WaitAsync(Guard, Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(static frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static string[] Events(IEnumerable<RecordedGatewayFrame> frames) => [.. frames.Select(static frame => frame.EventName!)];

    private static JsonElement DataOf(IEnumerable<RecordedGatewayFrame> frames, string eventName) =>
        Assert.Single(frames, frame => frame.EventName == eventName).Data!.Value;

    private static string[] Ids(JsonElement array) => [.. array.EnumerateArray().Select(static id => id.GetString()!)];

    /// <summary>The channel object of an event: the documented fields, then the schema once the Gateway-only fields are set aside.</summary>
    private static void AssertThreadObject(
        JsonElement data,
        ulong id,
        ChannelType type,
        ulong guildId,
        ulong parentId,
        params string[] gatewayFields
    )
    {
        ThreadShape.Thread(data, id, type, guildId, parentId);
        var channel = JsonObject.Create(data)!;
        foreach (var field in gatewayFields)
        {
            channel.Remove(field);
        }

        using var document = JsonDocument.Parse(channel.ToJsonString());
        ThreadShape.Conforms(document.RootElement, "ThreadResponse");
    }

    [Theory]
    [Parity("THREAD_CREATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadCreate_NewThreadOfSomeoneElse_IsNewlyCreatedWithoutMember(bool announcement)
    {
        // gateway-events.mdx, « Thread Create »: the channel object, with newly_created when a thread is created.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var parent = announcement ? guild.AnnouncementChannel("news") : guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        var created = new ConcurrentQueue<GuildThreadCreateEventArgs>();
        client.GuildThreadCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };
        SeededThread thread = null!;

        var frames = await FramesOfAsync(discord, () => thread = parent.Thread("topic", alice));

        var type = announcement ? ChannelType.AnnouncementGuildThread : ChannelType.PublicGuildThread;
        var data = DataOf(frames, "THREAD_CREATE");
        AssertThreadObject(data, thread.Id, type, guild.Id, parent.Id, "newly_created");
        Assert.True(data.GetProperty("newly_created").GetBoolean());
        Assert.False(data.TryGetProperty("member", out _)); // threads.mdx: a member only for a thread the current user is in
        var args = Assert.Single(created);
        Assert.True(args.NewlyCreated);
        Assert.Equal((thread.Id, parent.Id, "topic"), (args.Thread.Id, args.Thread.ParentId, args.Thread.Name));
    }

    [Fact]
    [Parity("THREAD_CREATE")]
    [Parity("MESSAGE_UPDATE")]
    public async Task ThreadCreate_FromAMessage_ComesWithTheMessageUpdatedWithItsThread()
    {
        // channel.mdx, « Start Thread from Message »: « Fires a Thread Create and a Message Update ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var origin = general.Message("look", guild.Member("alice"));
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.CreateGuildThreadAsync(general.Id, origin, new GuildThreadFromMessageProperties("topic"), cancellationToken: Ct)
        );

        var data = DataOf(frames, "THREAD_CREATE");
        AssertThreadObject(data, origin, ChannelType.PublicGuildThread, guild.Id, general.Id, "newly_created");
        ThreadShape.Member(data.GetProperty("member"), origin, discord.ApplicationId);
        Assert.True(data.GetProperty("newly_created").GetBoolean());
        var message = DataOf(frames, "MESSAGE_UPDATE");
        Assert.Equal(ThreadShape.Id(origin), message.GetProperty("id").GetString());
        ThreadShape.Thread(message.GetProperty("thread"), origin, ChannelType.PublicGuildThread, guild.Id, general.Id);
    }

    [Fact]
    [Parity("THREAD_CREATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task ThreadCreate_OfAPost_ComesWithItsMessageAndNoChannelUpdate()
    {
        // channel.mdx, « Start Thread in Forum or Media Channel »: Thread Create and Message Create.
        // topics/threads.mdx: no CHANNEL_UPDATE when last_message_id of the forum changes.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        using var client = await StartAsync(discord);
        ForumGuildThread post = null!;

        var frames = await FramesOfAsync(discord, async () =>
            post = await client.Rest.CreateForumGuildThreadAsync(
                forum.Id,
                new ForumGuildThreadProperties("broken", "body") { AppliedTags = [tag] },
                cancellationToken: Ct
            )
        );

        var data = DataOf(frames, "THREAD_CREATE");
        AssertThreadObject(data, post.Id, ChannelType.PublicGuildThread, guild.Id, forum.Id, "newly_created");
        ThreadShape.Member(data.GetProperty("member"), post.Id, discord.ApplicationId);
        Assert.True(data.GetProperty("newly_created").GetBoolean());
        Assert.Equal([ThreadShape.Id(tag)], Ids(data.GetProperty("applied_tags")));
        var message = DataOf(frames, "MESSAGE_CREATE");
        Assert.Equal(
            (ThreadShape.Id(post.Id), ThreadShape.Id(post.Id)),
            (message.GetProperty("id").GetString(), message.GetProperty("channel_id").GetString())
        );
        Assert.DoesNotContain("CHANNEL_UPDATE", Events(frames));
    }

    [Fact]
    [Parity("THREAD_CREATE")]
    [Parity("THREAD_MEMBERS_UPDATE")]
    public async Task ThreadCreate_BotAddedToAPrivateThread_CarriesItsMember()
    {
        // gateway-events.mdx, « Thread Create »: « When being added to an existing private thread, includes a thread member object ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var thread = general.PrivateThread("staff", guild.Member("alice"));
        using var client = await StartAsync(discord);
        var created = new ConcurrentQueue<GuildThreadCreateEventArgs>();
        client.GuildThreadCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };

        var frames = await FramesOfAsync(discord, () => thread.AddMember(discord.ApplicationId));

        var data = DataOf(frames, "THREAD_CREATE");
        AssertThreadObject(data, thread.Id, ChannelType.PrivateGuildThread, guild.Id, general.Id);
        Assert.False(data.TryGetProperty("newly_created", out _));
        ThreadShape.Member(data.GetProperty("member"), thread.Id, discord.ApplicationId);
        var args = Assert.Single(created);
        Assert.False(args.NewlyCreated);
        Assert.NotNull(args.Thread.CurrentUser);
        Assert.Contains("THREAD_MEMBERS_UPDATE", Events(frames));
    }

    [Fact]
    [Parity("THREAD_CREATE")]
    [Parity("THREAD_MEMBERS_UPDATE")]
    public async Task JoinThread_ByTheBot_FiresBothEvents()
    {
        // channel.mdx, « Join Thread »: « Fires a Thread Members Update and a Thread Create ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => client.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct));

        Assert.Equal(["THREAD_CREATE", "THREAD_MEMBERS_UPDATE"], Events(frames).Order(StringComparer.Ordinal));
        ThreadShape.Member(DataOf(frames, "THREAD_CREATE").GetProperty("member"), thread.Id, discord.ApplicationId);
    }

    [Theory]
    [Parity("THREAD_UPDATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadUpdate_ArchivedAndLocked_IsTheChannelObject(bool post)
    {
        // gateway-events.mdx, « Thread Update »: the channel object.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var tag = forum.Tag("bug");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = post ? forum.Post("t", "body", alice) : general.Thread("t", alice);
        var parentId = post ? forum.Id : general.Id;
        using var client = await StartAsync(discord);
        var updated = new ConcurrentQueue<GuildThread>();
        client.GuildThreadUpdate += args =>
        {
            updated.Enqueue(args);
            return default;
        };

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.ModifyGuildChannelAsync(
                thread.Id,
                options =>
                {
                    options.WithName("renamed").WithArchived(true).WithLocked(true);
                    if (post)
                    {
                        options.AppliedTags = [tag];
                    }
                },
                cancellationToken: Ct
            )
        );

        var data = DataOf(frames, "THREAD_UPDATE");
        AssertThreadObject(data, thread.Id, ChannelType.PublicGuildThread, guild.Id, parentId);
        Assert.Equal("renamed", data.GetProperty("name").GetString());
        var metadata = data.GetProperty("thread_metadata");
        Assert.Equal((true, true), (metadata.GetProperty("archived").GetBoolean(), metadata.GetProperty("locked").GetBoolean()));
        if (post)
        {
            Assert.Equal([ThreadShape.Id(tag)], Ids(data.GetProperty("applied_tags")));
        }

        var received = Assert.Single(updated);
        Assert.Equal((thread.Id, "renamed", true), (received.Id, received.Name, received.Metadata.Archived));
    }

    [Fact]
    [Parity("THREAD_UPDATE")]
    [Parity("MESSAGE_CREATE")]
    public async Task ThreadUpdate_MessageInAnActiveThread_IsNotSent()
    {
        // gateway-events.mdx, « Thread Update »: « This is not sent when the field last_message_id is altered ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var thread = guild.TextChannel("general").Thread("topic", alice);
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => thread.Message("hello", alice));

        Assert.Contains("MESSAGE_CREATE", Events(frames));
        Assert.DoesNotContain("THREAD_UPDATE", Events(frames));
    }

    [Fact]
    [Parity("THREAD_UPDATE")]
    [Parity("THREAD_MEMBER_UPDATE")]
    public async Task Unarchive_SendsThreadUpdateThenTheMemberOfTheBot()
    {
        // topics/threads.mdx, « Unarchiving a Thread »: the two events in this order. gateway-events.mdx, « Thread Member Update »: the thread
        // member object with guild_id.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        thread.AddMember(discord.ApplicationId);
        thread.Archive();
        using var client = await StartAsync(discord);
        var mine = new ConcurrentQueue<GuildThreadUserUpdateEventArgs>();
        client.GuildThreadUserUpdate += args =>
        {
            mine.Enqueue(args);
            return default;
        };

        var frames = await FramesOfAsync(discord, () => thread.Unarchive());

        Assert.Equal(["THREAD_UPDATE", "THREAD_MEMBER_UPDATE"], Events(frames));
        var member = DataOf(frames, "THREAD_MEMBER_UPDATE");
        Assert.Equal(["flags", "guild_id", "id", "join_timestamp", "user_id"], ThreadShape.Names(member).Order(StringComparer.Ordinal));
        ThreadShape.Member(member, thread.Id, discord.ApplicationId);
        Assert.Equal(ThreadShape.Id(guild.Id), member.GetProperty("guild_id").GetString());
        var args = Assert.Single(mine);
        Assert.Equal((guild.Id, thread.Id, discord.ApplicationId), (args.GuildId, args.User.ThreadId, args.User.Id));
    }

    [Theory]
    [Parity("THREAD_DELETE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ThreadDelete_HasOnlyTheFourDocumentedFields(bool post)
    {
        // gateway-events.mdx, « Thread Delete »: « containing just the id, guild_id, parent_id, and type fields ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var forum = guild.ForumChannel("support");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = post ? forum.Post("t", "body", alice) : general.Thread("t", alice);
        var parentId = post ? forum.Id : general.Id;
        using var client = await StartAsync(discord);
        var deleted = new ConcurrentQueue<GuildThreadDeleteEventArgs>();
        client.GuildThreadDelete += args =>
        {
            deleted.Enqueue(args);
            return default;
        };

        // channel.mdx, « Deleting a channel »: Thread Delete, not Channel Delete, for a thread.
        var frames = await FramesOfAsync(discord, () => client.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct));

        Assert.DoesNotContain("CHANNEL_DELETE", Events(frames));
        var data = DataOf(frames, "THREAD_DELETE");
        Assert.Equal(["guild_id", "id", "parent_id", "type"], ThreadShape.Names(data).Order(StringComparer.Ordinal));
        Assert.Equal(
            (ThreadShape.Id(thread.Id), ThreadShape.Id(guild.Id), ThreadShape.Id(parentId), (int)ChannelType.PublicGuildThread),
            (
                data.GetProperty("id").GetString(),
                data.GetProperty("guild_id").GetString(),
                data.GetProperty("parent_id").GetString(),
                data.GetProperty("type").GetInt32()
            )
        );
        var args = Assert.Single(deleted);
        Assert.Equal((thread.Id, guild.Id, parentId), (args.ThreadId, args.GuildId, args.ThreadParentId));
    }

    [Fact]
    [Parity("THREAD_MEMBERS_UPDATE")]
    public async Task ThreadMembersUpdate_AnotherUserAddedThenRemoved_HasTheDocumentedFields()
    {
        // gateway-events.mdx, « Thread Members Update »: added members carry their guild member and a nullable presence.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord);
        var updates = new ConcurrentQueue<GuildThreadUsersUpdateEventArgs>();
        client.GuildThreadUsersUpdate += args =>
        {
            updates.Enqueue(args);
            return default;
        };

        var added = DataOf(
            await FramesOfAsync(discord, () => client.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct)),
            "THREAD_MEMBERS_UPDATE"
        );
        var removed = DataOf(
            await FramesOfAsync(discord, () => client.Rest.DeleteGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct)),
            "THREAD_MEMBERS_UPDATE"
        );

        // Hypothesis, UR-205: an empty list is omitted (here removed_member_ids, below added_members).
        Assert.Equal(["added_members", "guild_id", "id", "member_count"], ThreadShape.Names(added).Order(StringComparer.Ordinal));
        Assert.Equal(
            (ThreadShape.Id(thread.Id), ThreadShape.Id(guild.Id), 2),
            (added.GetProperty("id").GetString(), added.GetProperty("guild_id").GetString(), added.GetProperty("member_count").GetInt32())
        );
        var member = Assert.Single(added.GetProperty("added_members").EnumerateArray().ToArray());
        Assert.Equal(
            ["flags", "id", "join_timestamp", "member", "presence", "user_id"],
            ThreadShape.Names(member).Order(StringComparer.Ordinal)
        );
        ThreadShape.Member(member, thread.Id, bob);
        ThreadShape.Conforms(member.GetProperty("member"), "GuildMemberResponse");
        Assert.Equal(ThreadShape.Id(bob), member.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
        // Hypothesis, UR-205: the fake always sends null, whatever the presence of the member (nullable in the docs).
        Assert.Equal(JsonValueKind.Null, member.GetProperty("presence").ValueKind);

        // Hypothesis, UR-205: added_members is omitted when empty.
        Assert.Equal(["guild_id", "id", "member_count", "removed_member_ids"], ThreadShape.Names(removed).Order(StringComparer.Ordinal));
        Assert.Equal([ThreadShape.Id(bob)], Ids(removed.GetProperty("removed_member_ids")));
        Assert.Equal(1, removed.GetProperty("member_count").GetInt32());

        Assert.Equal(2, updates.Count);
        Assert.Equal(bob, Assert.Single(updates.First().AddedUsers!).GuildUser.Id);
        Assert.Equal([bob], updates.Last().RemovedUserIds);
    }

    [Fact]
    [Parity("THREAD_MEMBERS_UPDATE")]
    public async Task ThreadMembersUpdate_MoreThanFiftyMembers_CapsTheMemberCount()
    {
        // gateway-events.mdx, « Thread Members Update »: member_count is capped at 50.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        for (var i = 0; i < 49; i++)
        {
            thread.AddMember(guild.Member($"member-{i}"));
        }

        var last = guild.Member("fifty-first");
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => thread.AddMember(last));

        Assert.Equal(50, DataOf(frames, "THREAD_MEMBERS_UPDATE").GetProperty("member_count").GetInt32());
    }

    [Fact]
    [Parity("THREAD_MEMBERS_UPDATE")]
    [Parity("intents-filter")]
    public async Task ThreadMembersUpdate_WithoutGuildMembers_OnlyConcernsTheCurrentUser()
    {
        // gateway-events.mdx and threads.mdx, « Syncing for the current user ».
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord, guildMembers: false);

        var other = await FramesOfAsync(discord, () => thread.AddMember(bob));
        var joined = await FramesOfAsync(discord, () => thread.AddMember(discord.ApplicationId));
        var left = await FramesOfAsync(discord, () => thread.RemoveMember(discord.ApplicationId));

        Assert.DoesNotContain("THREAD_MEMBERS_UPDATE", Events(other));
        Assert.Contains("THREAD_MEMBERS_UPDATE", Events(joined));
        Assert.Equal([ThreadShape.Id(discord.ApplicationId)], Ids(DataOf(left, "THREAD_MEMBERS_UPDATE").GetProperty("removed_member_ids")));
    }

    [Fact]
    [Parity("GUILD_CREATE")]
    public async Task GuildCreate_ListsTheActiveThreadsWithTheMembershipOfTheBot()
    {
        // gateway-events.mdx, « Guild Create »: all active threads the current user has permission to view. channel.mdx, « Thread Member
        // Structure »: id and user_id are omitted on the member of each thread. The bot of the seed is an administrator: it sees them all.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var forum = guild.ForumChannel("support");
        var alice = guild.Member("alice");
        var joined = general.Thread("joined", alice);
        joined.AddMember(discord.ApplicationId);
        var plain = general.Thread("plain", alice);
        var staff = general.PrivateThread("staff", alice);
        var post = forum.Post("post", "body", alice);
        general.Thread("archived", alice, options: new() { Archived = true });

        using var client = await StartAsync(discord);
        await discord.Gateway.FlushAsync(Ct);

        var threads = DataOf(discord.Recorded.GatewayFrames, "GUILD_CREATE")
            .GetProperty("threads")
            .EnumerateArray()
            .ToDictionary(static thread => ulong.Parse(thread.GetProperty("id").GetString()!));
        Assert.Equal(new[] { joined.Id, plain.Id, staff.Id, post.Id }.Order(), threads.Keys.Order());
        foreach (var (id, data) in threads)
        {
            var type = id == staff.Id ? ChannelType.PrivateGuildThread : ChannelType.PublicGuildThread;
            // channel.mdx, « Channel Structure »: guild_id « may be missing for some channel objects received over gateway guild dispatches ».
            var complete = JsonObject.Create(data)!;
            complete["guild_id"] ??= ThreadShape.Id(guild.Id);
            using var document = JsonDocument.Parse(complete.ToJsonString());
            AssertThreadObject(document.RootElement, id, type, guild.Id, id == post.Id ? forum.Id : general.Id, "member");
            Assert.Equal(id == joined.Id, data.TryGetProperty("member", out var member));
            if (id == joined.Id)
            {
                Assert.Equal(["flags", "join_timestamp"], ThreadShape.Names(member).Order(StringComparer.Ordinal));
            }
        }

        var cached = client.Cache.Guilds[guild.Id].ActiveThreads;
        Assert.Equal(threads.Keys.Order(), cached.Keys.Order());
        Assert.NotNull(cached[joined.Id].CurrentUser);
        Assert.Null(cached[plain.Id].CurrentUser);
    }
}
