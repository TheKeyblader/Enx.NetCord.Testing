using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Gateway.Dispatch;
using Enx.NetCord.Testing.State;
using Microsoft.Extensions.Time.Testing;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Gateway.DispatchTestSupport;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M4-REST-01E: the thread facts of the state translated into <c>THREAD_*</c>, and <c>GUILD_CREATE.threads</c>, received by the real NetCord
/// <see cref="GatewayClient"/> (ADR 0020, § 8). The order of the events and the omitted fields the docs do not settle are hypotheses (UR-204
/// to UR-207, UR-221, UR-223).
/// </summary>
public sealed class ThreadDispatchTests
{
    private const GatewayIntents WithoutMembers = GatewayIntents.Guilds | GatewayIntents.GuildMessages;
    private const GatewayIntents WithMembers = WithoutMembers | GatewayIntents.GuildUsers;

    private static readonly DateTimeOffset Start = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents = WithMembers)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    /// <summary>Runs a gesture and returns the dispatches it brings, in order.</summary>
    private static async Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Func<Task> gesture)
    {
        await discord.Gateway.FlushAsync(Ct);
        var before = discord.Recorded.GatewayFrames.Count;
        await gesture();
        await discord.Gateway.FlushAsync(Ct);
        return [.. discord.Recorded.GatewayFrames.Skip(before).Where(frame => frame.EventName is not null)];
    }

    private static Task<RecordedGatewayFrame[]> FramesOfAsync(FakeDiscord discord, Action gesture) => FramesOfAsync(discord, () =>
        {
            gesture();
            return Task.CompletedTask;
        });

    private static string[] Events(IEnumerable<RecordedGatewayFrame> frames) => [.. frames.Select(frame => frame.EventName!)];

    private static JsonElement DataOf(IEnumerable<RecordedGatewayFrame> frames, string eventName) =>
        Assert.Single(frames, frame => frame.EventName == eventName).Data!.Value;

    private static string[] Ids(JsonElement array) => [.. array.EnumerateArray().Select(id => id.GetString()!)];

    private static string[] AddedIds(JsonElement data) =>
        [.. data.GetProperty("added_members").EnumerateArray().Select(member => member.GetProperty("user_id").GetString()!)];

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_MEMBERS_UPDATE")]
    public async Task CreateThread_ByTheBot_IsReceivedNewlyCreatedAndCached()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord);
        var created = new ConcurrentQueue<GuildThreadCreateEventArgs>();
        var members = new ConcurrentQueue<GuildThreadUsersUpdateEventArgs>();
        client.GuildThreadCreate += args =>
        {
            created.Enqueue(args);
            return default;
        };
        client.GuildThreadUsersUpdate += args =>
        {
            members.Enqueue(args);
            return default;
        };

        GuildThread thread = null!;
        var frames = await FramesOfAsync(discord, async () =>
            thread = await client.Rest.CreateGuildThreadAsync(
                general.Id,
                new GuildThreadProperties("topic") { ChannelType = ChannelType.PublicGuildThread },
                cancellationToken: Ct
            )
        );

        // Hypothesis, UR-204: this order.
        Assert.Equal(["THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"], Events(frames));
        var received = Assert.Single(created);
        Assert.True(received.NewlyCreated);
        Assert.Equal((thread.Id, "topic", general.Id), (received.Thread.Id, received.Thread.Name, received.Thread.ParentId));
        Assert.Equal(discord.ApplicationId, received.Thread.OwnerId);
        Assert.NotNull(received.Thread.CurrentUser);
        var update = Assert.Single(members);
        Assert.Equal((thread.Id, guild.Id, 1), (update.ThreadId, update.GuildId, update.UserCount));
        var added = Assert.Single(update.AddedUsers!);
        Assert.Equal((discord.ApplicationId, discord.ApplicationId), (added.Id, added.GuildUser.Id));
        Assert.Null(added.Presence);
        Assert.Null(update.RemovedUserIds);

        var cached = client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id];
        Assert.Equal("topic", cached.Name);
        Assert.NotNull(cached.CurrentUser);
    }

    [Fact, Parity("THREAD_CREATE")]
    public async Task CreateThread_FromAnOlderMessage_FollowsTheOrderOfTheFacts()
    {
        // Hypothesis, UR-204: the edit of the origin message comes after the members, then the system message of the parent.
        await using var discord = FakeDiscord.Create();
        var general = discord.Seed.Guild("Test").TextChannel("general");
        using var client = await StartAsync(discord);
        var origin = await client.Rest.SendMessageAsync(general.Id, "origin", cancellationToken: Ct);
        await client.Rest.SendMessageAsync(general.Id, "newer", cancellationToken: Ct);

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.CreateGuildThreadAsync(general.Id, origin.Id, new GuildThreadFromMessageProperties("topic"), cancellationToken: Ct)
        );

        Assert.Equal(["THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_UPDATE", "MESSAGE_CREATE"], Events(frames));
        Assert.Equal(Id(origin.Id), DataOf(frames, "MESSAGE_UPDATE").GetProperty("thread").GetProperty("id").GetString());
    }

    [Fact, Parity("THREAD_CREATE")]
    public async Task CreateThread_RawShape_IsTheThreadOfTheRestRoutes()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord);
        SeededThread thread = null!;

        var frames = await FramesOfAsync(discord, () => thread = general.Thread("topic", alice));
        await client.Rest.GetChannelAsync(thread.Id, cancellationToken: Ct);

        // The counters move with the messages, not here: the REST route reads the thread of the same instant.
        var data = DataOf(frames, "THREAD_CREATE");
        var rest = discord.Recorded.Requests[^1].ResponseBody!.Value;
        Assert.Equal([.. Names(rest), "newly_created"], Names(data));
        Assert.All(rest.EnumerateObject(), property =>
            Assert.True(JsonElement.DeepEquals(property.Value, data.GetProperty(property.Name)))
        );
        Assert.True(data.GetProperty("newly_created").GetBoolean());
        Assert.False(data.TryGetProperty("member", out _)); // the bot is not in it
        Assert.Null(client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id].CurrentUser);
    }

    [Fact, Parity("THREAD_UPDATE")]
    public async Task ModifyThread_Name_UpdatesTheCacheThenSendsTheSystemMessage()
    {
        // Hypothesis, UR-206: the message of the rename follows THREAD_UPDATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord);
        var updated = new ConcurrentQueue<GuildThread>();
        client.GuildThreadUpdate += args =>
        {
            updated.Enqueue(args);
            return default;
        };

        var frames = await FramesOfAsync(discord, () =>
            client.Rest.ModifyGuildChannelAsync(thread.Id, options => options.Name = "renamed", cancellationToken: Ct)
        );

        Assert.Equal(["THREAD_UPDATE", "MESSAGE_CREATE"], Events(frames));
        Assert.Equal((thread.Id, "renamed"), (Assert.Single(updated).Id, updated.Single().Name));
        Assert.Equal("renamed", client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id].Name);
        Assert.False(DataOf(frames, "THREAD_UPDATE").TryGetProperty("newly_created", out _));
    }

    [Fact, Parity("THREAD_UPDATE"), Parity("THREAD_MEMBER_UPDATE")]
    public async Task ArchiveThenUnarchive_LeavesThenReturnsToTheCache()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        thread.AddMember(discord.ApplicationId);
        using var client = await StartAsync(discord);
        var mine = new ConcurrentQueue<GuildThreadUserUpdateEventArgs>();
        client.GuildThreadUserUpdate += args =>
        {
            mine.Enqueue(args);
            return default;
        };

        Assert.Equal(["THREAD_UPDATE"], Events(await FramesOfAsync(discord, () => thread.Archive())));
        Assert.DoesNotContain(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);

        // threads.mdx, « Unarchiving a Thread »: THREAD_UPDATE, then THREAD_MEMBER_UPDATE when the bot is in the thread.
        var frames = await FramesOfAsync(discord, () => thread.Unarchive());
        Assert.Equal(["THREAD_UPDATE", "THREAD_MEMBER_UPDATE"], Events(frames));
        Assert.Equal(["id", "user_id", "join_timestamp", "flags", "guild_id"], Names(DataOf(frames, "THREAD_MEMBER_UPDATE")));
        var member = Assert.Single(mine);
        Assert.Equal((guild.Id, thread.Id, discord.ApplicationId), (member.GuildId, member.User.ThreadId, member.User.Id));
        Assert.NotNull(client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id].CurrentUser);
    }

    [Fact, Parity("THREAD_UPDATE"), Parity("THREAD_MEMBER_UPDATE")]
    public async Task Unarchive_BotOutsideTheThread_HasNoMemberUpdate()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"), options: new() { Archived = true });
        using var client = await StartAsync(discord);

        Assert.Equal(["THREAD_UPDATE"], Events(await FramesOfAsync(discord, () => thread.Unarchive())));
        Assert.Contains(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
    }

    [Theory, Parity("THREAD_UPDATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("MESSAGE_CREATE")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendMessage_InAnArchivedThread_ReopensItFirst(bool isBotMember)
    {
        // Hypothesis, UR-206: the message comes last. A bot that was not in the thread enters it (UR-205) and gets its THREAD_CREATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        if (isBotMember)
        {
            thread.AddMember(discord.ApplicationId);
        }

        thread.Archive();
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => client.Rest.SendMessageAsync(thread.Id, "hello", cancellationToken: Ct));

        Assert.Equal(
            isBotMember
                ? ["THREAD_UPDATE", "THREAD_MEMBER_UPDATE", "MESSAGE_CREATE"]
                : ["THREAD_UPDATE", "THREAD_CREATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"],
            Events(frames)
        );
    }

    [Fact, Parity("THREAD_UPDATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("MESSAGE_CREATE")]
    public async Task SeededMessage_OfANewcomerInAnArchivedThread_ReopensThenAddsThenTells()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"), options: new() { Archived = true });
        using var client = await StartAsync(discord);

        var frames = await FramesOfAsync(discord, () => thread.Message("hello", bob));

        Assert.Equal(["THREAD_UPDATE", "THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"], Events(frames));
        Assert.Equal([Id(bob)], AddedIds(DataOf(frames, "THREAD_MEMBERS_UPDATE")));
    }

    [Fact, Parity("THREAD_DELETE")]
    public async Task DeleteThread_IsReducedToFourFieldsAndLeavesTheCache()
    {
        // Hypothesis, UR-207: nothing else, the message the thread was started from is not updated.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.ThreadFromMessage(general.Message("origin", alice), "topic", alice);
        using var client = await StartAsync(discord);
        var deleted = new ConcurrentQueue<GuildThreadDeleteEventArgs>();
        client.GuildThreadDelete += args =>
        {
            deleted.Enqueue(args);
            return default;
        };
        Assert.Contains(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);

        var frames = await FramesOfAsync(discord, () => client.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct));

        Assert.Equal(["THREAD_DELETE"], Events(frames));
        Assert.Equal(["id", "guild_id", "parent_id", "type"], Names(DataOf(frames, "THREAD_DELETE")));
        var args = Assert.Single(deleted);
        Assert.Equal(
            (thread.Id, guild.Id, general.Id, ChannelType.PublicGuildThread),
            (args.ThreadId, args.GuildId, args.ThreadParentId, args.ThreadType)
        );
        Assert.DoesNotContain(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
    }

    [Fact, Parity("THREAD_DELETE"), Parity("CHANNEL_DELETE")]
    public async Task DeleteParent_HasNoThreadDelete_AndNetCordForgetsItsThreads()
    {
        // Hypothesis, UR-207.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        general.Thread("one", alice);
        general.Thread("two", alice);
        using var client = await StartAsync(discord);
        Assert.Equal(2, client.Cache.Guilds[guild.Id].ActiveThreads.Count);

        var frames = await FramesOfAsync(discord, () => client.Rest.DeleteChannelAsync(general.Id, cancellationToken: Ct));

        Assert.Equal(["CHANNEL_DELETE"], Events(frames));
        Assert.Empty(client.Cache.Guilds[guild.Id].ActiveThreads);
    }

    [Fact, Parity("THREAD_MEMBERS_UPDATE"), Parity("intents-filter")]
    public async Task OtherMembers_TakeGuildMembers()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var bob = guild.Member("bob");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var informed = await StartAsync(discord);
        using var other = await StartAsync(discord, WithoutMembers);

        var added = await FramesOfAsync(discord, () => informed.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct));
        var removed = await FramesOfAsync(discord, () => informed.Rest.DeleteGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct));

        // One event per real change, before the system message (UR-205), which both sessions receive.
        Assert.Equal(["THREAD_MEMBERS_UPDATE", "MESSAGE_CREATE"], Events(added.Where(frame => frame.SessionId == informed.SessionId)));
        Assert.Equal(["MESSAGE_CREATE"], Events(added.Where(frame => frame.SessionId == other.SessionId)));
        Assert.Equal(["MESSAGE_CREATE"], Events(removed.Where(frame => frame.SessionId == other.SessionId)));

        var joined = DataOf(added, "THREAD_MEMBERS_UPDATE");
        Assert.Equal(["id", "guild_id", "member_count", "added_members"], Names(joined));
        Assert.Equal(2, joined.GetProperty("member_count").GetInt32());
        var member = Assert.Single(joined.GetProperty("added_members").EnumerateArray().ToArray());
        Assert.Equal(["id", "user_id", "join_timestamp", "flags", "member", "presence"], Names(member));
        Assert.Equal(Id(bob), member.GetProperty("member").GetProperty("user").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, member.GetProperty("presence").ValueKind);

        var left = DataOf(removed, "THREAD_MEMBERS_UPDATE");
        Assert.Equal(["id", "guild_id", "member_count", "removed_member_ids"], Names(left));
        Assert.Equal([Id(bob)], Ids(left.GetProperty("removed_member_ids")));
        Assert.Equal(1, left.GetProperty("member_count").GetInt32());
    }

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("intents-filter")]
    public async Task BotJoinsThenLeaves_WithoutGuildMembers_IsStillTold()
    {
        // Hypothesis, UR-205: THREAD_CREATE, without newly_created, comes before THREAD_MEMBERS_UPDATE.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord, WithoutMembers);

        var joined = await FramesOfAsync(discord, () => client.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct));

        Assert.Equal(["THREAD_CREATE", "THREAD_MEMBERS_UPDATE"], Events(joined));
        var create = DataOf(joined, "THREAD_CREATE");
        Assert.False(create.TryGetProperty("newly_created", out _));
        Assert.Equal(Id(discord.ApplicationId), create.GetProperty("member").GetProperty("user_id").GetString());
        Assert.Equal([Id(discord.ApplicationId)], AddedIds(DataOf(joined, "THREAD_MEMBERS_UPDATE")));
        Assert.NotNull(client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id].CurrentUser);

        var left = await FramesOfAsync(discord, () => client.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct));

        Assert.Equal(["THREAD_MEMBERS_UPDATE"], Events(left));
        Assert.Equal([Id(discord.ApplicationId)], Ids(DataOf(left, "THREAD_MEMBERS_UPDATE").GetProperty("removed_member_ids")));
    }

    [Fact, Parity("THREAD_MEMBERS_UPDATE"), Parity("intents-filter")]
    public async Task MembersUpdate_NamingTheBotAmongOthers_NamesItAloneWithoutGuildMembers()
    {
        // No operation of the state changes two members at once: the fact is written by hand, on the snapshot of a real thread.
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        var botId = discord.ApplicationId;
        var seeded = guild.TextChannel("general").Thread("topic", alice);
        seeded.AddMember(botId);
        Assert.True(discord.State.GetChannel(StateCaller.Fixture, seeded.Id).TryGetValue(out var snapshot));
        Assert.True(discord.State.GetThreadMember(StateCaller.Fixture, seeded.Id, alice).TryGetValue(out var other));
        Assert.True(discord.State.GetThreadMember(StateCaller.Fixture, seeded.Id, botId).TryGetValue(out var bot));
        var thread = snapshot with { Thread = snapshot.Thread! with { MemberCount = 60 } };

        var added = Assert.Single(
            GatewayDispatches.Translate(new ThreadMembersUpdated(1, thread, [other, bot], [2], IsCreation: true), botId)
        );
        var removed = Assert.Single(
            GatewayDispatches.Translate(new ThreadMembersUpdated(2, thread, [], [botId, 2, 3], IsCreation: false), botId)
        );

        Assert.True(EventIntents.Allows(added, GatewayIntents.Guilds));
        Assert.True(EventIntents.Allows(removed, GatewayIntents.Guilds));

        var addedWithout = DataFor(added, GatewayIntents.Guilds);
        Assert.Equal([Id(botId)], AddedIds(addedWithout));
        Assert.False(addedWithout.TryGetProperty("removed_member_ids", out _)); // only someone else
        var addedWith = DataFor(added, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        Assert.Equal([Id(alice), Id(botId)], AddedIds(addedWith));
        Assert.Equal(["2"], Ids(addedWith.GetProperty("removed_member_ids")));

        Assert.Equal([Id(botId)], Ids(DataFor(removed, GatewayIntents.Guilds).GetProperty("removed_member_ids")));
        Assert.Equal(
            [Id(botId), "2", "3"],
            Ids(DataFor(removed, GatewayIntents.Guilds | GatewayIntents.GuildUsers).GetProperty("removed_member_ids"))
        );

        static JsonElement DataFor(GatewayDispatch dispatch, GatewayIntents intents)
        {
            using var document = JsonDocument.Parse(dispatch.DataFor(GatewaySessionShape.Of(intents, 50)));
            Assert.Equal(50, document.RootElement.GetProperty("member_count").GetInt32()); // capped
            return document.RootElement.Clone();
        }
    }

    [Fact, Parity("THREAD_MEMBERS_UPDATE")]
    public async Task MemberLeavesTheGuild_HasNoThreadMembersUpdate()
    {
        // Hypothesis, UR-205 (5).
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var alice = guild.Member("alice");
        guild.TextChannel("general").Thread("topic", alice);
        using var client = await StartAsync(discord);

        Assert.Equal(["GUILD_MEMBER_REMOVE"], Events(await FramesOfAsync(discord, () => guild.RemoveMember(alice))));
    }

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_UPDATE"), Parity("THREAD_DELETE"), Parity("THREAD_MEMBERS_UPDATE")]
    [Parity("channel-visibility")]
    public async Task PrivateThread_TheBotIsNotIn_IsNeverTold()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var bob = guild.Member("bob");
        using var client = await StartAsync(discord);
        SeededThread thread = null!;

        Assert.Empty(await FramesOfAsync(discord, () =>
            {
                thread = general.PrivateThread("staff", alice);
                thread.AddMember(bob);
                thread.Archive();
                thread.Unarchive();
                thread.Message("secret", alice);
                Assert.True(discord.State.DeleteChannel(StateCaller.Fixture, thread.Id).IsSuccess);
            }));
        Assert.Empty(client.Cache.Guilds[guild.Id].ActiveThreads);
    }

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_UPDATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("channel-visibility")]
    public async Task PrivateThread_IsToldFromTheEntryOfTheBotToItsRemoval()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var thread = guild.TextChannel("general").PrivateThread("staff", guild.Member("alice"));
        using var client = await StartAsync(discord);
        Assert.Empty(client.Cache.Guilds[guild.Id].ActiveThreads);

        Assert.Equal(
            ["THREAD_CREATE", "THREAD_MEMBERS_UPDATE"],
            Events(await FramesOfAsync(discord, () => thread.AddMember(discord.ApplicationId)))
        );
        Assert.Contains(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
        Assert.Equal(["THREAD_UPDATE"], Events(await FramesOfAsync(discord, () => thread.Archive())));

        // threads.mdx, « Losing Access to Channels »: the removal of the bot is told, then nothing.
        Assert.Equal(["THREAD_MEMBERS_UPDATE"], Events(await FramesOfAsync(discord, () => thread.RemoveMember(discord.ApplicationId))));
        Assert.Empty(await FramesOfAsync(discord, () => thread.Unarchive()));
    }

    [Fact, Parity("channel-visibility")]
    public async Task KnownGaps_OfTheView_UntilTheStateJudgesIt()
    {
        // Not what Discord does: the fact tells neither MANAGE_THREADS nor the view of the parent. M4-REST-01G inverts these assertions.
        await using var discord = FakeDiscord.Create();
        var managed = discord.Seed.Guild("Managed", botPermissions: Permissions.ManageThreads);
        var restricted = discord.Seed.Guild("Restricted", botPermissions: 0);
        var staff = managed.TextChannel("general");
        var alice = managed.Member("alice");
        var hidden = restricted.TextChannel("hidden");
        hidden.SetPermissionOverwrite(restricted.Id, deny: Permissions.ViewChannel);
        restricted.Member(alice);
        var known = staff.PrivateThread("known", alice);
        using var client = await StartAsync(discord);

        // Listed by GUILD_CREATE, since MANAGE_THREADS shows it, but its events are not sent.
        Assert.Contains(known.Id, client.Cache.Guilds[managed.Id].ActiveThreads.Keys);
        Assert.Empty(await FramesOfAsync(discord, () => known.Archive()));

        // Sent, though the bot does not see the parent; the system message of the parent is not.
        Assert.Equal(
            ["THREAD_CREATE", "THREAD_MEMBERS_UPDATE"],
            Events(await FramesOfAsync(discord, () => hidden.Thread("unseen", alice)))
        );

        // The same for a private thread the bot is in, once it loses the parent: only its own removal should be told (threads.mdx, « Losing
        // Access to Channels »), and that one stays.
        var lost = restricted.TextChannel("lost");
        var joined = lost.PrivateThread("joined", alice);
        joined.AddMember(discord.ApplicationId);
        lost.SetPermissionOverwrite(restricted.Id, deny: Permissions.ViewChannel);
        Assert.Equal(["THREAD_UPDATE"], Events(await FramesOfAsync(discord, () => joined.Archive())));
        Assert.Equal(["THREAD_MEMBERS_UPDATE"], Events(await FramesOfAsync(discord, () => joined.RemoveMember(discord.ApplicationId))));
    }

    [Fact, Parity("THREAD_UPDATE")]
    public async Task DueThread_IsAnnouncedOnlyOnceSomethingConsultsIt()
    {
        // The archival is lazy (ADR 0020, § 5): the clock alone, and FlushAsync, announce nothing. Discord sends the event by itself (UR-206, 7).
        var clock = new FakeTimeProvider(Start);
        await using var discord = FakeDiscord.Create(new FakeDiscordOptions { TimeProvider = clock });
        var guild = discord.Seed.Guild("Test");
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"), options: new() { AutoArchiveDuration = 60 });
        using var client = await StartAsync(discord);

        Assert.Empty(await FramesOfAsync(discord, () => clock.Advance(TimeSpan.FromMinutes(61))));
        Assert.Contains(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);

        var frames = await FramesOfAsync(discord, () => client.Rest.GetChannelAsync(thread.Id, cancellationToken: Ct));

        Assert.Equal(["THREAD_UPDATE"], Events(frames));
        var metadata = DataOf(frames, "THREAD_UPDATE").GetProperty("thread_metadata");
        Assert.True(metadata.GetProperty("archived").GetBoolean());
        Assert.Equal(Start.AddMinutes(60), metadata.GetProperty("archive_timestamp").GetDateTimeOffset());
        Assert.DoesNotContain(thread.Id, client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task GuildCreate_ListsTheActiveThreadsTheBotSees()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", botPermissions: 0);
        var general = guild.TextChannel("general");
        var hidden = guild.TextChannel("hidden");
        hidden.SetPermissionOverwrite(guild.Id, deny: Permissions.ViewChannel);
        var alice = guild.Member("alice");
        var plain = general.Thread("plain", alice);
        var joined = general.Thread("joined", alice);
        joined.AddMember(discord.ApplicationId);
        general.Thread("archived", alice, options: new() { Archived = true });
        general.PrivateThread("staff", alice);
        hidden.Thread("unseen", alice);
        using var client = await StartAsync(discord);

        var threads = client.Cache.Guilds[guild.Id].ActiveThreads;
        Assert.Equal([plain.Id, joined.Id], threads.Keys.Order());
        Assert.Null(threads[plain.Id].CurrentUser);
        Assert.NotNull(threads[joined.Id].CurrentUser);

        var raw = DataOf(discord.Recorded.GatewayFrames, "GUILD_CREATE").GetProperty("threads").EnumerateArray().ToArray();
        Assert.Equal([Id(plain.Id), Id(joined.Id)], raw.Select(thread => thread.GetProperty("id").GetString()));
        Assert.False(raw[0].TryGetProperty("member", out _));

        // channel.mdx, « Thread Member Structure »: id and user_id are omitted in GUILD_CREATE.
        Assert.Equal(["join_timestamp", "flags"], Names(raw[1].GetProperty("member")));
    }

    [Fact, Parity("GUILD_CREATE")]
    public async Task GuildCreate_WhenTheBotArrives_ListsTheActiveThreads()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test", withBot: false);
        var thread = guild.TextChannel("general").Thread("topic", guild.Member("alice"));
        using var client = await StartAsync(discord);

        Assert.Equal(["GUILD_CREATE"], Events(await FramesOfAsync(discord, () => guild.Member(discord.ApplicationId))));
        Assert.Equal([thread.Id], client.Cache.Guilds[guild.Id].ActiveThreads.Keys);
    }

    [Fact, Parity("field:guild-context")]
    public async Task ExecuteAsync_DirectPath_GuildOfTheInteractionHasTheActiveThreads()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        var thread = general.Thread("topic", alice);
        ulong[] threads = [];

        await discord
            .Interactions.SlashCommand("ping", alice, general.Id)
            .ExecuteAsync(
                async interaction =>
                {
                    threads = [.. interaction.Guild!.ActiveThreads.Keys];
                    await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal([thread.Id], threads);
    }

    [Fact, Parity("THREAD_CREATE"), Parity("THREAD_UPDATE"), Parity("THREAD_DELETE"), Parity("intents-filter")]
    public async Task Threads_WithoutGuildsIntent_AreNotReceived()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, GatewayIntents.GuildMessageReactions);

        var frames = await FramesOfAsync(discord, async () =>
        {
            var thread = general.Thread("topic", alice);
            thread.AddMember(discord.ApplicationId);
            thread.Archive();
            thread.Unarchive();
            await client.Rest.DeleteChannelAsync(thread.Id, cancellationToken: Ct);
        });

        Assert.Empty(frames);
    }

    [Fact(Timeout = 30_000), Parity("THREAD_CREATE"), Parity("THREAD_MEMBERS_UPDATE"), Parity("resume-replay")]
    public async Task Threads_DuringADisconnection_AreReplayedInOrderOnResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        var alice = guild.Member("alice");
        using var client = await StartAsync(discord, WithoutMembers);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: ct);
        var thread = general.Thread("topic", alice);
        thread.AddMember(discord.ApplicationId);
        await client.ResumeAsync(sessionId, sequence, ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);

        // The members of the creation stay unknown to a session without GUILD_MEMBERS, replay included.
        var replayed = discord.Recorded.GatewayFrames.Where(frame => frame.IsReplay).ToArray();
        Assert.Equal(["THREAD_CREATE", "MESSAGE_CREATE", "THREAD_CREATE", "THREAD_MEMBERS_UPDATE"], Events(replayed));
        Assert.Equal([Id(discord.ApplicationId)], AddedIds(DataOf(replayed, "THREAD_MEMBERS_UPDATE")));
        Assert.NotNull(client.Cache.Guilds[guild.Id].ActiveThreads[thread.Id].CurrentUser);
    }

    [Fact, Parity("THREAD_CREATE"), Parity("GUILD_CREATE"), Parity("shard-routing")]
    public async Task ShardedClient_Threads_ReachOnlyTheShardOfTheGuild()
    {
        await using var discord = FakeDiscord.Create();
        var even = discord.Seed.Guild("Even", id: 100_000_000_000UL << 22);
        var odd = discord.Seed.Guild("Odd", id: 100_000_000_001UL << 22);
        var initial = even.TextChannel("general").Thread("initial", even.Member("alice"));
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var created = new ConcurrentQueue<(int Shard, ulong ThreadId)>();
        sharded.GuildThreadCreate += (shard, args) =>
        {
            created.Enqueue((shard.Shard!.Value.Id, args.Thread.Id));
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        var thread = odd.TextChannel("general").Thread("topic", odd.Member("bob"));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(1, thread.Id)], created);
        Assert.Equal([initial.Id], sharded[0].Cache.Guilds[even.Id].ActiveThreads.Keys);
        Assert.Equal([thread.Id], sharded[1].Cache.Guilds[odd.Id].ActiveThreads.Keys);
    }
}
