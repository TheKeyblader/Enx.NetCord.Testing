using System.Collections.Concurrent;
using System.Text;
using Enx.NetCord.Testing.Gateway;
using Enx.NetCord.Testing.Recording;
using Enx.NetCord.Testing.Rest;
using Microsoft.Extensions.Time.Testing;
using NetCord.Gateway;
using NetCord.Gateway.Voice;
using NetCord.Logging;
using NetCord.Rest;
using Xunit;
using WebSocketCloseStatus = System.Net.WebSockets.WebSocketCloseStatus;

namespace Enx.NetCord.Testing.Tests.Gateway;

/// <summary>
/// M3-11: <c>discord.Gateway.Dispatch</c> (ADR 0009, § 8), an event that does not come from the state, received by the real NetCord client. The
/// payloads are written by the tests, not by the fake: these tests cover no event row of <c>docs/parity/gateway.md</c>.
/// </summary>
public sealed class GatewayDispatchCommandTests
{
    // Explicit guild IDs whose millisecond decides the shard: (id >> 22) % 2.
    private const ulong EvenGuildId = 100_000_000_000UL << 22;
    private const ulong OddGuildId = 100_000_000_001UL << 22;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- Delivery -------------------------------------------------------------------------

    [Fact, Parity("op 0")]
    public async Task Dispatch_EventTheStateDoesNotModel_RaisesTheNetCordEvent()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildIntegrations);
        var sequence = client.SequenceNumber;
        var received = new List<ulong>();
        client.GuildIntegrationsUpdate += args =>
        {
            received.Add(args.GuildId);
            return default;
        };

        discord.Gateway.Dispatch("GUILD_INTEGRATIONS_UPDATE", $$"""{"guild_id":"{{guild.Id}}"}""", guild.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([guild.Id], received);
        Assert.Equal(sequence + 1, client.SequenceNumber);
        Assert.Empty(discord.Recorded.Requests);
    }

    [Theory, Parity("op 0")]
    [InlineData("BRAND_NEW_EVENT")]
    [InlineData("QUOTED_\"É\\_EVENT")] // escaped in the envelope, read back as given
    public async Task Dispatch_EventUnknownToNetCord_RaisesUnknownEventWithThePayload(string eventName)
    {
        // No intent is tied to an unknown name: a session without any receives it.
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var received = new List<(string Name, string Json)>();
        client.UnknownEvent += args =>
        {
            received.Add((args.Name, args.Data.GetRawText()));
            return default;
        };

        discord.Gateway.Dispatch(eventName, """{"answer":42}""");
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([(eventName, """{"answer":42}""")], received);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Dispatch_PayloadNetCordCannotRead_RaisesNothingAndKeepsTheSessionReady(bool subscribed)
    {
        // GUILD_INTEGRATIONS_UPDATE changes no cache: NetCord reads it, and logs the failure, only for a subscribed handler.
        await using var discord = FakeDiscord.Create();
        var logger = new ErrorLogger();
        using var client = discord.CreateGatewayClient(new() { Intents = GatewayIntents.GuildIntegrations, Logger = logger });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        var sessionId = client.SessionId;
        var received = 0;
        if (subscribed)
        {
            client.GuildIntegrationsUpdate += _ =>
            {
                received++;
                return default;
            };
        }

        discord.Gateway.Dispatch("GUILD_INTEGRATIONS_UPDATE", """{"guild_id":"not a snowflake"}""", 1);
        await discord.Gateway.FlushAsync(Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        Assert.Equal(0, received);
        Assert.Equal(sessionId, client.SessionId);
        Assert.Equal(
            subscribed ? 1 : 0,
            logger.Errors.Count(message => message.Contains("GUILD_INTEGRATIONS_UPDATE", StringComparison.Ordinal))
        );
    }

    [Fact]
    public async Task Dispatch_AnyJsonObject_IsWrittenAsIsInTheFrame()
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        const string json = """{ "b": 1.50,  "a": "é\u00e9 👍", "a": null, "token": "voice" }""";

        discord.Gateway.Dispatch("BRAND_NEW_EVENT", json);

        var frame = Frames(discord)[^1];
        Assert.Equal((0, "BRAND_NEW_EVENT", client.SessionId), (frame.Opcode, frame.EventName, frame.SessionId));
        Assert.Equal($$"""{"t":"BRAND_NEW_EVENT","s":{{frame.Sequence}},"op":0,"d":{{json}}}""", Encoding.UTF8.GetString(frame.Json!));
        await discord.Gateway.FlushAsync(Ct);
    }

    [Fact, Parity("op 4")]
    public async Task Dispatch_VoiceServerUpdate_CompletesJoinVoiceChannelAsync()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var lounge = guild.VoiceChannel("lounge");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates);

        // The virtual clock never moves: only the dispatch can complete the join.
        var join = client.JoinVoiceChannelAsync(guild.Id, lounge.Id, timeProvider: new FakeTimeProvider(), cancellationToken: Ct);
        discord.Gateway.Dispatch(
            "VOICE_SERVER_UPDATE",
            $$"""{"token":"voice-token","guild_id":"{{guild.Id}}","endpoint":"voice.discord.test"}""",
            guild.Id
        );

        using var voice = await join.WaitAsync(Ct);
        Assert.Equal((guild.Id, client.SessionId), (voice.GuildId, voice.SessionId));
    }

    [Fact]
    public async Task Dispatch_MessageWithoutTheMessageContentIntent_KeepsItsContentAndLeavesTheStateUnchanged()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var general = guild.TextChannel("general");
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var received = Receive(client);

        discord.Gateway.Dispatch("MESSAGE_CREATE", MessageJson(guild.Id, general.Id, "from nowhere"), guild.Id);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["from nowhere"], received);
        var error = await Assert.ThrowsAsync<RestException>(() => client.Rest.GetMessageAsync(general.Id, 77, cancellationToken: Ct));
        Assert.Equal(10008, error.Error!.Code);
    }

    [Fact]
    public async Task Dispatch_GuildWithoutTheBot_IsReceived()
    {
        // Unlike a fact of the state, which the membership filter drops.
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, GatewayIntents.GuildIntegrations);
        var received = 0;
        client.GuildIntegrationsUpdate += _ =>
        {
            received++;
            return default;
        };

        discord.Gateway.Dispatch("GUILD_INTEGRATIONS_UPDATE", """{"guild_id":"1"}""", 1);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(1, received);
    }

    // ----- Intents and shards ---------------------------------------------------------------

    [Theory, Parity("intents-filter")]
    [InlineData("GUILD_INTEGRATIONS_UPDATE", true, GatewayIntents.GuildIntegrations, true)]
    [InlineData("GUILD_INTEGRATIONS_UPDATE", true, GatewayIntents.AllNonPrivileged & ~GatewayIntents.GuildIntegrations, false)]
    [InlineData("MESSAGE_POLL_VOTE_ADD", true, GatewayIntents.GuildMessagePolls, true)]
    [InlineData("MESSAGE_POLL_VOTE_ADD", true, GatewayIntents.DirectMessagePolls, false)]
    [InlineData("MESSAGE_POLL_VOTE_ADD", false, GatewayIntents.GuildMessagePolls, false)]
    [InlineData("MESSAGE_POLL_VOTE_ADD", false, GatewayIntents.DirectMessagePolls, true)]
    [InlineData("ENTITLEMENT_CREATE", false, (GatewayIntents)0, true)]
    [InlineData("guild_integrations_update", true, (GatewayIntents)0, true)] // not the documented name: an unknown event
    public async Task Dispatch_Event_IsFilteredByTheIntentsOfItsName(string eventName, bool inGuild, GatewayIntents intents, bool expected)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, intents);
        var sequence = client.SequenceNumber;

        discord.Gateway.Dispatch(eventName, "{}", inGuild ? OddGuildId : null);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(expected, Frames(discord).Any(f => f.EventName == eventName));
        Assert.Equal(expected ? sequence + 1 : sequence, client.SequenceNumber); // a filtered event takes no sequence number
    }

    [Theory, Parity("shard-routing")]
    [InlineData(EvenGuildId, 0)]
    [InlineData(OddGuildId, 1)]
    [InlineData(null, 0)]
    public async Task Dispatch_TwoShards_ReachesTheOneOfTheGuildOrShardZero(ulong? guildId, int expected)
    {
        await using var discord = FakeDiscord.Create();
        using var sharded = discord.CreateShardedGatewayClient(new() { TotalShardCount = 2 });
        var received = new List<int>();
        sharded.UnknownEvent += (shard, _) =>
        {
            received.Add(shard.Shard!.Value.Id);
            return default;
        };
        await sharded.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(sharded, Ct);

        // The guild_id of the payload is not read: only the argument routes.
        discord.Gateway.Dispatch("BRAND_NEW_EVENT", $$"""{"guild_id":"{{OddGuildId}}"}""", guildId);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal([expected], received);
    }

    [Fact]
    public async Task Dispatch_SeveralClients_ReachesEachOneWithItsOwnSequence()
    {
        await using var discord = FakeDiscord.Create();
        discord.Seed.Guild("Test");
        using var first = await StartAsync(discord, GatewayIntents.Guilds);
        using var second = await StartAsync(discord, 0);

        discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}");
        await discord.Gateway.FlushAsync(Ct);

        // READY, GUILD_CREATE and the event for the first; READY and the event for the second.
        var frames = Frames(discord).Where(f => f.EventName == "BRAND_NEW_EVENT").Select(f => (f.SessionId, f.Sequence));
        Assert.Equal([(first.SessionId, (int?)3), (second.SessionId, (int?)2)], frames);
    }

    // ----- Order and replay -----------------------------------------------------------------

    [Fact]
    public async Task Dispatch_BetweenTwoFacts_KeepsTheOrderOfTheCalls()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent);
        var received = Receive(client);
        client.UnknownEvent += args =>
        {
            received.Add(args.Name);
            return default;
        };

        // The Gateway lock keeps the background pump away: only the command can dispatch the first message before its event.
        lock (discord.GatewayServer.Gate)
        {
            general.Message("before", alice);
            discord.Gateway.Dispatch("FIRST_EVENT", "{}");
            discord.Gateway.Dispatch("SECOND_EVENT", "{}");
            general.Message("after", alice);
        }

        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["before", "FIRST_EVENT", "SECOND_EVENT", "after"], received);
    }

    [Fact]
    public async Task Dispatch_FromAHandler_IsCoveredByTheBarrierInProgress()
    {
        await using var discord = FakeDiscord.Create();
        var guild = discord.Seed.Guild("Test");
        var (general, alice) = (guild.TextChannel("general"), guild.Member("alice"));
        using var client = await StartAsync(discord, GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var received = new List<string>();
        client.MessageCreate += _ =>
        {
            discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}");
            return default;
        };
        client.UnknownEvent += args =>
        {
            received.Add(args.Name);
            return default;
        };

        general.Message("hello", alice);
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["BRAND_NEW_EVENT"], received);
    }

    [Fact(Timeout = 30_000), Parity("resume-replay")]
    public async Task Dispatch_WhileTheClientIsClosed_IsReplayedOnceByTheResume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var received = ReceiveUnknown(client);
        var (sessionId, sequence) = (client.SessionId!, client.SequenceNumber);

        await client.CloseAsync((WebSocketCloseStatus)4000, cancellationToken: ct);
        discord.Gateway.Dispatch("MISSED_EVENT", """{"n":1}""");
        await discord.Gateway.FlushAsync(ct);
        Assert.Empty(received);

        await client.ResumeAsync(sessionId, sequence, ct);
        await discord.Gateway.WaitForReadyAsync(client, ct);

        Assert.Equal(["""MISSED_EVENT {"n":1}"""], received);
        (string?, int?, bool)[] expected = [("MISSED_EVENT", sequence + 1, true), ("RESUMED", sequence + 2, false)];
        Assert.Equal(
            expected,
            Frames(discord).Where(f => f.ConnectionNumber == 2 && f.Opcode == 0).Select(f => (f.EventName, f.Sequence, f.IsReplay))
        );
    }

    [Fact(Timeout = 30_000), Parity("resume-replay")]
    public async Task Dispatch_RightAfterADisconnect_IsReceivedOnceByTheReconnectedClient()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var received = ReceiveUnknown(client);

        discord.Gateway.Disconnect(DiscordGatewayCloseCode.UnknownError, client);
        discord.Gateway.Dispatch("MISSED_EVENT", "{}");
        await discord.Gateway.WaitForReadyAsync(client, ct);

        Assert.Equal(["MISSED_EVENT {}"], received);
    }

    // ----- Refusals -------------------------------------------------------------------------

    [Fact]
    public async Task Dispatch_NullArgument_ThrowsArgumentNullException()
    {
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentNullException>("eventName", () => discord.Gateway.Dispatch(null!, "{}"));
        Assert.Throws<ArgumentNullException>("dataJson", () => discord.Gateway.Dispatch("BRAND_NEW_EVENT", null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("READY")]
    [InlineData("RESUMED")]
    public async Task Dispatch_EmptyOrReservedName_ThrowsArgumentException(string eventName)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var count = Frames(discord).Count;

        Assert.Throws<ArgumentException>("eventName", () => discord.Gateway.Dispatch(eventName, "{}"));
        Assert.Equal(count, Frames(discord).Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("{} {}")]
    [InlineData("""{"a":1,}""")]
    [InlineData("{} // comment")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("42")]
    public async Task Dispatch_NotAJsonObject_ThrowsArgumentException(string dataJson)
    {
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var count = Frames(discord).Count;

        Assert.Throws<ArgumentException>("dataJson", () => discord.Gateway.Dispatch("BRAND_NEW_EVENT", dataJson));
        Assert.Equal(count, Frames(discord).Count);
    }

    [Fact]
    public async Task Dispatch_LoneSurrogate_ThrowsArgumentException()
    {
        // Not an InlineData: the test runner cannot serialize such a string.
        await using var discord = FakeDiscord.Create();

        Assert.Throws<ArgumentException>("dataJson", () => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{\"a\":\"\ud800\"}"));
    }

    [Fact]
    public async Task Dispatch_DeepestObjectNetCordCanRead_IsReceivedAndADeeperOneIsRefused()
    {
        // With the envelope, 63 levels make 64, the depth a JSON reader accepts by default.
        await using var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        var received = ReceiveUnknown(client);

        discord.Gateway.Dispatch("DEEP_EVENT", Nested(63));
        await discord.Gateway.FlushAsync(Ct);

        Assert.Equal(["DEEP_EVENT " + Nested(63)], received);
        Assert.Throws<ArgumentException>("dataJson", () => discord.Gateway.Dispatch("DEEP_EVENT", Nested(64)));

        static string Nested(int depth) => "{\"a\":" + new string('[', depth - 1) + new string(']', depth - 1) + "}";
    }

    [Fact]
    public async Task Dispatch_NoLiveSession_ThrowsInvalidOperationException()
    {
        await using var discord = FakeDiscord.Create();
        var never = Assert.Throws<InvalidOperationException>(() => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}"));

        using var client = await StartAsync(discord, 0);
        await client.CloseAsync(cancellationToken: Ct); // 1000 ends the session
        var closed = Assert.Throws<InvalidOperationException>(() => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}"));

        Assert.StartsWith("No gateway client has a session to receive the event BRAND_NEW_EVENT.", never.Message, StringComparison.Ordinal);
        Assert.Equal(never.Message, closed.Message);
    }

    [Fact, Parity("shard-routing")]
    public async Task Dispatch_ShardWithoutSession_ThrowsAndNamesTheConnectedShards()
    {
        await using var discord = FakeDiscord.Create();
        using var client = discord.CreateGatewayClient(new() { Shard = new Shard(1, 2) });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);

        var guild = Assert.Throws<InvalidOperationException>(() => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}", EvenGuildId));
        var none = Assert.Throws<InvalidOperationException>(() => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}"));

        Assert.Contains($"covers the shard of the guild {EvenGuildId}", guild.Message, StringComparison.Ordinal);
        Assert.Contains("covers shard 0, which receives the events without guild", none.Message, StringComparison.Ordinal);
        Assert.Contains("the connected shards are 1 of 2.", none.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dispatch_AfterTheFakeIsDisposed_ThrowsObjectDisposedException()
    {
        var discord = FakeDiscord.Create();
        using var client = await StartAsync(discord, 0);
        await discord.DisposeAsync();

        Assert.Throws<ObjectDisposedException>(() => discord.Gateway.Dispatch("BRAND_NEW_EVENT", "{}"));
    }

    [Fact]
    public async Task Dispatch_AfterThePumpFailed_ThrowsWithTheCause()
    {
        await using var discord = FakeDiscord.Create();
        var server = new FakeGatewayServer(
            discord.State,
            discord.Token.RawToken,
            discord.ApplicationId,
            RestPipelineContext.DefaultHostname,
            TimeSpan.FromSeconds(45),
            GatewayIntents.MessageContent,
            translate: _ => throw new FormatException("translation bug")
        );
        try
        {
            using var connection = server.CreateProvider().CreateConnection();
            await connection.OpenAsync(GatewayTestSupport.DefaultUri, Ct);
            await GatewayTestSupport.IdentifyAsync(connection, discord);
            discord.Seed.User("alice");

            var error = Assert.Throws<InvalidOperationException>(() =>
                new FakeDiscordGateway(server, discord.Token).Dispatch("BRAND_NEW_EVENT", "{}")
            );

            Assert.IsType<FormatException>(error.InnerException);
        }
        finally
        {
            server.Close();
        }
    }

    // ----- Support --------------------------------------------------------------------------

    private static async Task<GatewayClient> StartAsync(FakeDiscord discord, GatewayIntents intents)
    {
        var client = discord.CreateGatewayClient(new() { Intents = intents });
        await client.StartAsync(cancellationToken: Ct);
        await discord.Gateway.WaitForReadyAsync(client, Ct);
        return client;
    }

    private static List<string> Receive(GatewayClient client)
    {
        var received = new List<string>();
        client.MessageCreate += message =>
        {
            received.Add(message.Content);
            return default;
        };
        return received;
    }

    private static List<string> ReceiveUnknown(GatewayClient client)
    {
        var received = new List<string>();
        client.UnknownEvent += args =>
        {
            received.Add($"{args.Name} {args.Data.GetRawText()}");
            return default;
        };
        return received;
    }

    private static string MessageJson(ulong guildId, ulong channelId, string content) => $$"""
        {
          "id": "77", "channel_id": "{{channelId}}", "guild_id": "{{guildId}}", "content": "{{content}}", "type": 0, "flags": 0,
          "author": { "id": "78", "username": "nobody", "discriminator": "0", "global_name": null, "avatar": null },
          "timestamp": "2026-01-01T00:00:00+00:00", "edited_timestamp": null, "tts": false, "mention_everyone": false,
          "mentions": [], "mention_roles": [], "attachments": [], "embeds": [], "components": [], "pinned": false
        }
        """;

    private static IReadOnlyList<GatewayFrameEntry> Frames(FakeDiscord discord) => discord.GatewayServer.Frames.Snapshot();

    private sealed class ErrorLogger : IGatewayLogger
    {
        public ConcurrentQueue<string> Errors { get; } = new();

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Errors.Enqueue(formatter(state, exception));
            }
        }
    }
}
