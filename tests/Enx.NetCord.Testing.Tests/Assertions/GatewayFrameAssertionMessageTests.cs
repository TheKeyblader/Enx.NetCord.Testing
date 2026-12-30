using Enx.NetCord.Testing.Tests.Gateway;
using NetCord.Gateway;
using NetCord.Gateway.WebSockets;
using NetCord.Rest;
using Xunit;
using static Enx.NetCord.Testing.Tests.Assertions.GatewayFrameAssertionTestSupport;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;

namespace Enx.NetCord.Testing.Tests.Assertions;

/// <summary>M3-10B: what the failure message of the Gateway frame assertions says. Its exact text is not a contract.</summary>
public sealed class GatewayFrameAssertionMessageTests
{
    private const string MessageCreate = "MESSAGE_CREATE";
    private const string ReplayNote = "A frame marked (replay) was sent again by a RESUME";
    private const string SessionsNote = "The matches were written to";
    private const string NothingToClientNote = "No frame was written to a client";
    private const string SnapshotNote = "The assertion reads this snapshot only";
    private const string UnseenChannelNote = "The bot may not see the channel";
    private const string BanNote = "BAN_MEMBERS or VIEW_AUDIT_LOG";
    private const string InviteNote = "MANAGE_CHANNELS in the channel of the invite";
    private const string ScheduledEventNote = "The bot may not see the scheduled event";
    private const string AutoModerationNote = "this event needs MANAGE_GUILD in the guild";
    private const string AuditLogNote =
        "The bot may lack a permission: this event needs VIEW_AUDIT_LOG in the guild. A gesture of the seed writes an audit log entry only when it names its author, such as with moderatorId.";
    private const string UnseenThreadNote =
        "The bot may not see the thread: it needs to see its parent channel and, for a private thread, to be in it or have MANAGE_THREADS.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Message_PositiveAssertion_ShowsTheSentenceTheSectionsAndTheSnapshotNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldHaveDispatched(MessageCreate, f => f.IsReplay));

