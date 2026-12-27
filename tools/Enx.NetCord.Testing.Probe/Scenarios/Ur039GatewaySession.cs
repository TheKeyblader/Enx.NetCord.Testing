using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-039: the protocol of a Gateway session, on raw connections (ADR 0015 section 3): the order of the refusals of an
/// <c>IDENTIFY</c>, the sessions that <c>RESUME</c> resumes, the frames that make no sense. The expectation of a step is what the fake
/// does (amendment 09C of ADR 0009, aligned on the runs of 2026-12-06 and 2026-12-27); what the fake did before, and what Discord
/// might do instead, are named alternatives. The cases of UR-083, UR-095, UR-133 and UR-136, which are about the same connections,
/// are run with it. A connection that must stay open while another one acts (step 4) keeps its heartbeat between the exchanges.
/// </summary>
internal sealed class Ur039GatewaySession : IProbeScenario
{
    internal const string IdentifyLimit = "1000 IDENTIFY per 24 h per bot: past it Discord closes the sessions and resets the bot token";
    private const int DocumentedMinimum = 50;
    private const string Before = "(the fake before PAR-GW-06)";
    private const string Before08 = "(the fake before PAR-GW-08)";
    private const string PresenceUpdate = """{"since":null,"activities":[],"status":"online","afk":false}""";

    // The commands a dispossessed connection sends (4.m). The guild 1 does not exist: nothing can happen to a real one.
    private const string VoiceStateUpdate = """{"guild_id":"1","channel_id":null,"self_mute":false,"self_deaf":false}""";
    private const string RequestGuildMembers = """{"guild_id":"1","query":"","limit":1}""";
    private const string RequestSoundboardSounds = """{"guild_ids":[]}""";
    private const string RequestChannelInfo = """{"guild_id":"1","fields":["status"]}""";

    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public string Id => "UR-039";

    /// <inheritdoc />
    public string Title => "Gateway session protocol: order of the refusals, RESUME, malformed frames";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        // One per IDENTIFY frame of the step, two for 5.a.
        var identify = Cost.Quota("identify", 1, IdentifyLimit);
        scenario.CostsOf(
            identify,
            "1.a",
            "1.b",
            "1.c",
            "1.d",
            "1.e",
            "2",
            "3.a",
            "4.a",
            "4.f",
            "7.a",
            "8.a",
            "9.b",
            "10",
            "12.a",
            "12.b",
            "12.c",
            "12.d",
            "12.e",
            "12.f",
            "12.g",
            "12.h",
            "12.i",
            "12.j",
            "13",
            "15.a",
            "15.b"
        );
        scenario.CostsOf(Cost.Quota("identify", 2, IdentifyLimit), "5.a");
        scenario.Deviation(
            "every connection of the point is a raw connection of its own (A, A2, A3, B, C…), opened by its exchange and closed by the tool at the end of the run if it is still open; the connections of the point named A and B are E and F in step 4"
        );
        scenario.Deviation(
            "1: three IDENTIFY, one per fault removed (1.a all three faults, 1.b the token fixed, 1.c the shard fixed), then the wrong token without the faulty shard (1.d alone, 1.e with the faulty intents); the point's final IDENTIFY without a fault is the one of step 2 with intents, or of 3.a"
        );
        scenario.Deviation("3, 7 and 8: \"cut the socket\" is an abort without a closing handshake, so that the session stays resumable");
        scenario.Deviation("every valid IDENTIFY asks for the intent GUILDS (1) only");
        scenario.Deviation(
            "the bot is dedicated to the probe and a raw IDENTIFY gets a READY with the guilds of the whitelist: the payload of a guild outside the whitelist is dropped from the journal"
        );
        scenario.Deviation(
            "added to the point: 4.f (UR-136, A identifies again after it was dispossessed), 4.g, 4.h and 4.m (sends on a dispossessed connection), 4.j, 4.k, 4.i and 4.l (RESUMEs on a bound connection and the session it leaves), 7.c to 7.e (a seq that is not an integer, is negative or is absent), 12.c to 12.j (UR-095 and the badly typed fields), 14 (UR-133, a binary message) and 15 (UR-083, large_threshold); 12.a is the \"token\": 1 case of 12.c"
        );
        scenario.Deviation(
            "4 is run in the order it is listed: 4.j (the wrong token, on a connection that is still bound) comes before 4.i, which takes the session of B; on the expected path 4.j has already detached that session from F, so 4.i resumes a detached session from a bound connection"
        );
        scenario.Deviation(
            "4: the wait of 60 s of the run of 2026-12-27 (4.d, 4.e) is gone: the late INVALID_SESSION that Discord sends to a dispossessed connection has no known cause and is not modelled, so 4.f identifies at once"
        );
        scenario.Deviation(
            "a partial rerun (--steps) includes the whole of 4 (the sessions come from 4.a and 4.f) and 7.a before 7.c, 7.d and 7.e"
        );
        scenario.Deviation(
            "15: large is read on the first GUILD_CREATE, of a guild of 2 to 50 members (the guilds of the probe); large is false there whatever is done with 300, so 15.b only shows that 300 is accepted or refused"
        );

