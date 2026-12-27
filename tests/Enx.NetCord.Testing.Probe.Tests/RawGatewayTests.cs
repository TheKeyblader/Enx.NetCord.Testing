using System.Text.Json.Nodes;
using Enx.NetCord.Testing.Probe.Execution;
using Enx.NetCord.Testing.Probe.Gateways;
using Enx.NetCord.Testing.Probe.Model;
using Enx.NetCord.Testing.Probe.Rest;

namespace Enx.NetCord.Testing.Probe.Tests;

/// <summary>The raw route (ADR 0015 section 3): the exchanges of the protocol points, their heartbeat, their guards.</summary>
public sealed class RawGatewayTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A server that says HELLO, waits for the client's first frame, then does what <paramref name="afterFirstFrame"/> says.</summary>
    private static Action<int, ScriptedRawSocket> Server(Action<ScriptedRawSocket>? afterFirstFrame = null, int interval = 41250) =>
        (index, socket) =>
        {
            socket.Push(Wire.Hello(interval));
            if (afterFirstFrame is not null)
            {
                socket.WhenSent(1, () => afterFirstFrame(socket));
            }
        };

    private static JsonObject Sent(ScriptedRawSocket socket, int index) => JsonNode.Parse(socket.Sent[index])!.AsObject();

    [Fact]
    public async Task Exchange_AnIdentifyWithoutIntents_ClosedWith4013_IsAMatch()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket => socket.PushClose(4013, "Invalid intent(s)"));
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("2", "IDENTIFY without intents")
                .Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify(intents: null)).ExpectClose(4013));
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.True(outcome.Completed);
        Assert.Equal("match", fixture.Verdicts()["2"]);
        var socket = Assert.Single(fixture.Transports.Sockets);
        Assert.Equal("wss://gateway.discord.gg/?v=10&encoding=json", socket.Opened!.ToString());
        var identify = Sent(socket, 0);
        Assert.Equal(2, identify["op"]!.GetValue<int>());
        Assert.Null(identify["d"]!["intents"]);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.DoesNotContain(FakeTokens.Bot(), fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Contains(FakeTokens.Bot(), socket.Sent[0], StringComparison.Ordinal);
        Assert.Equal(1, fixture.Journal.Of("run.end").Single()["identify"]!.GetValue<int>());
    }

    [Fact]
    public async Task Exchange_ARecognisedAlternative_IsAMismatchThatNamesIt()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket => socket.PushClose(4010));
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1.a", "IDENTIFY with three faults")
                .Raw(a, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Identify(TokenKind.Invalid, 1L << 30, (5, 2)))
                        .Expect(Frame.Close(4004).Or("shard checked first", Frame.Close(4010)))
                );
        });

        await fixture.RunAsync(plan);

        Assert.Equal("mismatch", fixture.Verdicts()["1.a"]);
        var entry = Assert.Single(fixture.Expectations("1.a"), x => x["verdict"]!.GetValue<string>() == "mismatch");
        Assert.Equal("shard checked first", entry["alternative"]!.GetValue<string>());
        Assert.Equal("close 4010", entry["observed_text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Exchange_TheInvalidToken_IsAConstantOfTheToolMaskedInTheJournal()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket => socket.PushClose(4004));
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1.a", "wrong token").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify(TokenKind.Invalid)).ExpectClose(4004));
        });

        await fixture.RunAsync(plan);

        var token = Sent(fixture.Transports.Sockets[0], 0)["d"]!["token"]!.GetValue<string>();
        Assert.Equal(GatewayConstants.InvalidToken, token);
        Assert.NotEqual(FakeTokens.Bot(), token);
        Assert.DoesNotContain(GatewayConstants.InvalidToken, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Contains("<redacted:invalid-token#1>", fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Equal("match", fixture.Verdicts()["1.a"]);
    }

    [Fact]
    public async Task Exchange_AResumeOnAnotherConnection_CarriesTheCapturedSessionAndTheLastSequencePlusTheOffset()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () =>
            {
                if (index == 0)
                {
                    socket.Push(Wire.Ready("session-xyz", 7));
                }
                else
                {
                    socket.PushClose(4007);
                }
            });
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var m = s.RawGateway("M");
            var n = s.RawGateway("N");
            Ref session = null!;
            s.Step("7.a", "IDENTIFY, then cut the socket")
                .Raw(m, e =>
                    e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session).Abort()
                );
            s.Step("7.b", "RESUME with seq + 1000")
                .Raw(n, e => e.Open().ExpectOp(10).Send(Frames.Resume(TokenKind.Bot, session, SeqSpec.LastOf(m, 1000))).ExpectClose(4007));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("match", fixture.Verdicts()["7.a"]);
        Assert.Equal("match", fixture.Verdicts()["7.b"]);
        var resume = Sent(fixture.Transports.Sockets[1], 0);
        Assert.Equal(6, resume["op"]!.GetValue<int>());
        Assert.Equal("session-xyz", resume["d"]!["session_id"]!.GetValue<string>());
        Assert.Equal(1007, resume["d"]!["seq"]!.GetValue<long>());
        Assert.True(fixture.Transports.Sockets[0].Aborted);
        Assert.Equal(2, fixture.Runtime.IdentifyCount + 1);
    }

    [Fact]
    public async Task Exchange_TheGuildCreateThatFollowReady_AreSkippedBeforeAClosing_NotComparedWithIt()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () =>
            {
                socket.Push(Wire.Ready("session-5", 1, Ids.G1));
                socket.Push(Wire.GuildCreate(Ids.G1, 2));
                socket.Push(Wire.GuildCreate(Ids.G1, 3));
            });
            socket.WhenSent(2, () => socket.PushClose(4005));
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var g = s.RawGateway("G");
            s.Step("5.a", "IDENTIFY twice")
                .Raw(g, e =>
                    e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Send(Frames.Identify()).Expect(Frame.Close(4005))
                );
        });

        await fixture.RunAsync(plan);

        Assert.Equal("match", fixture.Verdicts()["5.a"]);
        var close = fixture.Expectations("5.a").Last();
        Assert.Contains("skipped: GUILD_CREATE ×2", close["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(["GUILD_CREATE", "GUILD_CREATE"], close["skipped"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal(
            3,
            fixture.Journal.Of("gateway.frame").Count(f => f["dir"]!.GetValue<string>() == "in" && f["op"]!.GetValue<int>() == 0)
        );
    }

    [Fact]
    public async Task Exchange_QuietAfterAnIdentify_IgnoresTheGuildCreate_ButNotAnotherFrame()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () =>
            {
                socket.Push(Wire.Ready("session-4", 1, Ids.G1));
                socket.Push(Wire.GuildCreate(Ids.G1, 2));
                if (index == 1)
                {
                    socket.Push("""{"op":9,"d":false}""");
                }
            });
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var quiet = s.RawGateway("E");
            var noisy = s.RawGateway("F");
            s.Step("4.a", "identify").Raw(quiet, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY"));
            s.Step("4.b", "identify").Raw(noisy, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY"));
            s.Step("4.c", "quiet").Raw(quiet, e => e.Expect(Frame.Quiet(TimeSpan.FromSeconds(3))));
            s.Step("4.d", "quiet").Raw(noisy, e => e.Expect(Frame.Quiet(TimeSpan.FromSeconds(3))));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("match", fixture.Verdicts()["4.c"]);
        Assert.Equal("mismatch", fixture.Verdicts()["4.d"]);
        Assert.Contains("op 9", fixture.Expectations("4.d").Last()["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_TheReplayBeforeResumed_IsSkipped_ButAReadyInsteadOfResumedIsAMismatch()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.WhenSent(1, () =>
            {
                socket.Push(Wire.Dispatch("MESSAGE_CREATE", 2, "{}"));
                socket.Push(index == 0 ? """{"op":0,"s":3,"t":"RESUMED","d":{}}""" : Wire.Ready("new-session", 1));
            });
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var j = s.RawGateway("J");
            var h = s.RawGateway("H");
            s.Step("8.b", "resume")
                .Raw(j, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Resume(TokenKind.Bot, s.Unknown, SeqSpec.Literal(1)))
                        .Expect(Frame.Dispatch("RESUMED").Where("s", Json.Present))
                );
            s.Step("5.b", "resume")
                .Raw(h, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Resume(TokenKind.Bot, s.Unknown, SeqSpec.Literal(1)))
                        .Expect(Frame.Dispatch("RESUMED"))
                );
        });

        await fixture.RunAsync(plan);

        Assert.Equal("match", fixture.Verdicts()["8.b"]);
        Assert.Contains(
            "skipped: MESSAGE_CREATE",
            fixture.Expectations("8.b").Last()["observed_text"]!.GetValue<string>(),
            StringComparison.Ordinal
        );
        Assert.Equal("mismatch", fixture.Verdicts()["5.b"]);
    }

    [Fact]
    public async Task Run_AGuildCreateOutsideTheWhitelistOnARawConnection_StopsTheRun()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.Push(Wire.GuildCreate("999999999999999999", 2));
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "open").Raw(a, e => e.Open().ExpectOp(10));
            s.Step("2", "wait").Wait(TimeSpan.FromSeconds(1), "let it arrive");
            s.Step("3", "never run").Wait(TimeSpan.FromSeconds(1), "after the stop");
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.False(outcome.Completed);
        Assert.Contains("GUILD_CREATE", outcome.AbortReason, StringComparison.Ordinal);
        Assert.DoesNotContain("3", fixture.Verdicts().Keys);
        Assert.DoesNotContain("999999999999999999", fixture.Journal.Text, StringComparison.Ordinal);
    }

    private const string ForeignGuild = "999999999999999999";
    private const string ForeignAccount = "777777777777777777";
    private const string ForeignChannel = "555555555555555555";
    private const string Secret = "zzz-secret-of-a-third-party";

    private static string ChannelMessage(string guild, string channel, string author) =>
        new JsonObject
        {
            ["id"] = "400000000000000001",
            ["channel_id"] = channel,
            ["guild_id"] = guild,
            ["content"] = "hi",
            ["author"] = new JsonObject { ["id"] = author, ["username"] = "u" },
        }.ToJsonString();

    private static string DirectMessage(string channel, string author) =>
        new JsonObject
        {
            ["id"] = "400000000000000002",
            ["channel_id"] = channel,
            ["content"] = Secret,
            ["author"] = new JsonObject { ["id"] = author, ["username"] = "u" },
        }.ToJsonString();

    [Fact]
    public async Task Exchange_AnExpectationOfAnyDispatch_SkipsADispatchOfAGuildOutsideTheWhitelist_AndComparesTheNext()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket =>
        {
            socket.Push(Wire.Ready("session-9", 1));
            socket.Push(Wire.Dispatch("GUILD_UPDATE", 2, $$"""{"id":"{{ForeignGuild}}","name":"{{Secret}}"}"""));
            socket.Push(Wire.Dispatch("MESSAGE_CREATE", 3, ChannelMessage(Ids.G1, "222222222222222222", Ids.Operator)));
        });
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "any dispatch")
                .Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Expect(Frame.Op(0)));
        });

        await fixture.RunAsync(plan);

        var entry = fixture.Expectations("1").Last();
        Assert.Equal("match", entry["verdict"]!.GetValue<string>());
        Assert.Equal("op 0 MESSAGE_CREATE (skipped: GUILD_UPDATE)", entry["observed_text"]!.GetValue<string>());
        Assert.Equal(["GUILD_UPDATE"], entry["skipped"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.DoesNotContain(Secret, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(ForeignGuild, fixture.Journal.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_ANamedDispatchOfAGuildOutsideTheWhitelist_IsNotComparedAndNoValueOfItReachesAReason()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket =>
        {
            socket.Push(Wire.Ready("session-9", 1));
            socket.Push(Wire.Dispatch("GUILD_UPDATE", 2, $$"""{"id":"{{ForeignGuild}}","name":"{{Secret}}"}"""));
            socket.Push("""{"op":9,"d":false}""");
        });
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "a named dispatch")
                .Raw(a, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Identify())
                        .ExpectDispatch("READY")
                        .Expect(Frame.Dispatch("GUILD_UPDATE").Where("name", Json.Is("expected")))
                );
        });

        await fixture.RunAsync(plan);

        // The dispatch of the third party is skipped; the next frame, op 9, is what the expectation meets.
        var entry = fixture.Expectations("1").Last();
        Assert.Equal("mismatch", entry["verdict"]!.GetValue<string>());
        Assert.Contains("op 9", entry["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("GUILD_UPDATE", entry["skipped"]!.AsArray().Select(n => n!.GetValue<string>()), StringComparer.Ordinal);
        Assert.DoesNotContain(Secret, fixture.Journal.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Exchange_ACaptureAfterAnyDispatch_NeverReadsAPrivateMessageOfAThirdParty()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket =>
        {
            socket.Push(Wire.Ready("session-9", 1));
            socket.Push(Wire.Dispatch("MESSAGE_CREATE", 2, DirectMessage(ForeignChannel, ForeignAccount)));
            socket.Push(Wire.Dispatch("MESSAGE_CREATE", 3, ChannelMessage(Ids.G1, "222222222222222222", Ids.Operator)));
        });
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "capture a channel")
                .Raw(a, e =>
                    e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Expect(Frame.Op(0)).Capture("d.channel_id", out _)
                );
        });

        await fixture.RunAsync(plan);

        var resource = fixture.Journal.Of("resource").Single();
        Assert.Equal("222222222222222222", resource["id"]!.GetValue<string>());
        Assert.DoesNotContain(ForeignChannel, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(ForeignAccount, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, fixture.Journal.Text, StringComparison.Ordinal);
        Assert.Equal("match", fixture.Verdicts()["1"]);
    }

    [Fact]
    public async Task Exchange_AGuildCreateOutsideTheWhitelist_IsNotComparableAnyMore_AndTheRunStillStops()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket =>
        {
            socket.Push(Wire.Ready("session-9", 1));
            socket.Push(Wire.GuildCreate(ForeignGuild, 2));
            socket.Push(Wire.GuildCreate(Ids.G1, 3));
        });
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "a GUILD_CREATE")
                .Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Expect(Frame.Dispatch("GUILD_CREATE")));
            s.Step("2", "never run").Wait(TimeSpan.FromSeconds(1), "after the stop");
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.False(outcome.Completed);
        Assert.DoesNotContain("2", fixture.Verdicts().Keys);
        var entry = fixture.Expectations("1").Last();

        // The GUILD_CREATE of the whitelist is the one that was compared, the other one only listed.
        Assert.Equal("match", entry["verdict"]!.GetValue<string>());
        Assert.Equal("op 0 GUILD_CREATE (skipped: GUILD_CREATE)", entry["observed_text"]!.GetValue<string>());
        var compared = Assert.Single(entry["evidence"]!.AsArray())!.GetValue<long>();
        var comparedFrame = fixture.Journal.Of("gateway.frame").Single(f => f["seq"]!.GetValue<long>() == compared);
        Assert.Equal(Ids.G1, comparedFrame["payload"]!["d"]!["id"]!.GetValue<string>());
        Assert.DoesNotContain(ForeignGuild, fixture.Journal.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluate_ADroppedFrame_IsNeverCompared_WhateverReachesTheEvaluator()
    {
        // The second guard: an exchange skips a dropped frame before the evaluator, and the evaluator refuses to read one all the same.
        var frame = GatewayFrame.Parse(Wire.Dispatch("GUILD_UPDATE", 2, $$"""{"id":"{{ForeignGuild}}","name":"{{Secret}}"}"""));
        var received = new RawEvent.Frame(frame, 12, Dropped: true);

        var result = FrameEvaluator.Evaluate(Frame.Dispatch("GUILD_UPDATE").Where("name", Json.Is("expected")), received, _ => null);

        Assert.Equal(Verdict.Mismatch, result.Verdict);
        Assert.DoesNotContain(Secret, result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(ForeignGuild, result.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, result.ObservedText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Identify_RefusedByTheBudget_IsCountedAsRefusedAndNotAsSent()
    {
        var fixture = new GatewayFixture(plannedIdentify: 1, slack: 0);
        fixture.Transports.OnSocket = Server();
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "two identify").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).Send(Frames.Identify()));
        });

        var outcome = await fixture.RunAsync(plan);

        Assert.False(outcome.Completed);
        Assert.Equal(1, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
        Assert.Single(fixture.Transports.Sockets[0].Sent);
        var end = fixture.Journal.Of("run.end").Single();
        Assert.Equal(1, end["identify"]!.GetValue<int>());
        Assert.Equal(1, end["identify_refused"]!.GetValue<int>());
    }

    [Fact]
    public async Task Identify_OnARawConnectionOfARunThatAlreadyFailed_IsRefusedAndNotSent()
    {
        var fixture = new GatewayFixture();
        var socket = new ScriptedRawSocket();
        var connection = new RawGatewayConnection(new RawGatewayHandle("A", RawHeartbeat.Manual), fixture.Runtime, socket);
        await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), Ct);
        fixture.Runtime.Fail("the budget was spent elsewhere");

        await Assert.ThrowsAsync<ProbeAbortException>(async () => await connection.SendAsync("""{"op":2,"d":{}}""", Ct));
        await connection.DisposeAsync();

        Assert.Empty(socket.Sent);
        Assert.Equal(0, fixture.Runtime.IdentifyCount);
        Assert.Equal(1, fixture.Runtime.IdentifyRefused);
    }

    [Fact]
    public async Task Exchange_AConnectionTheServerClosedBetweenTwoExchanges_IsInconclusiveWithItsCloseCodeAndSeq()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket => socket.PushClose(4003));
        var plan = GatewayFixture.Plan(s =>
        {
            var k = s.RawGateway("K");
            s.Step("6.a", "heartbeat").Raw(k, e => e.Open().ExpectOp(10).Send(Frames.Heartbeat(null)));
            s.Step("6.w", "the server closes meanwhile").Wait(TimeSpan.FromSeconds(1), "let the closing arrive");
            s.Step("6.b", "presence").Raw(k, e => e.Send(Frames.Op(3, "{}")).ExpectClose(4003));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("inconclusive", fixture.Verdicts()["6.b"]);
        var entry = Assert.Single(fixture.Expectations("6.b"));
        var reason = entry["reason"]!.GetValue<string>();
        Assert.Contains("4003", reason, StringComparison.Ordinal);
        Assert.Contains("seq", reason, StringComparison.Ordinal);
        Assert.Single(fixture.Transports.Sockets[0].Sent);
    }

    [Fact]
    public async Task Exchange_QuietWhenNothingArrives_IsAMatch_AndAFrameIsAMismatch()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (index, socket) =>
        {
            socket.Push(Wire.Hello());
            if (index == 1)
            {
                socket.Push("""{"op":9,"d":false}""");
            }
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var quiet = s.RawGateway("E");
            var noisy = s.RawGateway("F");
            s.Step("4.a", "quiet").Raw(quiet, e => e.Open().ExpectOp(10).Expect(Frame.Quiet(TimeSpan.FromSeconds(3))));
            s.Step("4.b", "noisy").Raw(noisy, e => e.Open().ExpectOp(10).Expect(Frame.Quiet(TimeSpan.FromSeconds(3))));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("match", fixture.Verdicts()["4.a"]);
        Assert.Equal("mismatch", fixture.Verdicts()["4.b"]);
        Assert.Contains("op 9", fixture.Expectations("4.b").Last()["observed_text"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    private static async Task<(GatewayFixture Fixture, RawGatewayConnection Connection, ScriptedRawSocket Server)> OpenedAsync(
        int interval,
        RawHeartbeat heartbeat = RawHeartbeat.AutomaticBetweenExchanges
    )
    {
        var fixture = new GatewayFixture();
        var handle = new RawGatewayHandle("E", heartbeat);
        var socket = new ScriptedRawSocket();
        var connection = new RawGatewayConnection(handle, fixture.Runtime, socket);
        await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), Ct);
        socket.Push(Wire.Hello(interval));
        Assert.IsType<RawEvent.Frame>(await connection.ReceivedAsync());
        return (fixture, connection, socket);
    }

    [Fact]
    public async Task Heartbeat_BetweenTwoExchanges_IsAutomaticJournaledAutoAndInvisibleToTheNextExchange()
    {
        var (fixture, connection, socket) = await OpenedAsync(10_000);
        await using var _ = connection;

        // The exchange is over: the clock goes to 90 % of the interval and the tool beats for the connection.
        fixture.Time.Advance(TimeSpan.FromMilliseconds(9_000));
        await socket.WaitForSentAsync(1, Ct);
        socket.Push(Wire.HeartbeatAck());
        await TestWait.UntilAsync(() =>
            fixture.Journal.Of("gateway.frame").Count(f => f["dir"]!.GetValue<string>() == "in" && f["auto"] is not null) == 1
        );

        var beat = Sent(socket, 0);
        Assert.Equal(1, beat["op"]!.GetValue<int>());
        var autos = fixture.Journal.Of("gateway.frame").Where(f => f["auto"] is not null).ToList();
        Assert.Equal(["out", "in"], autos.Select(f => f["dir"]!.GetValue<string>()).ToArray());
        Assert.Equal([1, 11], autos.Select(f => f["op"]!.GetValue<int>()).ToArray());

        // The next exchange reads nothing: the acknowledgement was not kept for it.
        connection.BeginExchange();
        var next = fixture.Time.CompleteRealAsync(connection.NextAsync(TimeSpan.FromSeconds(1), Ct));
        Assert.Null(await next);
    }

    [Fact]
    public async Task Heartbeat_DuringAnExchange_TheToolDoesNotBeat()
    {
        var (fixture, connection, socket) = await OpenedAsync(10_000);
        await using var _ = connection;
        connection.BeginExchange();

        fixture.Time.Advance(TimeSpan.FromMilliseconds(9_000));

        // The loop armed its next interval: it went through this one, and did not beat.
        await fixture.Time.ArmedAsync(TimeSpan.FromMilliseconds(9_000), count: 2);
        Assert.Empty(socket.Sent);
    }

    [Fact]
    public async Task Heartbeat_ManualConnection_NeverBeatsByItself()
    {
        var (fixture, connection, socket) = await OpenedAsync(10_000, RawHeartbeat.Manual);
        await using var _ = connection;

        fixture.Time.Advance(TimeSpan.FromMilliseconds(30_000));

        // No loop at all: HELLO was read, and a loop arms its interval before HELLO can be read.
        Assert.Equal(0, fixture.Time.Armed(TimeSpan.FromMilliseconds(9_000)));
        Assert.Empty(socket.Sent);
    }

    /// <summary>
    /// The interval counts from HELLO: the loop is waiting on it before HELLO can be read, so an advance of the clock made after HELLO is never
    /// missed. A loop started on another thread arms it from whenever that thread runs, and the beat of the test above then never comes
    /// (MP-TEST-03: the test host hung).
    /// </summary>
    [Fact]
    public async Task Heartbeat_TheFirstInterval_IsArmedByTheReaderBeforeHelloCanBeRead()
    {
        var fixture = new GatewayFixture();
        var socket = new ScriptedRawSocket();
        var armed = new TaskCompletionSource<(int Thread, int ReadThread, int ReceiveCalls)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        fixture.Time.OnArm = due =>
        {
            if (due == TimeSpan.FromMilliseconds(9_000))
            {
                armed.TrySetResult((Environment.CurrentManagedThreadId, socket.ReadThread, socket.ReceiveCalls));
            }
        };
        await using var connection = new RawGatewayConnection(
            new RawGatewayHandle("E", RawHeartbeat.AutomaticBetweenExchanges),
            fixture.Runtime,
            socket
        );
        socket.Push(Wire.Hello(10_000)); // there before the first read, which then ends on the thread that asked for it

        await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), Ct);
        var at = await armed.Task.WaitAsync(TestWait.Guard, Ct);

        Assert.Equal(at.ReadThread, at.Thread);
        Assert.Equal(1, at.ReceiveCalls);
    }

    /// <summary>A window is about when an event arrived, not about when the exchange came to read it (MP-TEST-06).</summary>
    [Fact]
    public async Task NextAsync_AnEventReceivedInTheWindow_IsReadEvenWhenTheWindowHasClosed_AndALaterOneStays()
    {
        var (fixture, connection, socket) = await OpenedAsync(41_250, RawHeartbeat.Manual);
        await using var _ = connection;
        var since = fixture.Time.GetTimestamp();
        var window = TimeSpan.FromSeconds(2);
        socket.Push(Wire.Ready("in-the-window", 1));
        await TestWait.UntilAsync(() => fixture.Journal.Of("gateway.frame").Count == 2);

        // The window closes while the exchange is elsewhere, then another event arrives.
        fixture.Time.Advance(TimeSpan.FromSeconds(3));
        socket.Push("""{"op":9,"d":false}""");
        await TestWait.UntilAsync(() => fixture.Journal.Of("gateway.frame").Count == 3);

        var first = Assert.IsType<RawEvent.Frame>(await connection.NextAsync(since, window, Ct).WaitAsync(TestWait.Guard, Ct));
        Assert.Equal("READY", first.Value.Type);
        Assert.Null(await connection.NextAsync(since, window, Ct).WaitAsync(TestWait.Guard, Ct));
        var later = Assert.IsType<RawEvent.Frame>(await connection.ReceivedAsync());
        Assert.Equal(9, later.Value.Op);
    }

    /// <summary>The reader stamps a message before it queues it: a window that ends in between still holds it.</summary>
    [Fact]
    public async Task NextAsync_AnEventTheReaderStillHandlesWhenTheWindowHasClosed_IsNotMissed()
    {
        var fixture = new GatewayFixture();
        var socket = new ScriptedRawSocket();
        await using var connection = new RawGatewayConnection(
            new RawGatewayHandle("E", RawHeartbeat.AutomaticBetweenExchanges),
            fixture.Runtime,
            socket
        );
        await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), Ct);
        var since = fixture.Time.GetTimestamp();
        var asked = new TaskCompletionSource<Task<RawEvent?>>(TaskCreationOptions.RunContinuationsAsynchronously);

        // The heartbeat timer of HELLO is armed by the reader between the stamp of HELLO and its queuing: the window ends and is read there.
        fixture.Time.OnArm = due =>
        {
            if (due == TimeSpan.FromMilliseconds(9_000) && !asked.Task.IsCompleted)
            {
                fixture.Time.Advance(TimeSpan.FromSeconds(3));
                asked.SetResult(connection.NextAsync(since, TimeSpan.FromSeconds(2), Ct));
            }
        };
        socket.Push(Wire.Hello(10_000));

        var next = await asked.Task.WaitAsync(TestWait.Guard, Ct);

        var hello = Assert.IsType<RawEvent.Frame>(await next.WaitAsync(TestWait.Guard, Ct));
        Assert.Equal(10, hello.Value.Op);
    }

    [Fact]
    public async Task NextAsync_ACancelledExchange_ThrowsEvenWithAnEventQueued()
    {
        var (fixture, connection, socket) = await OpenedAsync(41_250, RawHeartbeat.Manual);
        await using var _ = connection;
        socket.Push(Wire.Ready("queued", 1));
        socket.Push("""{"op":9,"d":false}""");
        await TestWait.UntilAsync(() => fixture.Journal.Of("gateway.frame").Count == 3); // the reader is past READY: it is queued

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            connection.NextAsync(TimeSpan.FromSeconds(1), new CancellationToken(canceled: true))
        );
    }

    /// <summary>90 % of this interval is under a millisecond: truncated to zero, the loop beats without end on the reader thread.</summary>
    [Fact]
    public async Task Heartbeat_AnIntervalUnderAMillisecond_IsWaitedOnATimer_NotSpunOn()
    {
        var fixture = new GatewayFixture();
        var socket = new ScriptedRawSocket();
        socket.WhenSent(50, () => throw new NotSupportedException("the heartbeat spins")); // ends the loop if it ever starts
        await using var connection = new RawGatewayConnection(
            new RawGatewayHandle("E", RawHeartbeat.AutomaticBetweenExchanges),
            fixture.Runtime,
            socket
        );
        await connection.OpenAsync(new Uri("wss://gateway.discord.gg/?v=10&encoding=json"), Ct);

        socket.Push("""{"op":10,"d":{"heartbeat_interval":0.5}}""");
        Assert.IsType<RawEvent.Frame>(await connection.ReceivedAsync());

        Assert.Empty(socket.Sent);
        Assert.Equal(1, fixture.Time.Armed(TimeSpan.FromMilliseconds(1)));
    }

    [Fact]
    public async Task Heartbeat_AServerRequestBetweenTwoExchanges_IsAnsweredWithTheLastSequenceAndNotKept()
    {
        var (fixture, connection, socket) = await OpenedAsync(41_250);
        await using var _ = connection;
        socket.Push(Wire.Ready("s", 4));
        Assert.IsType<RawEvent.Frame>(await connection.ReceivedAsync());

        socket.Push("""{"op":1,"d":4}""");
        await socket.WaitForSentAsync(1, Ct);

        var answer = Sent(socket, 0);
        Assert.Equal(1, answer["op"]!.GetValue<int>());
        Assert.Equal(4, answer["d"]!.GetValue<long>());
        Assert.Contains(fixture.Journal.Of("gateway.frame"), f => f["auto"] is not null && f["dir"]!.GetValue<string>() == "out");
    }

    [Fact(Timeout = 30_000)]
    public async Task Identify_TwoOfThem_AreSpacedByFiveAndAHalfSecondsAndTheWaitIsJournaled()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server(socket => socket.PushClose(4013));
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            var b = s.RawGateway("B");
            s.Step("1", "first").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify(intents: null)).ExpectClose(4013));
            s.Step("2", "second").Raw(b, e => e.Open().ExpectOp(10).Send(Frames.Identify(intents: null)).ExpectClose(4013));
        });

        // The clock moves once, when the wait for the slot is armed: nothing else in this plan needs it, and the stamps of the journal are then
        // exact (a free-running clock moved between the claim of an IDENTIFY and its stamp, MP-TEST-07).
        var run = fixture.Runner().RunAsync(plan, GatewayFixture.Settings(), TestContext.Current.CancellationToken);
        await fixture.Time.ArmedAsync(TimeSpan.FromSeconds(5.5));
        fixture.Time.Advance(TimeSpan.FromSeconds(5.5));
        await run.WaitAsync(TestWait.Guard, Ct);

        var wait = Assert.Single(fixture.Journal.Of("gateway.wait"), w => w["cause"]!.GetValue<string>() == "identify-spacing");
        Assert.Equal(5500, wait["wait_ms"]!.GetValue<long>());
        var identifies = fixture
            .Journal.Of("gateway.frame")
            .Where(f => f["op"]!.GetValue<int>() == 2)
            .Select(f => DateTimeOffset.Parse(f["at"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        Assert.Equal(2, identifies.Count);
        Assert.Equal(TimeSpan.FromSeconds(5.5), identifies[1] - identifies[0]);
        Assert.Equal(2, fixture.Runtime.IdentifyCount);
    }

    [Fact]
    public async Task Exchange_AConnectionThatCannotBeOpened_IsInconclusiveAndTheRestOfTheExchangeIsSkipped()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) => socket.FailToOpen = new System.Net.WebSockets.WebSocketException("refused");
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "open").Raw(a, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectClose(4004));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("inconclusive", fixture.Verdicts()["1"]);
        Assert.Empty(fixture.Transports.Sockets[0].Sent);
        Assert.Equal(0, fixture.Runtime.IdentifyCount);
    }

    [Fact]
    public async Task Exchange_Collect_RecordsTheFramesAndTheClosingWithoutExpectingAnything()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = (_, socket) =>
        {
            socket.Push(Wire.Hello());
            socket.Push(Wire.Dispatch("READY", 1, "{}"));
        };
        var plan = GatewayFixture.Plan(s =>
        {
            var u = s.RawGateway("U");
            s.Step("13", "v9").Raw(u, e => e.Open("?v=9&encoding=json").Collect("frames after opening version 9", TimeSpan.FromSeconds(2)));
        });

        await fixture.RunAsync(plan);

        Assert.Equal("observed", fixture.Verdicts()["13"]);
        var observation = Assert.Single(fixture.Journal.Of("observation"));
        Assert.Equal(["op 10", "op 0 READY"], observation["value"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal("wss://gateway.discord.gg/?v=9&encoding=json", fixture.Transports.Sockets[0].Opened!.ToString());
    }

    [Fact]
    public async Task Run_AConnectionLeftOpen_IsClosedByTheToolAtTheEnd()
    {
        var fixture = new GatewayFixture();
        fixture.Transports.OnSocket = Server();
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "open").Raw(a, e => e.Open().ExpectOp(10));
        });

        await fixture.RunAsync(plan);

        var socket = Assert.Single(fixture.Transports.Sockets);
        Assert.Equal([1000], socket.ClosedByClient);
        Assert.True(socket.Disposed);
        Assert.Contains("client", fixture.Journal.Of("gateway.close").Select(c => c["by"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Open_TheHostOfARawConnection_IsCheckedLikeThatOfTheNetCordRoute()
    {
        var fixture = new GatewayFixture();
        var plan = GatewayFixture.Plan(s =>
        {
            var a = s.RawGateway("A");
            s.Step("1", "open").Raw(a, e => e.Open());
        });
        var connection = new RawGatewayConnection(plan.RawGateways[0], fixture.Runtime, new ScriptedRawSocket());

        await Assert.ThrowsAsync<ProbeGuardException>(async () => await connection.OpenAsync(new Uri("wss://evil.example/?v=10"), Ct));
        await Assert.ThrowsAsync<ProbeGuardException>(async () => await connection.OpenAsync(new Uri("ws://gateway.discord.gg/?v=10"), Ct));

        Assert.NotNull(fixture.Runtime.Failure);
    }
}