        Assert.StartsWith(
            $"Expected at least one dispatch of MESSAGE_CREATE where f => f.IsReplay, but found none.\n\n",
            message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"Dispatches of MESSAGE_CREATE (1 of {frames.Count} frames examined; * = match):\n  #5 c1 -> MESSAGE_CREATE s=3  {{\"",
            message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"\n\nOther frames ({frames.Count - 1}):\n  #1 c1 -> Hello (10)\n  #2 c1 <- Identify (2)\n  #3 c1 -> READY s=1\n  #4 c1 -> GUILD_CREATE s=2",
            message,
            StringComparison.Ordinal
        );
        Assert.Contains(SnapshotNote, message, StringComparison.Ordinal);
        Assert.DoesNotContain(NothingToClientNote, message, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_NegativeAssertion_ListsTheMatchesAloneWithoutNote()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var client = await StartAsync(discord);
        var frames = discord.Recorded.GatewayFrames;

        var dispatched = Fail(() => frames.ShouldNotHaveDispatched("GUILD_CREATE"));
        var sent = Fail(() => frames.ShouldNotHaveSent(GatewayOpcode.Identify));

        Assert.StartsWith("Expected no dispatch of GUILD_CREATE, but found 1.", dispatched, StringComparison.Ordinal);
        Assert.Contains("\n* #4 c1 -> GUILD_CREATE s=2  {", dispatched, StringComparison.Ordinal);
        Assert.StartsWith("Expected no Identify (2) frame from a client, but found 1.", sent, StringComparison.Ordinal);
        Assert.Contains(
            "Identify (2) frames from a client (1 of 4 frames examined; * = match):\n* #2 c1 <- Identify (2)  {",
            sent,
            StringComparison.Ordinal
        );
        foreach (var message in new[] { dispatched, sent })
        {
            Assert.DoesNotContain("Other frames", message, StringComparison.Ordinal);
            Assert.DoesNotContain(SnapshotNote, message, StringComparison.Ordinal);
            Assert.DoesNotContain(NothingToClientNote, message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Message_ExactlyOneDispatchReplayed_ShowsTheReplayNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var message = Fail(() => discord.Recorded.GatewayFrames.ShouldHaveDispatchedOnce(MessageCreate));

        Assert.StartsWith("Expected exactly one dispatch of MESSAGE_CREATE, but found 2.", message, StringComparison.Ordinal);
        Assert.Contains("c2 -> MESSAGE_CREATE s=3 (replay)", message, StringComparison.Ordinal);
        Assert.Contains("<- close 4000", message, StringComparison.Ordinal);
        Assert.Contains(ReplayNote, message, StringComparison.Ordinal);
        Assert.DoesNotContain(SessionsNote, message, StringComparison.Ordinal);
        Assert.DoesNotContain(SnapshotNote, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_ExactlyOneDispatchWrittenToTwoSessions_ShowsTheSessionsNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var first = await StartAsync(discord);
        using var second = await StartAsync(discord);
        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        var once = Fail(() => frames.ShouldHaveDispatchedOnce(MessageCreate));
        var negative = Fail(() => frames.ShouldNotHaveDispatched(MessageCreate));

        Assert.Contains("\n\nThe matches were written to 2 sessions: every session", once, StringComparison.Ordinal);
        Assert.DoesNotContain(ReplayNote, once, StringComparison.Ordinal);
        Assert.DoesNotContain(SessionsNote, negative, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_ExactlyOneDispatchOnTwoConnectionsOfOneResumedSession_ShowsNoSessionsNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        general.Message("before", alice);
        await discord.Gateway.FlushAsync(Ct);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);
        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: Ct);
        await client.ResumeAsync(sessionId, sequence, Ct); // nothing was missed: no dispatch is sent again
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        general.Message("after", alice);
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldHaveDispatchedOnce(MessageCreate));

        Assert.Equal([1, 2], frames.ShouldHaveDispatched(MessageCreate).Select(f => f.ConnectionNumber));
        Assert.DoesNotContain(SessionsNote, message, StringComparison.Ordinal);
        Assert.DoesNotContain(ReplayNote, message, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task Message_ExactlyOneDispatchToTwoSessionsOfOneConnection_ShowsTheSessionsNote()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        general.Message("before", alice);
        await discord.Gateway.FlushAsync(TestContext.Current.CancellationToken);

        discord.Gateway.InvalidateSession(client: client); // NetCord identifies again on the same connection
        await discord.Gateway.WaitForReadyAsync(client, TestContext.Current.CancellationToken);
        general.Message("after", alice);
        await discord.Gateway.FlushAsync(TestContext.Current.CancellationToken);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldHaveDispatchedOnce(MessageCreate));

        Assert.Equal([1, 1], frames.ShouldHaveDispatched(MessageCreate).Select(f => f.ConnectionNumber));
        Assert.Contains("\n\nThe matches were written to 2 sessions: every session", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BRAND\nNEW")]
    [InlineData("BRAND\rNEW")]
    public async Task Message_EventNameWithALineBreak_StaysOnOneLine(string eventName)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        discord.Gateway.Dispatch(eventName, "{}");
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldHaveSent(GatewayOpcode.Resume));

        Assert.Contains("\n  #4 c1 -> BRAND NEW s=2\n", message, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_NoFrameWrittenToAClient_SaysSoForDispatchesOnly()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        RecordedGatewayFrame[] sentOnly = [.. discord.Recorded.GatewayFrames.Where(f => f.Direction == GatewayFrameDirection.FromClient)];
        RecordedGatewayFrame[] nothing = [];

        var empty = Fail(() => nothing.ShouldHaveDispatchedOnce("READY"));
        var clientOnly = Fail(() => sentOnly.ShouldHaveDispatched("READY"));
        var sent = Fail(() => nothing.ShouldHaveSent(GatewayOpcode.Identify));

        Assert.StartsWith(
            "Expected exactly one dispatch of READY, but found none.\n\nNo Gateway frame was recorded.\n\n",
            empty,
            StringComparison.Ordinal
        );
        Assert.Contains(NothingToClientNote, empty, StringComparison.Ordinal);
        Assert.Contains(SnapshotNote, empty, StringComparison.Ordinal);
        Assert.Contains(NothingToClientNote, clientOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("Dispatches of READY", clientOnly, StringComparison.Ordinal);
        Assert.StartsWith(
            "Expected at least one Identify (2) frame from a client, but found none.\n\nNo Gateway frame was recorded.\n\n",
            sent,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(NothingToClientNote, sent, StringComparison.Ordinal);
        Assert.Contains(SnapshotNote, sent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MESSAGE_CREATE", UnseenChannelNote)]
    [InlineData("MESSAGE_UPDATE", UnseenChannelNote)]
    [InlineData("MESSAGE_DELETE", UnseenChannelNote)]
    [InlineData("MESSAGE_DELETE_BULK", UnseenChannelNote)]
    [InlineData("MESSAGE_REACTION_ADD", UnseenChannelNote)]
    [InlineData("MESSAGE_REACTION_REMOVE", UnseenChannelNote)]
    [InlineData("MESSAGE_REACTION_REMOVE_ALL", UnseenChannelNote)]
    [InlineData("MESSAGE_REACTION_REMOVE_EMOJI", UnseenChannelNote)]
    [InlineData("MESSAGE_POLL_VOTE_ADD", UnseenChannelNote)]
    [InlineData("MESSAGE_POLL_VOTE_REMOVE", UnseenChannelNote)]
    [InlineData("CHANNEL_PINS_UPDATE", UnseenChannelNote)]
    [InlineData("TYPING_START", UnseenChannelNote)]
    [InlineData("GUILD_BAN_ADD", BanNote)]
    [InlineData("GUILD_BAN_REMOVE", BanNote)]
    [InlineData("INVITE_CREATE", InviteNote)]
    [InlineData("INVITE_DELETE", InviteNote)]
    [InlineData("THREAD_CREATE", UnseenThreadNote)]
    [InlineData("THREAD_UPDATE", UnseenThreadNote)]
    [InlineData("THREAD_DELETE", UnseenThreadNote)]
    [InlineData("THREAD_MEMBER_UPDATE", UnseenThreadNote)]
    [InlineData("THREAD_MEMBERS_UPDATE", UnseenThreadNote)]
    [InlineData("GUILD_SCHEDULED_EVENT_CREATE", ScheduledEventNote)]
    [InlineData("GUILD_SCHEDULED_EVENT_UPDATE", ScheduledEventNote)]
    [InlineData("GUILD_SCHEDULED_EVENT_DELETE", ScheduledEventNote)]
    [InlineData("GUILD_SCHEDULED_EVENT_USER_ADD", ScheduledEventNote)]
    [InlineData("GUILD_SCHEDULED_EVENT_USER_REMOVE", ScheduledEventNote)]
    [InlineData("AUTO_MODERATION_RULE_CREATE", AutoModerationNote)]
    [InlineData("AUTO_MODERATION_RULE_UPDATE", AutoModerationNote)]
    [InlineData("AUTO_MODERATION_RULE_DELETE", AutoModerationNote)]
    [InlineData("AUTO_MODERATION_ACTION_EXECUTION", AutoModerationNote)]
    [InlineData("GUILD_AUDIT_LOG_ENTRY_CREATE", AuditLogNote)]
    [InlineData("STAGE_INSTANCE_CREATE", null)]
    [InlineData("THREAD_LIST_SYNC", null)]
    [InlineData("GUILD_MEMBER_ADD", null)]
    public async Task Message_MissingDispatch_NamesThePermissionCauseOfItsEventOnly(string eventName, string? expected)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        var frames = discord.Recorded.GatewayFrames; // frames were written to the client: the cause is named all the same
        RecordedGatewayFrame[] nothing = [];

        foreach (
            var message in new[]
            {
                Fail(() => frames.ShouldHaveDispatched(eventName)),
                Fail(() => nothing.ShouldHaveDispatchedOnce(eventName)),
            }
        )
        {
            string[] notes =
            [
                UnseenChannelNote,
                BanNote,
                InviteNote,
                UnseenThreadNote,
                ScheduledEventNote,
                AutoModerationNote,
                AuditLogNote,
            ];
            foreach (var note in notes)
            {
                Assert.Equal(note == expected, message.Contains(note, StringComparison.Ordinal));
            }
        }
    }

    [Theory]
    [InlineData("THREAD_CREATE", false, false)]
    [InlineData("THREAD_UPDATE", false, false)]
    [InlineData("THREAD_DELETE", false, false)]
    [InlineData("THREAD_MEMBER_UPDATE", true, false)]
    [InlineData("THREAD_MEMBERS_UPDATE", false, true)]
    public void Message_MissingThreadMemberDispatch_AddsTheCauseOfItsEvent(string eventName, bool unarchiveOnly, bool intent)
    {
        RecordedGatewayFrame[] nothing = [];

        var message = Fail(() => nothing.ShouldHaveDispatched(eventName));

        Assert.Equal(
            unarchiveOnly,
            message.Contains("MANAGE_THREADS. It is sent only when a thread the bot is in is unarchived.", StringComparison.Ordinal)
        );
        Assert.Equal(
            intent,
            message.Contains(
                "MANAGE_THREADS. About members other than the bot, it also needs the GUILD_MEMBERS intent (GatewayIntents.GuildUsers).",
                StringComparison.Ordinal
            )
        );
    }

    [Fact]
    public async Task Message_DispatchFoundTooOften_NamesNoPermissionCause()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        general.Message("one", alice);
        general.Message("two", alice);
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        string[] messages =
        [
            Fail(() => frames.ShouldHaveDispatchedOnce(MessageCreate)),
            Fail(() => frames.ShouldNotHaveDispatched(MessageCreate)),
        ];

        Assert.All(messages, m => Assert.DoesNotContain(UnseenChannelNote, m, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Message_ClosesAndUnreadableMessages_AreNamed()
    {
        await using var discord = FakeDiscord.Create();
        using (var client = await StartAsync(discord))
        {
            await client.CloseAsync(statusDescription: "bye", cancellationToken: Ct);
        }

        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await connection.SendAsync("{not json"u8.ToArray(), WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, Ct);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldHaveSent((GatewayOpcode)31));

        Assert.StartsWith("Expected at least one opcode 31 frame from a client, but found none.", message, StringComparison.Ordinal);
        Assert.Contains("c1 <- close 1000 \"bye\"", message, StringComparison.Ordinal);
        Assert.Contains("c2 <- unreadable message", message, StringComparison.Ordinal);
        Assert.Contains("c2 -> close 4002 \"", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_DispatchWithoutData_ShowsItsLineAlone()
    {
        // A name that is not valid Unicode text: the one case of a dispatch without data, which a predicate must tolerate.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        await GatewayTestSupport.IdentifyAsync(connection, discord);
        discord.Gateway.Dispatch("BRAND_NEW_EVENT", """{"\ud800":1}""");
        var frames = discord.Recorded.GatewayFrames;

        var frame = frames.ShouldHaveDispatchedOnce("BRAND_NEW_EVENT", f => f.Data is null);
        var message = Fail(() => frames.ShouldNotHaveDispatched("BRAND_NEW_EVENT"));

        Assert.Null(frame.Data);
        Assert.EndsWith("-> BRAND_NEW_EVENT s=2", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_ClientDataThatIsNotValidUtf8_IsNamedInsteadOfThrowing()
    {
        // The JSON reader accepts the byte 0xFF inside a string, and only fails when the text is transcoded.
        await using var discord = FakeDiscord.Create();
        using var connection = await GatewayTestSupport.OpenAsync(discord);
        byte[] sent = [.. "{\"op\":1,\"d\":\""u8, 0xFF, .. "\"}"u8];
        await connection.SendAsync(sent, WebSocketMessageType.Text, WebSocketMessageFlags.EndOfMessage, Ct);
        var frames = discord.Recorded.GatewayFrames;

        var message = Fail(() => frames.ShouldNotHaveSent(GatewayOpcode.Heartbeat));

        Assert.EndsWith("<- Heartbeat (1)  (unreadable data)", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Message_MoreFramesThanTheCap_CountsTheRest()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord);
        for (var i = 0; i < 11; i++)
        {
            discord.Gateway.Dispatch("BRAND_NEW_EVENT", $$"""{"padding":"{{new string('x', 300)}}"}""");
        }

        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        var candidates = Fail(() => frames.ShouldHaveDispatchedOnce("BRAND_NEW_EVENT"));
        var others = Fail(() => frames.ShouldHaveSent(GatewayOpcode.Resume));

        Assert.Contains("\n  … and 1 more", candidates, StringComparison.Ordinal);
        Assert.Contains(new string('x', 100), candidates, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 200), candidates, StringComparison.Ordinal);
        Assert.Contains($"\n  … and {frames.Count - 10} more", others, StringComparison.Ordinal);
        Assert.DoesNotContain("xxxx", others, StringComparison.Ordinal); // other frames are shown without their data
    }

    [Fact]
    public async Task Message_TokensOfTheBotAndOfAnInteraction_AreMasked()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord);
        string? token = null;
        client.InteractionCreate += async interaction =>
        {
            token = interaction.Token;
            await interaction.SendResponseAsync(InteractionCallback.Message("pong"), cancellationToken: Ct);
        };
        await discord.Interactions.SlashCommand("ping", alice, general.Id).DispatchAsync(Ct);
        discord.Gateway.Dispatch("BRAND_NEW_EVENT", """{"token":"voice-secret"}""");
        await discord.Gateway.FlushAsync(Ct);
        var frames = discord.Recorded.GatewayFrames;

        string[] messages =
        [
            Fail(() => frames.ShouldNotHaveSent(GatewayOpcode.Identify)),
            Fail(() => frames.ShouldNotHaveDispatched("INTERACTION_CREATE")),
            Fail(() => frames.ShouldNotHaveDispatched("BRAND_NEW_EVENT")),
        ];

        Assert.NotNull(token);
        Assert.Contains("[redacted]", messages[0], StringComparison.Ordinal);
        Assert.Contains("\"token\":\"[redacted]\"", messages[2], StringComparison.Ordinal);
        Assert.All(messages, m => Assert.DoesNotContain(discord.Token.RawToken, m, StringComparison.Ordinal));
        Assert.All(messages, m => Assert.DoesNotContain(token, m, StringComparison.Ordinal));
        Assert.All(messages, m => Assert.DoesNotContain("voice-secret", m, StringComparison.Ordinal));
    }

    private static string Fail(Action assertion) => Assert.Throws<FakeDiscordAssertionException>(assertion).Message;
}
