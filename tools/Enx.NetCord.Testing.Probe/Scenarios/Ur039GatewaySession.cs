using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-039: the protocol of a Gateway session, on raw connections (ADR 0015 section 3): the order of the refusals of an
/// <c>IDENTIFY</c>, the sessions that <c>RESUME</c> resumes, the frames that make no sense. The expectation of a step is the
/// hypothesis of the point (ADR 0009 sections 2 and 3), which the fake follows; what the point says Discord might do instead is a named
/// alternative. A connection that must stay open while another one acts (step 4) keeps its heartbeat between the exchanges.
/// </summary>
internal sealed class Ur039GatewaySession : IProbeScenario
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public string Id => "UR-039";

    /// <inheritdoc />
    public string Title => "Gateway session protocol: order of the refusals, RESUME, malformed frames";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("identify", 15, "1000 IDENTIFY per 24 h per bot: past it Discord closes the sessions and resets the bot token")
        );
        scenario.Deviation(
            "every connection of the point is a raw connection of its own (A, A2, A3, B, C…), opened by its exchange and closed by the tool at the end of the run if it is still open; the connections of the point named A and B are E and F in step 4"
        );
        scenario.Deviation(
            "1: three IDENTIFY, one per fault removed (1.a all three faults, 1.b the token fixed, 1.c the shard fixed); the point's final IDENTIFY without a fault is the one of step 2 with intents, or of 3.a"
        );
        scenario.Deviation("3, 7 and 8: \"cut the socket\" is an abort without a closing handshake, so that the session stays resumable");
        scenario.Deviation("every valid IDENTIFY asks for the intent GUILDS (1) only");
        scenario.Deviation(
            "the bot is dedicated to the probe and a raw IDENTIFY gets a READY with the guilds of the whitelist: the payload of a guild outside the whitelist is dropped from the journal"
        );

        // Step 1: the order of the refusals of an IDENTIFY.
        var a = scenario.RawGateway("A");
        scenario
            .Step("1.a", "IDENTIFY with a wrong token, shard [5, 2] and intents 1 << 30")
            .Raw(a, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Invalid, 1L << 30, (5, 2)))
                    .Expect(Frame.Close(4004).Or("shard checked first", Frame.Close(4010)).Or("intents checked first", Frame.Close(4013)))
            );

        var a2 = scenario.RawGateway("A2");
        scenario
            .Step("1.b", "IDENTIFY with the right token, shard [5, 2] and intents 1 << 30")
            .Raw(a2, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, 1L << 30, (5, 2)))
                    .Expect(Frame.Close(4010).Or("intents checked first", Frame.Close(4013)))
            );

        var a3 = scenario.RawGateway("A3");
        scenario
            .Step("1.c", "IDENTIFY with the right token, shard [0, 1] and intents 1 << 30")
            .Raw(a3, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, 1L << 30, (0, 1)))
                    .Expect(Frame.Close(4013).Or("disallowed intents", Frame.Close(4014)))
            );

        // Step 2: no intents.
        var b = scenario.RawGateway("B");
        scenario
            .Step("2", "IDENTIFY without the field intents")
            .Raw(b, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, intents: null))
                    .Expect(Frame.Close(4013).Or("accepted: READY", Frame.Dispatch("READY")).Or("another refusal: 4002", Frame.Close(4002)))
            );

        // Step 3: RESUME with a wrong token.
        var c = scenario.RawGateway("C");
        Ref session3 = null!;
        scenario
            .Step("3.a", "IDENTIFY, then cut the socket (a resumable session)")
            .Raw(c, e =>
                e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session3).Abort()
            );

        var d = scenario.RawGateway("D");
        scenario
            .Step("3.b", "reopen and RESUME with a wrong token")
            .Raw(d, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Invalid, session3, SeqSpec.LastOf(c)))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or("authentication failed: 4004", Frame.Close(4004))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );

        // Step 4: RESUME of a session that is still tied to an open connection.
        var e4 = scenario.RawGateway("E");
        Ref session4 = null!;
        scenario
            .Step("4.a", "connection A (E): IDENTIFY and stay open")
            .Raw(e4, e => e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session4));

        var f4 = scenario.RawGateway("F");
        scenario
            .Step("4.b", "connection B (F): RESUME the session of A")
            .Raw(f4, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session4, SeqSpec.LastOf(e4)))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or("the session moves to B: RESUMED", Frame.Dispatch("RESUMED"))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                            .Or("4005 or another closing", Frame.Close(4005))
                    )
            );

        scenario.Step("4.c", "connection A (E): what it received meanwhile").Raw(e4, e => e.Expect(Frame.Quiet(Settle)));

        // Step 5: two IDENTIFY, then RESUME after the closing.
        var g = scenario.RawGateway("G");
        Ref session5 = null!;
        scenario
            .Step("5.a", "IDENTIFY twice on one connection")
            .Raw(g, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify())
                    .ExpectDispatch("READY")
                    .Capture("d.session_id", out session5)
                    .Send(Frames.Identify())
                    .Expect(Frame.Close(4005))
            );

        var h = scenario.RawGateway("H");
        scenario
            .Step("5.b", "after the closing, RESUME the session")
            .Raw(h, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session5, SeqSpec.LastOf(g)))
                    .Expect(Frame.Dispatch("RESUMED").Or("INVALID_SESSION: the session ended with the closing", Frame.Op(9)))
            );

        // Step 6: frames before IDENTIFY.
        var k = scenario.RawGateway("K");
        scenario
            .Step("6.a", "a heartbeat before IDENTIFY")
            .Raw(k, e => e.Open().ExpectOp(10).Send(Frames.Heartbeat(null)).Expect(Frame.Op(11)));

        scenario
            .Step("6.b", "a presence update (op 3) before IDENTIFY")
            .Raw(k, e =>
                e.Send(Frames.Op(3, """{"since":null,"activities":[],"status":"online","afk":false}""")).Expect(Frame.Close(4003))
            );

        var l = scenario.RawGateway("L");
        scenario
            .Step("6.c", "on a new connection, a request for the soundboard sounds (op 31) before IDENTIFY")
            .Raw(l, e => e.Open().ExpectOp(10).Send(Frames.Op(31, """{"guild_ids":[]}""")).Expect(Frame.Close(4003)));

        // Step 7: a seq that was never sent.
        var m = scenario.RawGateway("M");
        Ref session7 = null!;
        scenario
            .Step("7.a", "IDENTIFY, then cut the socket")
            .Raw(m, e =>
                e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session7).Abort()
            );

        var n = scenario.RawGateway("N");
        scenario
            .Step("7.b", "RESUME with seq = the last s + 1000")
            .Raw(n, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.LastOf(m, 1000)))
                    .Expect(
                        Frame
                            .Close(4007)
                            .Or("INVALID_SESSION, not resumable", Frame.Op(9).Where("d", Json.Is(false)))
                            .Or("RESUMED: the seq is not checked", Frame.Dispatch("RESUMED"))
                    )
            );

        // Step 8: a valid RESUME.
        var i8 = scenario.RawGateway("I");
        Ref session8 = null!;
        scenario
            .Step("8.a", "IDENTIFY, then cut the socket")
            .Raw(i8, e =>
                e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session8).Abort()
            );

        var j = scenario.RawGateway("J");
        scenario
            .Step("8.b", "RESUME with the last s: the RESUMED frame")
            .Raw(j, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session8, SeqSpec.LastOf(i8)))
                    .Expect(
                        Frame
                            .Dispatch("RESUMED")
                            .Where("s", Json.Present)
                            .Or("RESUMED without s", Frame.Dispatch("RESUMED").Where("s", Json.Absent))
                            .Or("INVALID_SESSION", Frame.Op(9))
                    )
            );

        // Step 9: RESUME of an unknown session, then IDENTIFY on the same connection.
        var o = scenario.RawGateway("O");
        scenario
            .Step("9.a", "RESUME a session that does not exist")
            .Raw(o, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, scenario.Unknown, SeqSpec.Literal(1)))
                    .Expect(Frame.Op(9).Where("d", Json.Is(false)).Or("closing 4004", Frame.Close(4004)))
            );

        scenario
            .Step("9.b", "then IDENTIFY on the same connection")
            .Raw(o, e => e.Send(Frames.Identify()).Expect(Frame.Dispatch("READY").Or("closing 4005", Frame.Close(4005))));

        // Step 10: RESUME on a connection that is already identified.
        var p = scenario.RawGateway("P");
        Ref session10 = null!;
        scenario
            .Step("10", "IDENTIFY, then RESUME the same session on the same connection")
            .Raw(p, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify())
                    .ExpectDispatch("READY")
                    .Capture("d.session_id", out session10)
                    .Send(Frames.Resume(TokenKind.Bot, session10, SeqSpec.LastOf(p)))
                    .Expect(Frame.Close(4005).Or("INVALID_SESSION", Frame.Op(9)).Or("RESUMED", Frame.Dispatch("RESUMED")))
            );

        // Step 11: frames that are not valid frames.
        var q = scenario.RawGateway("Q");
        scenario
            .Step("11.a", "send {\"d\":null}")
            .Raw(q, e =>
                e.Open().ExpectOp(10).Send(Frames.Text("""{"d":null}""")).Expect(Frame.Close(4002).Or("closing 4001", Frame.Close(4001)))
            );

        var r = scenario.RawGateway("R");
        scenario
            .Step("11.b", "on a new connection, send {\"op\":\"x\"}")
            .Raw(r, e =>
                e.Open().ExpectOp(10).Send(Frames.Text("""{"op":"x"}""")).Expect(Frame.Close(4002).Or("closing 4001", Frame.Close(4001)))
            );

        // Step 12: IDENTIFY with a badly typed field.
        var s = scenario.RawGateway("S");
        scenario
            .Step("12.a", "IDENTIFY with \"token\": 1")
            .Raw(s, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("token", "1"))
                    .Expect(
                        Frame.Close(4001).Or("authentication failed: 4004", Frame.Close(4004)).Or("decode error: 4002", Frame.Close(4002))
                    )
            );

        var t = scenario.RawGateway("T");
        scenario
            .Step("12.b", "IDENTIFY with \"shard\": \"0\"")
            .Raw(t, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("shard", "\"0\""))
                    .Expect(Frame.Close(4001).Or("invalid shard: 4010", Frame.Close(4010)).Or("decode error: 4002", Frame.Close(4002)))
            );

        // Step 13: the version of the Gateway.
        var u = scenario.RawGateway("U");
        scenario
            .Step("13", "open ?v=9&encoding=json: does HELLO arrive, then IDENTIFY")
            .Raw(u, e =>
                e.Open("?v=9&encoding=json")
                    .Collect("frames after opening version 9", TimeSpan.FromSeconds(2))
                    .Send(Frames.Identify())
                    .Expect(
                        Frame
                            .Close(4012)
                            .Or("READY: Discord accepts version 9", Frame.Dispatch("READY"))
                            .Or("another closing: 4004", Frame.Close(4004))
                    )
            );
    }
}