        OrderOfRefusals(scenario);
        WrongTokenResume(scenario);
        SessionStillBound(scenario);
        ResumeAfterClosing(scenario);
        BeforeIdentify(scenario);
        SequenceNumbers(scenario);
        ValidResume(scenario);
        UnknownSession(scenario);
        ResumeOnItsOwnConnection(scenario);
        MalformedFrames(scenario);
        BadlyTypedIdentify(scenario);
        Version9(scenario);
        BinaryMessage(scenario);
        LargeThreshold(scenario);
    }

    private static void OrderOfRefusals(ScenarioBuilder scenario)
    {
        var a = scenario.RawGateway("A");
        scenario
            .Step("1.a", "IDENTIFY with a wrong token, shard [5, 2] and intents 1 << 30")
            .Raw(a, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Invalid, 1L << 30, (5, 2)))
                    .Expect(
                        Frame
                            .Close(4010)
                            .Or($"token checked first {Before}", Frame.Close(4004))
                            .Or("intents checked first", Frame.Close(4013))
                    )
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

        var a4 = scenario.RawGateway("A4");
        scenario
            .Step("1.d", "IDENTIFY with a wrong token and no other fault")
            .Raw(a4, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Invalid))
                    .Expect(Frame.Close(4004).Or("INVALID_SESSION, like a token that is not a string", Frame.Op(9)))
            );

        var a5 = scenario.RawGateway("A5");
        scenario
            .Step("1.e", "IDENTIFY with a wrong token and intents 1 << 30, valid shard [0, 1]")
            .Raw(a5, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Invalid, 1L << 30, (0, 1)))
                    .Expect(Frame.Close(4004).Or("intents checked first", Frame.Close(4013)))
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
    }

    private static void WrongTokenResume(ScenarioBuilder scenario)
    {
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
    }

    // Step 4: RESUME of a session that is still tied to an open connection, and what becomes of that connection.
    private static void SessionStillBound(ScenarioBuilder scenario)
    {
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
                            .Dispatch("RESUMED")
                            .Or($"refused: INVALID_SESSION {Before}", Frame.Op(9).Where("d", Json.Is(false)))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                            .Or("4005 or another closing", Frame.Close(4005))
                    )
            );

        scenario.Step("4.c", "connection A (E): what it received meanwhile").Raw(e4, e => e.Expect(Frame.Quiet(Settle)));

        Ref session4f = null!;
        scenario
            .Step("4.f", "connection A (E): IDENTIFY again, although it was dispossessed (UR-136)")
            .Raw(e4, e =>
                e.Send(Frames.Identify())
                    .Expect(
                        Frame
                            .Dispatch("READY")
                            .Or("closing 4005: the connection still counts as identified", Frame.Close(4005))
                            .Or("INVALID_SESSION", Frame.Op(9))
                    )
                    .Capture("d.session_id", out session4f)
            );

        var w = scenario.RawGateway("W");
        scenario
            .Step("4.g", "connection W: RESUME the new session of A, which is dispossessed again")
            .Raw(w, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session4f, SeqSpec.LastOf(e4)))
                    .Expect(Frame.Dispatch("RESUMED").Or("INVALID_SESSION", Frame.Op(9)))
            );

        scenario
            .Step("4.h", "the dispossessed connection A (E) sends a presence update (op 3), then a heartbeat")
            .Raw(e4, e =>
                e.Send(Frames.Op(3, PresenceUpdate))
                    .Send(Frames.Heartbeat(null))
                    .Expect(
                        Frame
                            .Op(11)
                            .Or($"closing 4003 {Before08}", Frame.Close(4003))
                            .Or("late INVALID_SESSION (cause unknown, not modelled)", Frame.Op(9))
                    )
            );

        scenario
            .Step("4.m", "the dispossessed connection A (E) sends op 4, 8, 31 and 43, then a heartbeat")
            .Raw(e4, e =>
                e.Send(Frames.Op(4, VoiceStateUpdate))
                    .Send(Frames.Op(8, RequestGuildMembers))
                    .Send(Frames.Op(31, RequestSoundboardSounds))
                    .Send(Frames.Op(43, RequestChannelInfo))
                    .Send(Frames.Heartbeat(null))
                    .Expect(
                        Frame
                            .Op(11)
                            .Or("closing 4003, as on a connection that never identified", Frame.Close(4003))
                            .Or("closing 4001", Frame.Close(4001))
                            .Or("late INVALID_SESSION (cause unknown, not modelled)", Frame.Op(9))
                    )
            );

        scenario
            .Step("4.j", "connection B (F), still bound to its session, RESUMEs it with a wrong token")
            .Raw(f4, e =>
                e.Send(Frames.Resume(TokenKind.Invalid, session4, SeqSpec.LastOf(f4)))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or("closing 4004", Frame.Close(4004))
                            .Or("closing 4005", Frame.Close(4005))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );

        scenario
            .Step(
                "4.k",
                "after the refusal, connection B (F) sends a presence update (op 3), then a heartbeat: does it still hold a session"
            )
            .Raw(f4, e =>
                e.Send(Frames.Op(3, PresenceUpdate))
                    .Send(Frames.Heartbeat(null))
                    .Expect(Frame.Close(4003).Or("the connection keeps its session: op 11", Frame.Op(11)))
            );

        scenario
            .Step("4.i", "connection W, bound to a session, RESUMEs the session of B (F)")
            .Raw(w, e =>
                e.Send(Frames.Resume(TokenKind.Bot, session4, SeqSpec.LastOf(f4)))
                    .Expect(Frame.Dispatch("RESUMED").Or($"closing 4005 {Before08}", Frame.Close(4005)).Or("INVALID_SESSION", Frame.Op(9)))
            );

        var y = scenario.RawGateway("Y");
        scenario
            .Step("4.l", "connection Y: RESUME the session that W held before 4.i and left")
            .Raw(y, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session4f, SeqSpec.LastOf(e4)))
                    .Expect(
                        Frame
                            .Dispatch("RESUMED")
                            .Or("the session that was left is not resumable", Frame.Op(9).Where("d", Json.Is(false)))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );
    }

    // Step 5: two IDENTIFY, then RESUME after the closing.
    private static void ResumeAfterClosing(ScenarioBuilder scenario)
    {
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
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or($"RESUMED: the session survives 4005 {Before}", Frame.Dispatch("RESUMED"))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );
    }

    // Step 6: frames before IDENTIFY.
    private static void BeforeIdentify(ScenarioBuilder scenario)
    {
        var k = scenario.RawGateway("K");
        scenario
            .Step("6.a", "a heartbeat before IDENTIFY")
            .Raw(k, e => e.Open().ExpectOp(10).Send(Frames.Heartbeat(null)).Expect(Frame.Op(11)));

        scenario
            .Step("6.b", "a presence update (op 3) before IDENTIFY")
            .Raw(k, e => e.Send(Frames.Op(3, PresenceUpdate)).Expect(Frame.Close(4003)));

        var l = scenario.RawGateway("L");
        scenario
            .Step("6.c", "on a new connection, a request for the soundboard sounds (op 31) before IDENTIFY")
            .Raw(l, e => e.Open().ExpectOp(10).Send(Frames.Op(31, """{"guild_ids":[]}""")).Expect(Frame.Close(4003)));
    }

    // Step 7: a seq that was never sent, then a seq that is not one.
    private static void SequenceNumbers(ScenarioBuilder scenario)
    {
        var m = scenario.RawGateway("M");
        Ref session7 = null!;
        scenario
            .Step("7.a", "IDENTIFY, then cut the socket")
            .Raw(m, e =>
                e.Open().ExpectOp(10).Send(Frames.Identify()).ExpectDispatch("READY").Capture("d.session_id", out session7).Abort()
            );

        var n = scenario.RawGateway("N");
        scenario
            .Step("7.b", "RESUME with seq = the last s + 1000, then cut the socket")
            .Raw(n, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.LastOf(m, 1000)))
                    .Expect(
                        Frame
                            .Dispatch("RESUMED")
                            .Or($"invalid seq: 4007 {Before}", Frame.Close(4007))
                            .Or("INVALID_SESSION, not resumable", Frame.Op(9).Where("d", Json.Is(false)))
                    )
                    .Abort()
            );

        var m2 = scenario.RawGateway("M2");
        scenario
            .Step("7.c", "RESUME the same session with a seq that is not an integer (1.5)")
            .Raw(m2, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.LastOf(m)).With("seq", "1.5"))
                    .Expect(
                        Frame
                            .Dispatch("RESUMED")
                            .Or($"invalid payload: 4001 {Before08}", Frame.Close(4001))
                            .Or("decode error: 4002", Frame.Close(4002))
                            .Or("invalid seq: 4007", Frame.Close(4007))
                            .Or("INVALID_SESSION", Frame.Op(9))
                    )
            );

        var m3 = scenario.RawGateway("M3");
        scenario
            .Step("7.d", "RESUME the same session with seq = -1")
            .Raw(m3, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.Literal(-1)))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or($"RESUMED {Before08}", Frame.Dispatch("RESUMED"))
                            .Or("invalid seq: 4007", Frame.Close(4007))
                            .Or("invalid payload: 4001", Frame.Close(4001))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );

        var m4 = scenario.RawGateway("M4");
        scenario
            .Step("7.e", "RESUME the same session without the field seq, then with it: the control that the session was alive")
            .Raw(m4, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.LastOf(m)).Without("seq"))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or("RESUMED: accepted without seq", Frame.Dispatch("RESUMED"))
                            .Or("invalid payload: 4001", Frame.Close(4001))
                            .Or("decode error: 4002", Frame.Close(4002))
                            .Or("invalid seq: 4007", Frame.Close(4007))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
                    .Send(Frames.Resume(TokenKind.Bot, session7, SeqSpec.LastOf(m)))
                    .Expect(Frame.Dispatch("RESUMED").Or("the session was not alive: the refusal above proves nothing", Frame.Op(9)))
            );
    }

    private static void ValidResume(ScenarioBuilder scenario)
    {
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
    }

    // Step 9: RESUME of an unknown session, then IDENTIFY on the same connection.
    private static void UnknownSession(ScenarioBuilder scenario)
    {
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
    }

    // Step 10: RESUME on a connection that is already identified.
    private static void ResumeOnItsOwnConnection(ScenarioBuilder scenario)
    {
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
                    .Expect(Frame.Dispatch("RESUMED").Or($"closing 4005 {Before}", Frame.Close(4005)).Or("INVALID_SESSION", Frame.Op(9)))
            );
    }

    // Step 11: frames that are not valid frames.
    private static void MalformedFrames(ScenarioBuilder scenario)
    {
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
    }

    // Step 12: IDENTIFY with a badly typed, missing or malformed field.
    private static void BadlyTypedIdentify(ScenarioBuilder scenario)
    {
        NotAString(scenario, "S", "12.a", "IDENTIFY with \"token\": 1, then a heartbeat", Frames.Identify().With("token", "1"));

        var t = scenario.RawGateway("T");
        scenario
            .Step("12.b", "IDENTIFY with \"shard\": \"0\"")
            .Raw(t, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("shard", "\"0\""))
                    .Expect(
                        Frame
                            .Close(4010)
                            .Or($"invalid payload: 4001 {Before}", Frame.Close(4001))
                            .Or("decode error: 4002", Frame.Close(4002))
                    )
            );

        var s2 = scenario.RawGateway("S2");
        scenario
            .Step("12.c", "IDENTIFY with \"token\": \"x\"")
            .Raw(s2, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("token", "\"x\""))
                    .Expect(
                        Frame
                            .Close(4004)
                            .Or("INVALID_SESSION, like a token that is not a string", Frame.Op(9))
                            .Or("decode error: 4002", Frame.Close(4002))
                    )
            );

        MalformedShard(scenario, "T2", "12.d", "[0]");
        MalformedShard(scenario, "T3", "12.e", "[\"0\",1]");
        MalformedShard(scenario, "T4", "12.f", "[0,\"1\"]");

        NotAString(scenario, "S3", "12.g", "IDENTIFY without the field token, then a heartbeat", Frames.Identify().Without("token"));
        NotAString(scenario, "S4", "12.h", "IDENTIFY with \"token\": null, then a heartbeat", Frames.Identify().With("token", "null"));

        var s5 = scenario.RawGateway("S5");
        scenario
            .Step("12.i", "IDENTIFY with \"intents\": \"1\"")
            .Raw(s5, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("intents", "\"1\""))
                    .Expect(
                        Frame
                            .Dispatch("READY")
                            .Or($"invalid payload: 4001 {Before08}", Frame.Close(4001))
                            .Or("invalid intents: 4013", Frame.Close(4013))
                            .Or("decode error: 4002", Frame.Close(4002))
                    )
            );

        var s6 = scenario.RawGateway("S6");
        scenario
            .Step("12.j", "IDENTIFY whose d is not an object (1)")
            .Raw(s6, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Op(2, "1"))
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or($"invalid payload: 4001 {Before08}", Frame.Close(4001))
                            .Or("decode error: 4002", Frame.Close(4002))
                            .Or("authentication failed: 4004", Frame.Close(4004))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
            );
    }

    // A token that is not a string: Invalid Session, and the connection stays open (a heartbeat is still answered).
    private static void NotAString(ScenarioBuilder scenario, string connection, string number, string title, IdentifyFrame identify)
    {
        var handle = scenario.RawGateway(connection);
        scenario
            .Step(number, title)
            .Raw(handle, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(identify)
                    .Expect(
                        Frame
                            .Op(9)
                            .Where("d", Json.Is(false))
                            .Or($"invalid payload: 4001 {Before}", Frame.Close(4001))
                            .Or("authentication failed: 4004", Frame.Close(4004))
                            .Or("decode error: 4002", Frame.Close(4002))
                            .Or("INVALID_SESSION, resumable", Frame.Op(9).Where("d", Json.Is(true)))
                    )
                    .Send(Frames.Heartbeat(null))
                    .Expect(Frame.Op(11))
            );
    }

    private static void MalformedShard(ScenarioBuilder scenario, string connection, string number, string shard)
    {
        var handle = scenario.RawGateway(connection);
        scenario
            .Step(number, $"IDENTIFY with \"shard\": {shard}")
            .Raw(handle, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("shard", shard))
                    .Expect(
                        Frame
                            .Close(4010)
                            .Or("invalid payload: 4001", Frame.Close(4001))
                            .Or("decode error: 4002", Frame.Close(4002))
                            .Or("accepted: READY", Frame.Dispatch("READY"))
                    )
            );
    }

    // Step 13: the version of the Gateway.
    private static void Version9(ScenarioBuilder scenario)
    {
        var u = scenario.RawGateway("U");
        scenario
            .Step("13", "open ?v=9&encoding=json: does HELLO arrive, then IDENTIFY")
            .Raw(u, e =>
                e.Open("?v=9&encoding=json")
                    .Expect(Frame.Op(10).Or($"no HELLO, closing 4012 {Before}", Frame.Close(4012)))
                    .Send(Frames.Identify())
                    .Expect(
                        Frame
                            .Dispatch("READY")
                            .Where("d.v", Json.Is(9))
                            .Or($"closing 4012 {Before}", Frame.Close(4012))
                            .Or("READY with another version", Frame.Dispatch("READY"))
                            .Or("another closing: 4004", Frame.Close(4004))
                    )
            );
    }

    private static void BinaryMessage(ScenarioBuilder scenario)
    {
        var v = scenario.RawGateway("V");
        scenario
            .Step("14", "send {\"op\":1,\"d\":null} in a binary message (UR-133)")
            .Raw(v, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Binary(Frames.Heartbeat(null)))
                    .Expect(
                        Frame.Op(11).Or($"decode error: 4002 {Before08}", Frame.Close(4002)).Or("invalid payload: 4001", Frame.Close(4001))
                    )
            );
    }

    private static void LargeThreshold(ScenarioBuilder scenario)
    {
        LargeThreshold(scenario, "X1", "15.a", 1);
        LargeThreshold(scenario, "X2", "15.b", 300);
    }

    private static void LargeThreshold(ScenarioBuilder scenario, string connection, string number, int threshold)
    {
        var handle = scenario.RawGateway(connection);
        var value = threshold.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var guild = Frame.Dispatch("GUILD_CREATE").Where("d.large", Json.Is(false));

        // Only a threshold below the members of the guild can show that it is used as sent.
        if (threshold < DocumentedMinimum)
        {
            guild = guild.Or("large is true: the value is used as sent", Frame.Dispatch("GUILD_CREATE").Where("d.large", Json.Is(true)));
        }

        scenario
            .Step(number, $"IDENTIFY with large_threshold {value} (UR-083): large of GUILD_CREATE")
            .Raw(handle, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify().With("large_threshold", value))
                    .Expect(Frame.Dispatch("READY").Or("refused: 4001", Frame.Close(4001)).Or("refused: 4002", Frame.Close(4002)))
                    .Expect(guild)
            );
    }
}
