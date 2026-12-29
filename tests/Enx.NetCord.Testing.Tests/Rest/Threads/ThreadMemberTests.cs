using System.Net;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Rest.PermissionTestSupport;
using static Enx.NetCord.Testing.Tests.Rest.Threads.ThreadTestContext;

namespace Enx.NetCord.Testing.Tests.Rest.Threads;

/// <summary>The member routes of a thread and who joins one (ADR 0020, § 3), through the real client.</summary>
/// <remarks>Refusals, orders and system messages the docs leave open are hypotheses (UR-205), the edge cases too (UR-221).</remarks>
public sealed class ThreadMemberTests
{
    private const string ListKey = "GET /channels/{channel_id}/thread-members";
    private const string GetMemberKey = "GET /channels/{channel_id}/thread-members/{user_id}";
    private const string AddKey = "PUT /channels/{channel_id}/thread-members/{user_id}";
    private const string RemoveKey = "DELETE /channels/{channel_id}/thread-members/{user_id}";
    private const string JoinKey = "PUT /channels/{channel_id}/thread-members/@me";
    private const string LeaveKey = "DELETE /channels/{channel_id}/thread-members/@me";

    private const Permissions Writer = Permissions.ViewChannel | Permissions.ReadMessageHistory | Permissions.SendMessagesInThreads;

    [Fact]
    [Parity(JoinKey)]
    [Parity(LeaveKey)]
    [Parity(GetMemberKey)]
    public async Task JoinAndLeave_TheBot_ChangesItsMembershipOnce()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bot = f.Discord.ApplicationId;

