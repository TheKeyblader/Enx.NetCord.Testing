using System.Collections;
using Enx.NetCord.Testing.Tests.Gateway;
using NetCord;
using NetCord.Gateway;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Assertions.GatewayFrameAssertionTestSupport;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>M3-10B: <c>ShouldHaveDispatched…</c> and <c>ShouldHaveSent…</c> (ADR 0012, amendment 12D).</summary>
public sealed class RecordedGatewayFrameAssertionsTests
{
    private const string MessageCreate = "MESSAGE_CREATE";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Dispatches -----------------------------------------------------------------------

    [Fact]
    public async Task ShouldHaveDispatched_SeveralMatches_ReturnsTheJournalInstancesInOrder()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        general.Message("one", alice);
        general.Message("two", alice);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        var all = frames.ShouldHaveDispatched(MessageCreate);
        var two = frames.ShouldHaveDispatchedOnce(MessageCreate, f => f.Data!.Value.GetProperty("content").GetString() == "two");
        var ready = frames.ShouldHaveDispatchedOnce("READY");

        var journal = discord.Recorded.GatewayFrames.Where(f => f.EventName == MessageCreate).ToList();
        Assert.Equal(2, all.Count);
        Assert.Same(journal[0], all[0]);
        Assert.Same(journal[1], all[1]);
        Assert.Same(journal[1], two);
        Assert.Same(discord.Recorded.GatewayFrames[2], ready);
    }

    [Fact]
    public async Task ShouldNotHaveDispatched_EventTheIntentsExclude_Succeeds()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord, GatewayIntents.Guilds);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;

        frames.ShouldNotHaveDispatched(MessageCreate);
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveDispatched(MessageCreate));
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveDispatchedOnce(MessageCreate));
    }

    [Fact]
    public async Task ShouldNotHaveDispatched_DispatchThatMatches_ThrowsUnlessThePredicateRejectsIt()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);

        var frames = discord.Recorded.GatewayFrames;

        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldNotHaveDispatched("GUILD_CREATE"));
        frames.ShouldNotHaveDispatched("GUILD_CREATE", f => f.Data!.Value.GetProperty("name").GetString() == "Other");
    }

    [Fact]
    public async Task ShouldHaveDispatchedOnce_EventOfTheTest_Matches()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        discord.Gateway.Dispatch("BRAND_NEW_EVENT", """{"value":1}""");
        await discord.Gateway.FlushAsync(Ct);

        var frame = discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce("BRAND_NEW_EVENT");

        Assert.Equal(1, frame.Data!.Value.GetProperty("value").GetInt32());
    }

    [Fact]
    public async Task ShouldHaveDispatchedOnce_Slice_LeavesOutTheFramesBefore()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("First");
        using var client = await StartAsync(discord);
        var before = discord.Recorded.GatewayFrames.Count;
        discord.Seed.Guild("Second");
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        var created = frames.Skip(before).ShouldHaveDispatchedOnce("GUILD_CREATE");

        Assert.Equal("Second", created.Data!.Value.GetProperty("name").GetString());
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveDispatchedOnce("GUILD_CREATE"));
    }

    // ----- Frames a client sent -------------------------------------------------------------

    [Fact]
    public async Task ShouldHaveSentOnce_MembersRequestedWhenSomeoneJoins_ReturnsTheRequest()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        client.GuildUserAdd += user => client.RequestGuildUsersAsync(new(user.GuildId) { Query = "" }, cancellationToken: Ct);

        guild.Member("bob");
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        frames.ShouldHaveDispatchedOnce("GUILD_MEMBER_ADD");
        var request = frames.ShouldHaveSentOnce(GatewayOpcode.RequestGuildUsers);
        Assert.Equal(guild.Id, request.Data!.Value.GetProperty("guild_id").GetUInt64());
        Assert.Same(request, Assert.Single(frames.ShouldHaveSent(GatewayOpcode.RequestGuildUsers)));
        frames.ShouldNotHaveSent(GatewayOpcode.RequestGuildUsers, f => f.Data!.Value.GetProperty("guild_id").GetUInt64() == 1);
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldNotHaveSent(GatewayOpcode.RequestGuildUsers));
    }

    [Fact]
    public async Task ShouldHaveSent_PresenceAndVoiceState_ReturnsThem()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);

        await client.UpdatePresenceAsync(new(UserStatusType.Idle), cancellationToken: Ct);
        await client.UpdateVoiceStateAsync(new(guild.Id, null), cancellationToken: Ct);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;
        var presence = frames.ShouldHaveSentOnce(GatewayOpcode.PresenceUpdate);
        Assert.Equal("idle", presence.Data!.Value.GetProperty("status").GetString());
        var voice = frames.ShouldHaveSentOnce(GatewayOpcode.VoiceStateUpdate);
        Assert.Equal(guild.Id, voice.Data!.Value.GetProperty("guild_id").GetUInt64());
    }

    [Fact(Timeout = 30_000)]
    public async Task ShouldHaveSentOnce_ClientThatResumed_HasOneIdentifyAndOneResume()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        var before = discord.Recorded.GatewayFrames;
        before.ShouldHaveSentOnce(GatewayOpcode.Identify);
        before.ShouldNotHaveSent(GatewayOpcode.Resume);

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        await discord.Gateway.FlushAsync(TestContext.Current.CancellationToken);

        var after = discord.Recorded.GatewayFrames;
        after.ShouldHaveSentOnce(GatewayOpcode.Resume);
        after.ShouldHaveSentOnce(GatewayOpcode.Identify);
        Assert.Throws<FakeDiscordAssertionException>(() => after.ShouldNotHaveSent(GatewayOpcode.Resume));
    }

    [Fact(Timeout = 30_000)]
    public async Task ShouldHaveSentOnce_ClientWhoseSessionWasInvalidated_FindsTwoIdentifies()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);

        discord.Gateway.InvalidateSession(client: client);
        await discord.Gateway.WaitForReadyAsync(client, TestContext.Current.CancellationToken);

        var frames = discord.Recorded.GatewayFrames;
        Assert.Equal(2, frames.ShouldHaveSent(GatewayOpcode.Identify).Count);
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveSentOnce(GatewayOpcode.Identify));
        frames.ShouldNotHaveSent(GatewayOpcode.Resume);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(43)]
    [InlineData(200)]
    public async Task ShouldHaveSentOnce_OpcodeOutsideTheEnumeration_IsAccepted(int opcode)
    {
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.SendTextAsync(connection, $$"""{"op":{{opcode}},"d":null}""");

        var frames = discord.Recorded.GatewayFrames;

        Assert.Same(frames.Single(f => f.Direction == GatewayFrameDirection.FromClient), frames.ShouldHaveSentOnce((GatewayOpcode)opcode));
        frames.ShouldNotHaveSent(GatewayOpcode.Heartbeat);
    }

    // ----- Barrier, replay and sessions -----------------------------------------------------

    [Fact(Timeout = 30_000)]
    public async Task ShouldHaveSent_HandlerStillSuspended_ReadsWhatIsWrittenWithoutWaiting()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildUsers);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.GuildUserAdd += async user =>
        {
            entered.TrySetResult();
            await release.Task;
            await client.RequestGuildUsersAsync(new(user.GuildId) { Query = "" }, cancellationToken: Ct);
            sent.TrySetResult();
        };

        guild.Member("bob");
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var early = discord.Recorded.GatewayFrames;

        early.ShouldHaveDispatchedOnce("GUILD_MEMBER_ADD");
        early.ShouldNotHaveSent(GatewayOpcode.RequestGuildUsers);
        Assert.Throws<FakeDiscordAssertionException>(() => early.ShouldHaveSent(GatewayOpcode.RequestGuildUsers));

        release.SetResult();
        await sent.Task.WaitAsync(TestContext.Current.CancellationToken);
        await discord.Gateway.FlushAsync(TestContext.Current.CancellationToken);

        discord.Recorded.GatewayFrames.ShouldHaveSentOnce(GatewayOpcode.RequestGuildUsers);
    }

    [Fact]
    public async Task ShouldHaveDispatchedOnce_DispatchReplayedByAResume_NeedsTheReplayFiltered()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct); // from before the message, which is sent again
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var frames = discord.Recorded.GatewayFrames;

        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveDispatchedOnce(MessageCreate));
        Assert.False(frames.ShouldHaveDispatchedOnce(MessageCreate, f => !f.IsReplay).IsReplay);
    }

    [Fact]
    public async Task ShouldHaveDispatchedOnce_TwoClients_NeedsTheSessionFiltered()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        var frames = discord.Recorded.GatewayFrames;

        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveDispatchedOnce(MessageCreate));
        var own = frames.ShouldHaveDispatchedOnce(MessageCreate, f => f.SessionId == second.SessionId);
        Assert.Equal(second.SessionId, own.SessionId);
    }

    // ----- Wrong use ------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("MessageCreate")]
    [InlineData("message_create")]
    [InlineData("MESSAGE CREATE")]
    [InlineData("MESSAGE-CREATE")]
    [InlineData("_MESSAGE")]
    [InlineData("1MESSAGE")]
    [InlineData("MESSAGE_CRÉATE")]
    public void ShouldHaveDispatched_MalformedEventName_ThrowsBeforeEnumerating(string eventName)
    {
        var frames = new EnumerationProbe();
        Action[] calls =
        [
            () => frames.ShouldHaveDispatched(eventName),
            () => frames.ShouldHaveDispatchedOnce(eventName),
            () => frames.ShouldNotHaveDispatched(eventName),
        ];

        foreach (var call in calls)
        {
            var exception = Assert.Throws<ArgumentException>("eventName", call);
            Assert.StartsWith(
                $"The event name '{eventName}' is not valid: write the name Discord sends in the `t` field, in upper snake case, such as MESSAGE_CREATE.",
                exception.Message,
                StringComparison.Ordinal);
        }

        Assert.False(frames.Enumerated);
    }

    [Theory]
    [InlineData(GatewayOpcode.Dispatch, "The opcode Dispatch (0) is sent", "To assert on an event the bot was sent, use ShouldHaveDispatched.")]
    [InlineData(
        GatewayOpcode.Reconnect,
        "The opcode Reconnect (7) is sent",
        "To assert that the bot did not reconnect, use ShouldHaveSentOnce(GatewayOpcode.Identify) and ShouldNotHaveSent(GatewayOpcode.Resume).")]
    [InlineData(GatewayOpcode.InvalidSession, "The opcode InvalidSession (9) is sent", "so no frame from a client can match it.")]
    [InlineData(GatewayOpcode.Hello, "The opcode Hello (10) is sent", "so no frame from a client can match it.")]
    [InlineData(GatewayOpcode.HeartbeatACK, "The opcode HeartbeatACK (11) is sent", "so no frame from a client can match it.")]
    public void ShouldHaveSent_OpcodeOnlyDiscordSends_ThrowsBeforeEnumerating(GatewayOpcode opcode, string start, string advice)
    {
        var frames = new EnumerationProbe();
        Action[] calls =
        [
            () => frames.ShouldHaveSent(opcode),
            () => frames.ShouldHaveSentOnce(opcode),
            () => frames.ShouldNotHaveSent(opcode),
        ];

        foreach (var call in calls)
        {
            var exception = Assert.Throws<ArgumentException>("opcode", call);
            Assert.StartsWith(start, exception.Message, StringComparison.Ordinal);
            Assert.Contains(advice, exception.Message, StringComparison.Ordinal);
        }

        Assert.False(frames.Enumerated);
    }

    [Fact]
    public void Assertions_NullSequenceOrEventName_ThrowArgumentNullException()
    {
        IEnumerable<RecordedGatewayFrame> none = null!;
        var frames = new EnumerationProbe();

        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldHaveDispatched(MessageCreate));
        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldHaveDispatchedOnce(MessageCreate));
        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldNotHaveDispatched(MessageCreate));
        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldHaveSent(GatewayOpcode.Identify));
        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldHaveSentOnce(GatewayOpcode.Identify));
        Assert.Throws<ArgumentNullException>("frames", () => none.ShouldNotHaveSent(GatewayOpcode.Identify));
        Assert.Throws<ArgumentNullException>("eventName", () => frames.ShouldHaveDispatched(null!));
        Assert.Throws<ArgumentNullException>("eventName", () => frames.ShouldHaveDispatchedOnce(null!));
        Assert.Throws<ArgumentNullException>("eventName", () => frames.ShouldNotHaveDispatched(null!));
        Assert.False(frames.Enumerated);
    }

    [Fact]
    public void Assertions_NullElement_ThrowArgumentException()
    {
        RecordedGatewayFrame[] frames = [null!];

        Assert.Throws<ArgumentException>("frames", () => frames.ShouldNotHaveDispatched(MessageCreate));
        Assert.Throws<ArgumentException>("frames", () => frames.ShouldNotHaveSent(GatewayOpcode.Identify));
    }

    [Fact]
    public async Task Predicate_Throwing_IsPropagatedAndOnlySeesTheCandidates()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var frames = discord.Recorded.GatewayFrames;
        var seen = new List<RecordedGatewayFrame>();
        var failure = new InvalidTimeZoneException("boom");

        frames.ShouldHaveDispatchedOnce(
            "GUILD_CREATE",
            f =>
            {
                seen.Add(f);
                return true;
            });
        frames.ShouldHaveSentOnce(
            GatewayOpcode.Identify,
            f =>
            {
                seen.Add(f);
                return true;
            });

        Assert.Equal(["GUILD_CREATE", null], seen.Select(f => f.EventName));
        Assert.Equal([GatewayOpcode.Dispatch, GatewayOpcode.Identify], seen.Select(f => f.Opcode!.Value));
        Assert.Same(failure, Assert.Throws<InvalidTimeZoneException>(() => frames.ShouldHaveDispatched("READY", _ => throw failure)));
    }

    [Fact]
    public async Task Assertions_SnapshotTakenBeforeDispose_StayUsable()
    {
        var discord = FakeDiscord.Create();
        IReadOnlyList<RecordedGatewayFrame> frames;
        using (await StartAsync(discord))
        {
            frames = discord.Recorded.GatewayFrames;
        }

        await discord.DisposeAsync();

        frames.ShouldHaveDispatchedOnce("READY");
        frames.ShouldHaveSentOnce(GatewayOpcode.Identify);
        Assert.Throws<FakeDiscordAssertionException>(() => frames.ShouldHaveSent(GatewayOpcode.Resume));
    }

    private sealed class EnumerationProbe : IEnumerable<RecordedGatewayFrame>
    {
        public bool Enumerated { get; private set; }

        public IEnumerator<RecordedGatewayFrame> GetEnumerator()
        {
            Enumerated = true;
            return Enumerable.Empty<RecordedGatewayFrame>().GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
