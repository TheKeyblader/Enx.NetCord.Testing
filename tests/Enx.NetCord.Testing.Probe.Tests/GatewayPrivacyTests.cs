using System.Text;
using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>
/// The private dispatches of a third party (MP-03D, UR-069): which frames the journal carries without their payload, never compared, never
/// captured, never quoted. Every family of the Discord docs that has no <c>guild_id</c> and names a user or a private channel is covered, on
/// both routes.
/// </summary>
public sealed class GatewayPrivacyTests
{
    private const string Stranger = "777777777777777777";
    private const string StrangerChannel = "555555555555555555";
    private const string StrangerMessage = "666666666666666666";
    private const string Secret = "zzz-secret-of-a-third-party";

    private static readonly Uri GatewayUri = new("wss://gateway.discord.gg/?v=10&encoding=json&compress=uncompressed");

    // The username of a stranger carries the secret: it must never reach the journal; the one of a known account is plain.
    private static string User(string id) => $$"""{"id":"{{id}}","username":"{{(id == Stranger ? Secret + "-name" : "known-name")}}"}""";

    /// <summary>One entry per family: the event, a payload of a stranger, the reason it is dropped.</summary>
    public static TheoryData<string, string, string> Families() => new()
    {
        { "MESSAGE_CREATE", $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}","content":"{{Secret}}","author":{{User(Stranger)}} }""", "foreign-dm" },
        { "MESSAGE_UPDATE", $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}","content":"{{Secret}}","author":{{User(Stranger)}} }""", "foreign-dm" },
        { "MESSAGE_CREATE", $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}","content":"{{Secret}}","author":{{User(Ids.Operator)}},"mentions":[{{User(Stranger)}}]}""", "foreign-dm" },
        { "MESSAGE_CREATE", $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}","content":"x","author":{{User(Ids.Operator)}},"referenced_message":{"id":"1","content":"{{Secret}}","author":{{User(Stranger)}} } }""", "foreign-dm" },
        { "TYPING_START", $$"""{"channel_id":"{{StrangerChannel}}","user_id":"{{Stranger}}","timestamp":1700000000}""", "foreign-dm" },
        { "MESSAGE_REACTION_ADD", $$"""{"user_id":"{{Stranger}}","channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}","emoji":{"id":null,"name":"{{Secret}}" } }""", "foreign-dm" },
        { "MESSAGE_REACTION_ADD", $$"""{"user_id":"{{Ids.Operator}}","channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}","message_author_id":"{{Stranger}}","emoji":{"id":null,"name":"x"} }""", "foreign-dm" },
        { "MESSAGE_REACTION_REMOVE", $$"""{"user_id":"{{Stranger}}","channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}","emoji":{"id":null,"name":"{{Secret}}" } }""", "foreign-dm" },
        { "MESSAGE_REACTION_REMOVE_ALL", $$"""{"channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}"}""", "unknown-private-channel" },
        { "MESSAGE_REACTION_REMOVE_EMOJI", $$"""{"channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}","emoji":{"id":null,"name":"{{Secret}}" } }""", "unknown-private-channel" },
        { "MESSAGE_DELETE", $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}"}""", "unknown-private-channel" },
        { "MESSAGE_DELETE_BULK", $$"""{"ids":["{{StrangerMessage}}"],"channel_id":"{{StrangerChannel}}"}""", "unknown-private-channel" },
        { "CHANNEL_PINS_UPDATE", $$"""{"channel_id":"{{StrangerChannel}}","last_pin_timestamp":"2026-12-06T10:00:00+00:00"}""", "unknown-private-channel" },
        { "CHANNEL_CREATE", $$"""{"id":"{{StrangerChannel}}","type":1,"recipients":[{{User(Stranger)}}]}""", "foreign-dm" },
        { "CHANNEL_UPDATE", $$"""{"id":"{{StrangerChannel}}","type":3,"name":"{{Secret}}","owner_id":"{{Stranger}}","recipients":[{{User(Ids.Operator)}}]}""", "foreign-dm" },
        { "CHANNEL_DELETE", $$"""{"id":"{{StrangerChannel}}","type":1}""", "unknown-private-channel" },
        { "INTERACTION_CREATE", $$"""{"id":"{{StrangerMessage}}","type":2,"channel_id":"{{StrangerChannel}}","user":{{User(Stranger)}},"data":{"name":"{{Secret}}" } }""", "foreign-dm" },
        { "MESSAGE_POLL_VOTE_ADD", $$"""{"user_id":"{{Stranger}}","channel_id":"{{StrangerChannel}}","message_id":"{{StrangerMessage}}","answer_id":1}""", "foreign-dm" },
        { "ENTITLEMENT_CREATE", $$"""{"id":"{{StrangerMessage}}","user_id":"{{Stranger}}","sku_id":"1","application_id":"2","type":8}""", "foreign-dm" },
    };

    private static void AssertNothingOfTheStrangerIn(string text)
    {
        foreach (var value in new[] { Stranger, StrangerChannel, StrangerMessage, Secret })
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }

    private static GatewayFramePrivacy Privacy() => new(Ids.Configuration()) { BotId = Ids.Bot };

    [Theory]
    [MemberData(nameof(Families))]
    public void DropReason_APrivateDispatchOfAThirdParty_IsDroppedWithItsReason(string type, string data, string reason)
    {
        var frame = GatewayFrame.Parse(Wire.Dispatch(type, 5, data));

        Assert.Equal(reason, Privacy().DropReason(frame));
    }

    [Theory]
    [InlineData("MESSAGE_CREATE", """{"id":"1","channel_id":"2","content":"hi","author":{"id":"300000000000000001","username":"u"}}""")]
    [InlineData("MESSAGE_CREATE", """{"id":"1","channel_id":"2","content":"hi","author":{"id":"400000000000000002","username":"bot"}}""")]
    [InlineData("TYPING_START", """{"channel_id":"2","user_id":"300000000000000001","timestamp":1}""")]
    [InlineData("MESSAGE_REACTION_ADD", """{"user_id":"300000000000000002","channel_id":"2","message_id":"1","emoji":{"id":null,"name":"x"}}""")]
    [InlineData("MESSAGE_REACTION_ADD", """{"user_id":"400000000000000002","channel_id":"2","message_id":"1","message_author_id":"300000000000000001","emoji":{"id":null,"name":"x"}}""")]
    [InlineData("CHANNEL_CREATE", """{"id":"2","type":1,"recipients":[{"id":"300000000000000001","username":"u"}]}""")]
    [InlineData("USER_UPDATE", """{"id":"400000000000000002","username":"bot"}""")]
    [InlineData("READY", """{"session_id":"s","user":{"id":"777777777777777777","username":"u"},"guilds":[]}""")]
    [InlineData("RESUMED", """{}""")]
    public void DropReason_TheBotAndTheConfiguredAccounts_AreKept(string type, string data)
    {
        Assert.Null(Privacy().DropReason(GatewayFrame.Parse(Wire.Dispatch(type, 5, data))));
    }

    [Fact]
    public void DropReason_ADispatchOfAGuildOfTheWhitelist_IsKeptWhoeverItNames()
    {
        // The guild rule is the one of MP-03: the whitelist decides, the accounts of a guild are not a private matter.
        var frame = GatewayFrame.Parse(Wire.Dispatch("TYPING_START", 5, $$"""{"guild_id":"{{Ids.G1}}","channel_id":"{{Ids.CH1}}","user_id":"{{Stranger}}"}"""));

        Assert.Null(Privacy().DropReason(frame));
    }

    [Fact]
    public void DropReason_ADispatchOfAGuildOutsideTheWhitelist_StaysDropped()
    {
        var frame = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_DELETE", 5, $$"""{"id":"1","channel_id":"2","guild_id":"{{Stranger}}"}"""));

        Assert.Equal("foreign-guild", Privacy().DropReason(frame));
    }

    [Fact]
    public void DropReason_ADispatchTooDeepToBeRead_IsDropped()
    {
        var deep = new StringBuilder();
        for (var i = 0; i < 40; i++)
        {
            deep.Append("""{"n":""");
        }

        deep.Append('1');
        deep.Append('}', 40);
        var frame = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_CREATE", 5, deep.ToString()));

        Assert.Equal("foreign-dm", Privacy().DropReason(frame));
    }

    [Fact]
    public void DropReason_AChannelTheConfiguredAccountSpokeIn_IsKnownAfterwards_AndAnotherOneIsNot()
    {
        var privacy = Privacy();
        var delete = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_DELETE", 5, """{"id":"1","channel_id":"2"}"""));
        var pins = GatewayFrame.Parse(Wire.Dispatch("CHANNEL_PINS_UPDATE", 6, """{"channel_id":"3"}"""));
        Assert.Equal("unknown-private-channel", privacy.DropReason(delete));

        // The account of the configuration writes in channel 2: from then on, what names only that channel is the configuration's own.
        var message = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_CREATE", 4, $$"""{"id":"1","channel_id":"2","content":"hi","author":{{User(Ids.Operator)}}}"""));
        Assert.Null(privacy.DropReason(message));

        Assert.Null(privacy.DropReason(delete));
        Assert.Equal("unknown-private-channel", privacy.DropReason(pins));
    }

    [Fact]
    public void DropReason_AChannelOfTheConfiguration_IsKnownFromTheStart()
    {
        // Channels:CH1 is a channel of a guild: a dispatch that names only it (and carries no guild_id) is the probe's own evidence.
        var privacy = Privacy();

        Assert.Null(privacy.DropReason(GatewayFrame.Parse(Wire.Dispatch("CHANNEL_PINS_UPDATE", 5, $$"""{"channel_id":"{{Ids.CH1}}"}"""))));
        Assert.Equal("unknown-private-channel", privacy.DropReason(GatewayFrame.Parse(Wire.Dispatch("CHANNEL_PINS_UPDATE", 6, $$"""{"channel_id":"{{StrangerChannel}}"}"""))));
    }

    [Fact]
    public void DropReason_AMessageOfTheBotAlone_TeachesNoChannel()
    {
        // The bot writes to a channel whose other party the dispatch does not name: that channel is not the configuration's.
        var privacy = Privacy();
        var own = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_CREATE", 4, $$"""{"id":"1","channel_id":"2","content":"hi","author":{{User(Ids.Bot)}}}"""));
        var delete = GatewayFrame.Parse(Wire.Dispatch("MESSAGE_DELETE", 5, """{"id":"1","channel_id":"2"}"""));

        Assert.Null(privacy.DropReason(own));

        Assert.Equal("unknown-private-channel", privacy.DropReason(delete));
    }

    [Fact]
    public void TrustChannel_AChannelTheProbeOpenedItself_KeepsTheDispatchesThatNameOnlyIt()
    {
        var privacy = Privacy();
        privacy.TrustChannel("2");

        Assert.Null(privacy.DropReason(GatewayFrame.Parse(Wire.Dispatch("MESSAGE_DELETE", 5, """{"id":"1","channel_id":"2"}"""))));
        Assert.Null(privacy.DropReason(GatewayFrame.Parse(Wire.Dispatch("CHANNEL_PINS_UPDATE", 6, """{"channel_id":"2"}"""))));
        Assert.Equal("foreign-dm", privacy.DropReason(GatewayFrame.Parse(Wire.Dispatch("TYPING_START", 7, $$"""{"channel_id":"2","user_id":"{{Stranger}}"}"""))));
    }

    [Theory]
    [MemberData(nameof(Families))]
    public async Task NetCordRoute_APrivateDispatchOfAThirdParty_HasNoPayloadInTheJournal_AndIsNeverCompared(string type, string data, string reason)
    {
        var fixture = new GatewayFixture(spacing: TimeSpan.Zero);
        var capture = new HandleCapture("bot", fixture.Runtime);
        var server = new ScriptedWebSocketConnection();
        var connection = new CapturingWebSocketConnectionProvider(new ScriptedWebSocketProvider(() => server), capture, 0).CreateConnection();
        await connection.OpenAsync(GatewayUri, TestContext.Current.CancellationToken);
        server.Push(Wire.Dispatch(type, 5, data));

        var buffer = new byte[8192];
        while (!(await connection.ReceiveAsync(buffer, TestContext.Current.CancellationToken)).EndOfMessage)
        {
        }

        var entry = Assert.Single(fixture.Journal.Of("gateway.frame"));
        Assert.Equal(reason, entry["dropped"]!.GetValue<string>());
        Assert.Null(entry["payload"]);
        Assert.Equal(type, entry["t"]!.GetValue<string>());
        Assert.True(capture.FramesSince(default)[0].Dropped);
        Assert.Null(fixture.Runtime.Failure);
        AssertNothingOfTheStrangerIn(fixture.Journal.Text);
    }

    [Fact(Timeout = 30_000)]
    public async Task NetCordRoute_ADispatchWindow_NeverComparesNorObservesAPrivateDispatchOfAThirdParty()
    {
        var fixture = new GatewayFixture(spacing: TimeSpan.Zero);
        ScriptedGatewayClient? created = null;
        var inner = fixture.ScriptedClient(null);
        fixture.Transports.Client = (spec, capture) => created = (ScriptedGatewayClient)inner(spec, capture);
        var plan = GatewayFixture.Plan(s =>
        {
            var bot = s.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages | GatewayIntents.DirectMessageTyping, shards: 1);
            s.Step("0.connect", "connect").Connect(bot);

            // The trigger of the window: the dispatches come while it is open.
            s.Step("1", "a request, then the dispatches")
                .Rest(HttpMethod.Get, $"/channels/{s.Channel("CH1")}")
                .ExpectDispatches(bot, w => w.Scope(s.Guild("G1")).InOrder(Dispatch.Named("MESSAGE_CREATE")).Never("TYPING_START", "MESSAGE_DELETE"));
        });

        await fixture.RunAsync(plan, _ =>
        {
            var server = created!.Servers[0];
            server.Push(Wire.Dispatch("TYPING_START", 10, $$"""{"channel_id":"{{StrangerChannel}}","user_id":"{{Stranger}}","timestamp":1}"""));
            server.Push(Wire.Dispatch("MESSAGE_DELETE", 11, $$"""{"id":"{{StrangerMessage}}","channel_id":"{{StrangerChannel}}"}"""));
            server.Push(Wire.Dispatch("MESSAGE_CREATE", 12, $$"""{"id":"1","channel_id":"{{Ids.CH1}}","guild_id":"{{Ids.G1}}","content":"hi","author":{{User(Ids.Operator)}} }"""));
            return Replies.Json(200, "{}");
        });

        Assert.False(TestContext.Current.CancellationToken.IsCancellationRequested);
        Assert.True(fixture.Verdicts()["1"] == "match", string.Join(" | ", fixture.Expectations("1").Select(e => e["reason"] + " / " + e["observed_text"])));
        var dropped = fixture.Journal.Of("gateway.frame").Where(f => f["dropped"] is not null).Select(f => f["t"]!.GetValue<string>()).ToArray();
        Assert.Equal(["TYPING_START", "MESSAGE_DELETE"], dropped);
        AssertNothingOfTheStrangerIn(fixture.Journal.Text);
    }

    [Theory]
    [MemberData(nameof(Families))]
    public async Task RawRoute_AnExpectationOfAnyDispatch_SkipsAPrivateDispatchOfAThirdParty_AndNoValueOfItIsQuoted(string type, string data, string reason)
    {
        _ = reason;
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            Assert.Equal(0, index);
            socket.Push(Wire.Hello());
            _ = Task.Run(async () =>
            {
                await socket.WaitForSentAsync(1, CancellationToken.None);
                socket.Push(Wire.Ready("session-9", 1));
                socket.Push(Wire.Dispatch(type, 2, data));
                socket.Push(Wire.Dispatch("MESSAGE_CREATE", 3, $$"""{"id":"1","channel_id":"{{Ids.CH1}}","guild_id":"{{Ids.G1}}","content":"hi","author":{{User(Ids.Operator)}} }"""));
            });
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "any dispatch").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Expect(Frame.Op(0)).Capture("d.channel_id", out _));
        });

        await fixture.RunAsync(plan);

        var entry = fixture.Expectations("1").Last();
        Assert.Equal("match", entry["verdict"]!.GetValue<string>());
        Assert.Equal($"op 0 MESSAGE_CREATE (skipped: {type})", entry["observed_text"]!.GetValue<string>());
        Assert.Equal([type], entry["skipped"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal(Ids.CH1, fixture.Journal.Of("resource").Single()["id"]!.GetValue<string>());
        AssertNothingOfTheStrangerIn(fixture.Journal.Text);
    }

    [Theory]
    [MemberData(nameof(Families))]
    public void RawRoute_ADroppedFrameOfAnyFamily_IsNeverCompared_WhateverReachesTheEvaluator(string type, string data, string reason)
    {
        _ = reason;
        var frame = GatewayFrame.Parse(Wire.Dispatch(type, 2, data));
        var received = new RawEvent.Frame(frame, 12, Dropped: Privacy().DropReason(frame) is not null);

        var result = FrameEvaluator.Evaluate(Frame.Dispatch(type).Where("channel_id", Json.Is(StrangerChannel)), received, _ => null);

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        AssertNothingOfTheStrangerIn(result.Reason + result.ObservedText);
    }
}