        f.Clock.Advance(TimeSpan.FromMinutes(5));
        await f.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct);
        f.Clock.Advance(TimeSpan.FromMinutes(5));
        await f.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct);

        var member = await f.Rest.GetGuildThreadUserAsync(thread.Id, bot, cancellationToken: Ct);
        Assert.Equal((bot, thread.Id, Start.AddMinutes(5)), (member.Id, member.ThreadId, member.JoinTimestamp));
        var joined = await f.GetThreadAsync(thread.Id);
        Assert.Equal(2, joined.UserCount);
        Assert.NotNull(joined.CurrentUser);

        await f.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);
        await f.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.GetGuildThreadUserAsync(thread.Id, bot, cancellationToken: Ct)
        );
        var left = await f.GetThreadAsync(thread.Id);
        Assert.Equal((1, null), (left.UserCount, left.CurrentUser));
        Assert.Empty(await f.MessagesAsync(thread.Id));
    }

    [Fact]
    [Parity(AddKey)]
    [Parity(RemoveKey)]
    public async Task AddAndRemove_ByTheBot_WriteASystemMessageForEachRealChange()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");

        f.Clock.Advance(TimeSpan.FromMinutes(1));
        await f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        await f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        await f.Rest.DeleteGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        await f.Rest.DeleteGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        await f.Rest.DeleteGuildThreadUserAsync(thread.Id, 424242, cancellationToken: Ct);

        var messages = await f.MessagesAsync(thread.Id);
        Assert.Equal([MessageType.RecipientRemove, MessageType.RecipientAdd], messages.Select(message => message.Type));
        Assert.All(messages, message =>
        {
            Assert.Equal(f.Discord.ApplicationId, message.Author.Id);
            Assert.Equal(string.Empty, message.Content);
            Assert.Equal(bob, Assert.Single(message.MentionedUsers).Id);
        });
        var after = await f.GetThreadAsync(thread.Id);
        Assert.Equal((2, 2, 1), (after.MessageCount, after.TotalMessageSent, after.UserCount));
        Assert.Equal(messages[0].Id, after.LastMessageId);
    }

    [Fact]
    [Parity(AddKey)]
    [Parity(RemoveKey)]
    public async Task AddAndRemove_TheBotByItsOwnId_WritesNoMessage()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bot = f.Discord.ApplicationId;

        await f.Rest.AddGuildThreadUserAsync(thread.Id, bot, cancellationToken: Ct);
        Assert.Equal(2, (await f.GetThreadAsync(thread.Id)).UserCount);
        await f.Rest.DeleteGuildThreadUserAsync(thread.Id, bot, cancellationToken: Ct);

        Assert.Equal(1, (await f.GetThreadAsync(thread.Id)).UserCount);
        Assert.Empty(await f.MessagesAsync(thread.Id));
    }

    [Fact]
    [Parity(AddKey)]
    public async Task AddGuildThreadUser_GatewayClient_ReceivesTheSystemMessage()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");
        using var client = f.Discord.CreateGatewayClient(new() { Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages });
        await client.StartAsync(cancellationToken: Ct);
        await f.Discord.Gateway.WaitForReadyAsync(client, Ct);

        await f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        await f.Discord.Gateway.FlushAsync(Ct);

        f.Discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("MESSAGE_CREATE");
    }

    [Fact]
    [Parity(GetMemberKey)]
    [Parity(ListKey)]
    public async Task ReadMembers_WithMember_IncludesTheGuildMember()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);

        var one = await f.Rest.GetGuildThreadUserAsync(thread.Id, f.Alice, withGuildUser: true, cancellationToken: Ct);
        var listed = await f.Rest.GetGuildThreadUsersAsync(thread.Id, new() { WithGuildUsers = true }).ToListAsync(Ct);
        var bare = await f.Rest.GetGuildThreadUsersAsync(thread.Id).ToListAsync(Ct);

        Assert.Equal("alice", Assert.IsType<GuildThreadUser>(one).GuildUser.Username);
        Assert.Equal("alice", Assert.IsType<GuildThreadUser>(Assert.Single(listed)).GuildUser.Username);
        Assert.IsNotType<GuildThreadUser>(Assert.Single(bare));
        Assert.False(f.LastResponse()[0].TryGetProperty("member", out _));
    }

    [Fact]
    [Parity(ListKey)]
    public async Task ListMembers_WithMember_PagesByUserIdUpwards()
    {
        await using var f = ThreadTestContext.Create();
        var (thread, ids) = CrowdedThread(f);
        var before = f.Discord.Recorded.Requests.Count;

        var all = await f.Rest.GetGuildThreadUsersAsync(thread.Id, new() { WithGuildUsers = true }).ToListAsync(Ct);

        Assert.Equal(ids, all.Select(member => member.Id));
        Assert.Equal(2, f.Discord.Recorded.Requests.Count - before);

        await f.Rest.SendRequestAsync(HttpMethod.Get, Members(thread.Id), "?with_member=true", cancellationToken: Ct);
        Assert.Equal(100, f.LastResponse().GetArrayLength());

        var tail = await f.Rest.GetGuildThreadUsersAsync(thread.Id, new() { WithGuildUsers = true, From = ids[^2] }).ToListAsync(Ct);
        Assert.Equal(ids[^1], Assert.Single(tail).Id);
    }

    [Fact]
    [Parity(ListKey)]
    public async Task ListMembers_WithoutMember_ReturnsTheWholeListAndIgnoresAfterAndLimit()
    {
        // Documented before API v11 (channel.mdx, "List Thread Members"; UR-221).
        await using var f = ThreadTestContext.Create();
        var (thread, ids) = CrowdedThread(f);
        var before = f.Discord.Recorded.Requests.Count;

        // NetCord sends limit=40 and after: one page longer than that ends its iteration.
        var all = await f.Rest.GetGuildThreadUsersAsync(thread.Id, new() { BatchSize = 40, From = ids[50] }).ToListAsync(Ct);

        Assert.Equal(ids, all.Select(member => member.Id));
        Assert.Equal(1, f.Discord.Recorded.Requests.Count - before);

        await f.Rest.SendRequestAsync(HttpMethod.Get, Members(thread.Id), "?with_member=false&limit=1", cancellationToken: Ct);
        Assert.Equal(ids.Count, f.LastResponse().GetArrayLength());
    }

    [Fact]
    [Parity(ListKey)]
    public async Task ListMembers_WithoutMemberAsManyAsTheBatch_NetCordAsksForever()
    {
        // NetCord takes a list as long as its batch for a full page and asks again; an unpaginated list is the same each time.
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        thread.AddMember(f.Guild.Member("bob"));
        var before = f.Discord.Recorded.Requests.Count;

        var members = await f.Rest.GetGuildThreadUsersAsync(thread.Id, new() { BatchSize = 2 }).Take(5).ToListAsync(Ct);

        Assert.Equal(5, members.Count);
        Assert.Equal(3, f.Discord.Recorded.Requests.Count - before);
    }

    private static FormattableString Members(ulong threadId) =>
        System.Runtime.CompilerServices.FormattableStringFactory.Create($"/channels/{threadId}/thread-members");

    // A thread of 102 members, and their IDs in ascending order.
    private static (SeededThread Thread, List<ulong> Ids) CrowdedThread(ThreadTestContext f)
    {
        var thread = f.General.Thread("topic", f.Alice);
        var others = Enumerable.Range(0, 101).Select(i => f.Guild.Member($"m{i}")).ToList();
        foreach (var other in others)
        {
            thread.AddMember(other);
        }

        return (thread, others.Prepend(f.Alice).Order().ToList());
    }

    [Theory]
    [Parity(ListKey)]
    [Parity(GetMemberKey)]
    [Parity("50035")]
    [InlineData("", "?limit=0", "limit")]
    [InlineData("", "?limit=101", "limit")]
    [InlineData("", "?after=abc", "after")]
    [InlineData("", "?with_member=abc", "with_member")]
    [InlineData("/1", "?with_member=abc", "with_member")]
    [InlineData("/abc", "", "user_id")]
    public async Task MemberRoutes_InvalidQueryOrId_Return50035(string suffix, string query, string field)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var path = System.Runtime.CompilerServices.FormattableStringFactory.Create($"/channels/{thread.Id}/thread-members{suffix}");

        var exception = await Assert.ThrowsAsync<RestException>(async () =>
            await f.Rest.SendRequestAsync(HttpMethod.Get, path, query, cancellationToken: Ct)
        );

        Assert.Equal((HttpStatusCode.BadRequest, 50035), (exception.StatusCode, exception.Error!.Code));
        Assert.True(f.LastResponse().GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    [Parity(AddKey)]
    [Parity(GetMemberKey)]
    [Parity("10013")]
    [Parity("10007")]
    public async Task Members_UnknownOrOutsideUser_IsRefused()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var outsider = f.Discord.Seed.Guild("Other").Member("eve");

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10013, () =>
            f.Rest.AddGuildThreadUserAsync(thread.Id, 424242, cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.AddGuildThreadUserAsync(thread.Id, outsider, cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.GetGuildThreadUserAsync(thread.Id, outsider, cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.GetGuildThreadUserAsync(thread.Id, 424242, cancellationToken: Ct)
        );
        Assert.Equal(1, (await f.GetThreadAsync(thread.Id)).UserCount);
    }

    [Theory]
    [Parity(ListKey)]
    [Parity(GetMemberKey)]
    [Parity(AddKey)]
    [Parity(RemoveKey)]
    [Parity(JoinKey)]
    [Parity(LeaveKey)]
    [Parity("10003")]
    [Parity("50024")]
    [InlineData("GET", "")]
    [InlineData("GET", "/1")]
    [InlineData("PUT", "/1")]
    [InlineData("DELETE", "/1")]
    [InlineData("PUT", "/@me")]
    [InlineData("DELETE", "/@me")]
    public async Task MemberRoutes_UnknownChannelOrNotAThread_IsRefused(string method, string suffix)
    {
        await using var f = ThreadTestContext.Create();
        var voice = f.Guild.VoiceChannel("voice");
        var dm = f.Discord.Seed.DMChannel(f.Alice);

        Task Call(ulong channelId) =>
            f.Rest.SendRequestAsync(
                new HttpMethod(method),
                System.Runtime.CompilerServices.FormattableStringFactory.Create($"/channels/{channelId}/thread-members{suffix}"),
                cancellationToken: Ct
            );

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10003, () => Call(424242));
        // 50024 for a channel that is no thread is a hypothesis (UR-221).
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () => Call(f.General.Id));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () => Call(voice.Id));
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 50024, () => Call(dm.Id));
    }

    [Fact]
    [Parity(AddKey)]
    [Parity("50013")]
    public async Task AddGuildThreadUser_WithoutSendMessagesInThreads_IsRefused()
    {
        await using var f = ThreadTestContext.CreatePlain(Writer);
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");
        f.Grant(Permissions.ViewChannel | Permissions.SendMessages | Permissions.ManageThreads);

        await Missing(() => f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct));
        // The permission comes before the user (UR-221).
        await Missing(() => f.Rest.AddGuildThreadUserAsync(thread.Id, 424242, cancellationToken: Ct));

        f.Grant(Permissions.ViewChannel | Permissions.SendMessagesInThreads);
        await f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);
        // By REST the scope judges it before the kind of the channel.
        await Missing(() => f.Rest.AddGuildThreadUserAsync(f.General.Id, bob, cancellationToken: Ct));
    }

    [Fact]
    [Parity(AddKey)]
    public async Task AddGuildThreadUser_WhoDoesNotSeeTheParent_Succeeds()
    {
        // A hypothesis (UR-221).
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");
        f.General.SetPermissionOverwrite(bob, deny: Permissions.ViewChannel);

        await f.Rest.AddGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct);

        Assert.Equal(bob, (await f.Rest.GetGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct)).Id);
    }

    [Fact]
    [Parity(AddKey)]
    [Parity("50013")]
    public async Task AddGuildThreadUser_PrivateThreadClosedToInvitations_TakesItsCreatorOrManageThreads()
    {
        await using var f = ThreadTestContext.CreatePlain(Writer | Permissions.CreatePrivateThreads);
        var bob = f.Guild.Member("bob");
        var closed = f.General.PrivateThread("staff", f.Alice, options: new() { Invitable = false });
        var open = f.General.PrivateThread("open", f.Alice);
        closed.AddMember(f.Discord.ApplicationId);
        open.AddMember(f.Discord.ApplicationId);
        var own = await f.Rest.CreateGuildThreadAsync(
            f.General.Id,
            new GuildThreadProperties("own") { ChannelType = ChannelType.PrivateGuildThread, Invitable = false },
            cancellationToken: Ct
        );

        await Missing(() => f.Rest.AddGuildThreadUserAsync(closed.Id, bob, cancellationToken: Ct));
        // Idempotence does not spare the permission.
        await Missing(() => f.Rest.AddGuildThreadUserAsync(closed.Id, f.Alice, cancellationToken: Ct));
        await f.Rest.AddGuildThreadUserAsync(open.Id, bob, cancellationToken: Ct);
        // The creator invites whom they like.
        await f.Rest.AddGuildThreadUserAsync(own.Id, bob, cancellationToken: Ct);

        f.Grant(Writer | Permissions.ManageThreads);
        await f.Rest.AddGuildThreadUserAsync(closed.Id, bob, cancellationToken: Ct);
    }

    [Fact]
    [Parity(RemoveKey)]
    [Parity("50013")]
    public async Task DeleteGuildThreadUser_TakesManageThreadsOrTheCreatorOfAPrivateThread()
    {
        await using var f = ThreadTestContext.CreatePlain(Writer | Permissions.CreatePrivateThreads | Permissions.CreatePublicThreads);
        var ownPublic = await f.CreateThreadAsync("public");
        var ownPrivate = await f.CreateThreadAsync("private", ChannelType.PrivateGuildThread);
        await f.Rest.AddGuildThreadUserAsync(ownPublic.Id, f.Alice, cancellationToken: Ct);
        await f.Rest.AddGuildThreadUserAsync(ownPrivate.Id, f.Alice, cancellationToken: Ct);

        await f.Rest.DeleteGuildThreadUserAsync(ownPrivate.Id, f.Alice, cancellationToken: Ct);
        await Missing(() => f.Rest.DeleteGuildThreadUserAsync(ownPublic.Id, f.Alice, cancellationToken: Ct));
        // Leaving takes no permission.
        await f.Rest.LeaveGuildThreadAsync(ownPublic.Id, cancellationToken: Ct);

        f.Grant(Writer | Permissions.ManageThreads);
        await f.Rest.DeleteGuildThreadUserAsync(ownPublic.Id, f.Alice, cancellationToken: Ct);
        Assert.Equal(0, (await f.GetThreadAsync(ownPublic.Id)).UserCount);
    }

    [Theory]
    [Parity(ListKey)]
    [Parity(GetMemberKey)]
    [Parity(AddKey)]
    [Parity(RemoveKey)]
    [Parity(JoinKey)]
    [Parity(LeaveKey)]
    [Parity("50001")]
    [InlineData("GET", "")]
    [InlineData("GET", "/1")]
    [InlineData("PUT", "/1")]
    [InlineData("DELETE", "/1")]
    [InlineData("PUT", "/@me")]
    [InlineData("DELETE", "/@me")]
    public async Task MemberRoutes_PrivateThreadTheBotDoesNotSee_AreRefused(string method, string suffix)
    {
        await using var f = ThreadTestContext.CreatePlain(Writer);
        var thread = f.General.PrivateThread("staff", f.Alice);
        Task Call() =>
            f.Rest.SendRequestAsync(
                new HttpMethod(method),
                System.Runtime.CompilerServices.FormattableStringFactory.Create($"/channels/{thread.Id}/thread-members{suffix}"),
                cancellationToken: Ct
            );

        await NoAccess(Call);

        // Once in it, the bot sees it: the same request is no longer an access refusal.
        thread.AddMember(f.Discord.ApplicationId);
        Assert.Equal(2, (await f.Rest.GetGuildThreadUsersAsync(thread.Id).ToListAsync(Ct)).Count);
    }

    [Fact]
    [Parity(LeaveKey)]
    public async Task LeaveGuildThread_PrivateThread_TheBotStopsSeeingIt()
    {
        await using var f = ThreadTestContext.CreatePlain(Writer);
        var thread = f.General.PrivateThread("staff", f.Alice);
        thread.AddMember(f.Discord.ApplicationId);

        await f.Rest.LeaveGuildThreadAsync(thread.Id, cancellationToken: Ct);

        await NoAccess(() => f.Rest.GetChannelAsync(thread.Id, cancellationToken: Ct));
    }

    [Fact]
    [Parity(SendKey)]
    public async Task SendMessage_InAThread_TheAuthorJoinsItOnce()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");

        await f.SendAsync(thread.Id);
        await f.SendAsync(thread.Id);
        thread.Message("hello", bob);

        var members = await f.Rest.GetGuildThreadUsersAsync(thread.Id).ToListAsync(Ct);
        Assert.Equal(new[] { f.Discord.ApplicationId, f.Alice, bob }.Order(), members.Select(member => member.Id));
    }

    [Fact]
    [Parity(SendKey)]
    public async Task SendMessage_Mention_AddsNobody()
    {
        // Discord adds the mentioned users; the fake does not (known gap, ADR 0020, § 3).
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");

        await f.SendAsync(thread.Id, $"<@{bob}>");

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.GetGuildThreadUserAsync(thread.Id, bob, cancellationToken: Ct)
        );
    }

    [Fact]
    [Parity("PUT /channels/{channel_id}/messages/pins/{message_id}")]
    public async Task Pin_InAThread_ThePinnerJoinsAsTheAuthorOfTheSystemMessage()
    {
        // A hypothesis (UR-221).
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var message = thread.Message("keep", f.Alice);

        await f.Rest.PinMessageAsync(thread.Id, message, cancellationToken: Ct);

        Assert.Equal(2, (await f.GetThreadAsync(thread.Id)).UserCount);
    }

    [Fact]
    [Parity("callback:4")]
    public async Task InteractionResponseAndFollowup_InAThread_AddNoMember()
    {
        // A hypothesis (ADR 0020, § 3; UR-221).
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);

        await f
            .Discord.Interactions.SlashCommand("ping", f.Alice, thread.Id)
            .ExecuteAsync(
                async i =>
                {
                    await i.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
                    await i.SendFollowupMessageAsync("again", cancellationToken: Ct);
                },
                cancellationToken: Ct
            );

        Assert.Equal(1, (await f.GetThreadAsync(thread.Id)).UserCount);
    }

    [Theory]
    [Parity(ListKey)]
    [InlineData("kick")]
    [InlineData("ban")]
    [InlineData("leave")]
    public async Task LeavingTheGuild_LeavesItsThreads(string way)
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bob = f.Guild.Member("bob");
        thread.AddMember(bob);

        if (way == "ban")
        {
            await f.Rest.BanGuildUserAsync(f.Guild.Id, bob, cancellationToken: Ct);
        }
        else if (way == "kick")
        {
            await f.Rest.KickGuildUserAsync(f.Guild.Id, bob, cancellationToken: Ct);
        }
        else
        {
            f.Guild.RemoveMember(bob);
        }

        Assert.Equal(f.Alice, Assert.Single(await f.Rest.GetGuildThreadUsersAsync(thread.Id).ToListAsync(Ct)).Id);
        Assert.Equal(1, (await f.GetThreadAsync(thread.Id)).UserCount);
    }

    [Fact]
    [Parity(ListKey)]
    public async Task LeaveGuild_TheBot_LeavesItsThreadsAndReturnsOutOfThem()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("topic", f.Alice);
        var bot = f.Discord.ApplicationId;
        thread.AddMember(bot);

        await f.Rest.LeaveGuildAsync(f.Guild.Id, cancellationToken: Ct);
        f.Guild.Member(bot);

        Assert.Equal(f.Alice, Assert.Single(await f.Rest.GetGuildThreadUsersAsync(thread.Id).ToListAsync(Ct)).Id);
    }

    [Fact]
    [Parity(AddKey)]
    [Parity(JoinKey)]
    [Parity("30033")]
    public async Task Members_PastOneThousand_Return30033AndASenderDoesNotJoin()
    {
        await using var f = ThreadTestContext.Create();
        var thread = f.General.Thread("crowd", f.Alice);
        var others = Enumerable.Range(0, 999).Select(i => f.Guild.Member($"m{i}")).ToList();
        foreach (var other in others)
        {
            thread.AddMember(other);
        }

        var late = f.Guild.Member("late");

        await AssertRefusedAsync(HttpStatusCode.BadRequest, 30033, () =>
            f.Rest.AddGuildThreadUserAsync(thread.Id, late, cancellationToken: Ct)
        );
        await AssertRefusedAsync(HttpStatusCode.BadRequest, 30033, () => f.Rest.JoinGuildThreadAsync(thread.Id, cancellationToken: Ct));
        Assert.Throws<InvalidOperationException>(() => thread.AddMember(late));
        // A member of the thread is still accepted, and a message is sent without its author joining.
        await f.Rest.AddGuildThreadUserAsync(thread.Id, f.Alice, cancellationToken: Ct);
        await f.SendAsync(thread.Id);
        thread.Message("me too", late);

        await AssertRefusedAsync(HttpStatusCode.NotFound, 10007, () =>
            f.Rest.GetGuildThreadUserAsync(thread.Id, late, cancellationToken: Ct)
        );
        Assert.Equal(50, (await f.GetThreadAsync(thread.Id)).UserCount);
    }
}
