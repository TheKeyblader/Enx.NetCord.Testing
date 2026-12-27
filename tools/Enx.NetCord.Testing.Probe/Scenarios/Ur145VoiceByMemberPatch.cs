using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-145: voice through <c>PATCH</c> of a member (refusals out of voice, order of the events), with the case 2 of UR-152 (a
/// server mute survives a departure), which needs the same member in the same voice channel. The member the run acts on is
/// <c>Users:Second</c>, who joins and leaves by hand; the bot mutes, moves and disconnects. A member out of voice cannot be
/// modified, so <c>$Second</c> is brought back into voice before the end, for the cleanup to lift any mute left.
/// </summary>
internal sealed class Ur145VoiceByMemberPatch : IProbeScenario
{
    private const string MemberUpdate = "GUILD_MEMBER_UPDATE";
    private const string VoiceUpdate = "VOICE_STATE_UPDATE";

    /// <inheritdoc />
    public string Id => "UR-145";

    /// <inheritdoc />
    public string Title => "Voice by PATCH of a member: refusals out of voice, order of the events (with UR-152)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var second = scenario.User("Second");
        var text = scenario.TempTextChannel(guild, "ur145", replaces: "T");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildVoiceStates);

        DeclareCostsAndDeviations(scenario);

        UrKnownMembers.Require(
            scenario,
            "0.g",
            "guard: $Second is a member of $G1, not server muted nor deafened (a mute from before the run must not be lifted)",
            guild,
            second,
            withoutServerVoiceFlags: true
        );

        scenario
            .Step("0.a", "guard: $Second is in no voice channel (UR-145, step 1 needs it, and a join must be seen)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/voice-states/{second}")
            .Expect(Expect.Status(404).Code(10065).Or("$Second is in a voice channel", Expect.Status(200)))
            .Precondition();

        var first = VoiceChannel(scenario, guild, "0.b", "v1", "voiceOne");
        var other = VoiceChannel(scenario, guild, "0.c", "v2", "voiceTwo");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS, GUILD_VOICE_STATES)").Connect(bot);

        OutOfVoice(scenario, guild, second, first);

        scenario
            .Step("2.a", "$Second joins $V1")
            .Human(
                $"with the account $Second, join the voice channel probe-ur145-v1-… of $G1",
                HumanCompletion.Event(Voice(second)).By(HumanActor.Second).In(first).On(bot)
            )
            .Capture("guild_id", out var joinedIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Voice(second).Where("channel_id", Json.Is(first))));

        scenario
            .Step("2.b", "PATCH mute true on $Second in voice (order of the events)")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"mute": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"mute": false}""")
            .Expect(Expect.Status(200).WithBody("mute", Json.Is(true)).Or("refused", Expect.Status(403)))
            .ExpectDispatches(bot, window => MuteEvents(window.Scope(guild), second, true));

        // A step of its own: a capture of 2.b that failed (a 2xx without the member) would have kept its cleanup from being
        // registered, and left $Second muted without a word.
        scenario
            .Step("2.c", "GET $Second: server muted by 2.b (what 152.2b rests on)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .CaptureIfMatched("user.id", out var muted)
            .Expect(Expect.Status(200).WithBody("mute", Json.Is(true)).Or("not server muted", Expect.Status(200)));

        scenario
            .Step("3", "PATCH channel_id $V2: move $Second")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"channel_id": {{other}} }""")
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403)))
            .ExpectDispatches(bot, window => VoiceOnly(window.Scope(guild), second, Json.Is(other)));

        ChannelErrors(scenario, guild, second, text, joinedIn);
        MuteSurvivesDeparture(scenario, bot, guild, second, first, muted);
        Restore(scenario, bot, guild, second, first, joinedIn);

        BotMovedByAModerator(scenario, bot, guild, first, other);

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    // UR-152, case 1. The gestures of the moderator are made on the bot: their dispatches carry the ID of the bot.
    private static void BotMovedByAModerator(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref first, Ref other)
    {
        // GUILDS | GUILD_VOICE_STATES.
        var connection = scenario.RawGateway("voice");
        Ref session = null!;
        scenario
            .Step("152.1a", "UR-152, case 1: the bot joins $V1 (op 4) on a raw connection of its own")
            .Raw(connection, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, 1 | 128))
                    .ExpectDispatch("READY")
                    .Capture("d.session_id", out session)
                    .Send(
                        Frames.Targeting(
                            4,
                            $$"""{"guild_id": {{guild}}, "channel_id": {{first}}, "self_mute": false, "self_deaf": false}"""
                        )
                    )
                    .Expect(Frame.Dispatch(VoiceUpdate).Where("d.user_id", Json.Is(scenario.Bot)).Where("d.channel_id", Json.Is(first)))
            );

        scenario
            .Step("152.1b", "UR-152, case 1: a moderator moves the bot to $V2")
            .Human(
                $"with your own account, drag the bot from the voice channel probe-ur145-v1-… into probe-ur145-v2-… in $G1",
                HumanCompletion.Event(Voice(scenario.Bot).Where("channel_id", Json.Is(other))).AboutTheBot().On(bot)
            )
            .Capture("guild_id", out var movedIn)
            .ExpectDispatches(bot, window => Moved(window.Scope(guild, session), scenario.Bot, Json.Is(other), session));

        scenario
            .Step("152.1c", "UR-152, case 1: the moderator disconnects the bot")
            .Human(
                $"with your own account, disconnect the bot from voice (right click on it, Disconnect)",
                HumanCompletion.Event(Voice(scenario.Bot).Where("channel_id", Json.Null)).AboutTheBot().On(bot)
            )
            .ExpectDispatches(bot, window => Moved(window.Scope(guild, session, movedIn), scenario.Bot, Json.Null, session));
    }

    // The VOICE_STATE_UPDATE of the bot, with the session_id of the connection that joined.
    private static void Moved(DispatchWindowBuilder window, Ref bot, JsonExpectation channel, Ref session) =>
        window
            .InOrder(Voice(bot).Where("channel_id", channel).Where("session_id", Json.Is(session)))
            .Or("another session_id", other => other.InOrder(Voice(bot).Where("channel_id", channel)));

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.CostsOf(
            Cost.Destructive(
                "2.b server mutes $Second in $G1; 5.a lifts it, and 5.c brings $Second back into voice so that the cleanup (mute false) succeeds. A member out of voice cannot be modified (40032): if the run stops, or 5 is skipped, while $Second is out of voice, the server mute STAYS and follows $Second: lift it by hand (right click the member in a voice channel, Server Mute)"
            ),
            "2.b"
        );
        scenario.CostsOf(
            Cost.Destructive(
                "1.b asks to deafen $Second out of voice, which Discord is expected to refuse: if it accepts, the cleanup sets deaf false"
            ),
            "1.b"
        );
        scenario.Costs(
            Cost.Note(
                "before the run: $Second is in no voice channel and neither server muted nor deafened; the bot has MANAGE_CHANNELS, MUTE_MEMBERS, DEAFEN_MEMBERS and MOVE_MEMBERS; Server Members intent enabled"
            ),
            Cost.Note(
                "select 0 whole (0.g keeps a server mute set before the run). UR-145 alone: --steps 0,1,2,3,4,5; UR-152 case 1 alone: --steps 0,152.1a,152.1b,152.1c; UR-152 case 2 alone: --steps 0,2,152.2a,152.2b,5"
            ),
            Cost.Note("UR-152 case 1: the bot has CONNECT, and your own account has Move Members in $G1")
        );
        scenario.Deviation(
            "UR-152 case 1: the op 4 leaves from a raw connection of the bot, whose session_id the events are compared to; the bot never opens a voice connection, so if Discord ends its voice state before the gesture, 152.1b is not the point's"
        );
        scenario.Deviation(
            "the voice states and members of the other accounts of $G1 are left out of the frames (MP-01P); the field filtered of a frame counts them"
        );
        scenario.Deviation("$T is a temporary text channel of $G1; $V1 and $V2 are temporary voice channels");
        scenario.Deviation(
            "2.b, 5.a: \"a single VOICE_STATE_UPDATE\" is not checked by the step: the analysis counts the dispatches of the window in the summary"
        );
        scenario.Deviation(
            "UR-152 case 2 runs between steps 4 and 5: the server mute of 2.b is the moderator's, and $Second comes back to $V1"
        );
        scenario.Deviation("5.c is added: it lets the cleanup lift a mute, which it cannot do out of voice");
    }

    private static Ref VoiceChannel(ScenarioBuilder scenario, Ref guild, string number, string suffix, string name)
    {
        scenario
            .Step(number, $"create the temporary voice channel probe-ur145-{suffix}")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                ProbeJson.FromLiteral(
                    new System.Text.Json.Nodes.JsonObject { ["name"] = $"probe-ur145-{suffix}-<run>", ["type"] = 2 }.ToJsonString()
                )
            )
            .Capture("id", out var channel, name)
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));
        return channel;
    }

    /// <summary>Step 1: the four <c>PATCH</c> on a member who is in no voice channel.</summary>
    private static void OutOfVoice(ScenarioBuilder scenario, Ref guild, Ref second, Ref voice)
    {
        scenario
            .Step("1.a", "PATCH mute false on $Second out of voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Json($$"""{"mute": false}""")
            .Expect(NotConnected())
            .Observe("error message", "message");

        scenario
            .Step("1.b", "PATCH deaf true on $Second out of voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Json($$"""{"deaf": true}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"deaf": false}""")
            .Expect(NotConnected())
            .Observe("error message", "message");

        scenario
            .Step("1.c", "PATCH channel_id $V1 on $Second out of voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Json($$"""{"channel_id": {{voice}} }""")
            .Expect(NotConnected())
            .Observe("error message", "message");

        scenario
            .Step("1.d", "PATCH channel_id null on $Second out of voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Json($$"""{"channel_id": null}""")
            .Expect(NotConnected())
            .Observe("error message", "message");
    }

    /// <summary>Step 4: a channel that does not exist, then a text channel.</summary>
    private static void ChannelErrors(ScenarioBuilder scenario, Ref guild, Ref second, Ref text, Ref joinedIn)
    {
        scenario
            .Step("4.a", "PATCH channel_id 1, a channel that does not exist, on $Second in voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"channel_id": {{scenario.Unknown}} }""")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10003)
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("refused with another code", Expect.Status(400))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");

        scenario
            .Step("4.b", "PATCH channel_id $T, a text channel, on $Second in voice")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"channel_id": {{text}} }""")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50024)
                    .Or("unknown channel", Expect.Status(404).Code(10003))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("refused with another code", Expect.Status(400))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error message", "message")
            .Observe("errors tree", "errors");
    }

    // 152.2b means something only after a mute that succeeded (2.b, read back by 2.c) and a departure (152.2a): without the departure, joining
    // $V1 is a move, which keeps the mute anyway. Both references are in its scope, so that it is inconclusive without them.
    private static void MuteSurvivesDeparture(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, Ref voice, Ref muted)
    {
        scenario
            .Step("152.2a", "UR-152, case 2: $Second, server muted by 2.b, leaves voice")
            .Human(
                $"with the account $Second, leave the voice channel (disconnect button)",
                HumanCompletion.Event(Voice(second).Where("channel_id", Json.Null)).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var leftIn)
            .ExpectDispatches(bot, window =>
                window.Scope(guild).InOrder(Voice(second).Where("channel_id", Json.Null).Observing("mute", "deaf"))
            );

        scenario
            .Step("152.2b", "UR-152, case 2: $Second joins $V1 again: still server muted")
            .Human(
                $"with the account $Second, join the voice channel probe-ur145-v1-… of $G1 again",
                HumanCompletion.Event(Voice(second)).By(HumanActor.Second).In(voice).On(bot)
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild, muted, leftIn)
                    .InOrder(Voice(second).Where("channel_id", Json.Is(voice)).Where("mute", Json.Is(true)))
                    .Or("comes back without the server mute", other =>
                        other.InOrder(Voice(second).Where("channel_id", Json.Is(voice)).Where("mute", Json.Is(false)))
                    )
            );
    }

    /// <summary>Step 5, then the return into voice that lets the cleanup work.</summary>
    private static void Restore(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, Ref voice, Ref joinedIn)
    {
        scenario
            .Step("5.a", "PATCH mute false on $Second in voice (order of the events)")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"mute": false}""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("mute", Json.Is(false))
                    .Or("refused", Expect.Status(403))
                    .Or("$Second is out of voice", Expect.Status(400).Code(40032))
            )
            .ExpectDispatches(bot, window => MuteEvents(window.Scope(guild), second, false));

        scenario
            .Step("5.b", "PATCH channel_id null: disconnect $Second")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/{second}")
            .Needs(joinedIn)
            .Json($$"""{"channel_id": null}""")
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403)).Or("$Second is out of voice", Expect.Status(400).Code(40032)))
            .ExpectDispatches(bot, window => VoiceOnly(window.Scope(guild), second, Json.Null));

        scenario
            .Step("5.c", "$Second joins $V1 once more, so that the cleanup can lift a mute left")
            .Human(
                $"with the account $Second, join the voice channel probe-ur145-v1-… of $G1 once more, and stay until the run ends",
                HumanCompletion.Event(Voice(second)).By(HumanActor.Second).In(voice).On(bot)
            )
            .ExpectDispatches(bot, window =>
                window.Scope(guild).InOrder(Voice(second).Where("channel_id", Json.Is(voice)).Observing("mute", "deaf"))
            );
    }

    private static RestExpectation NotConnected() =>
        Expect
            .Status(400)
            .Code(40032)
            .Or("accepted", Expect.Status(200))
            .Or("refused with another code", Expect.Status(400))
            .Or("refused for lack of a permission", Expect.Status(403));

    private static DispatchMatcher Voice(Ref user) => Dispatch.Named(VoiceUpdate).Where("user_id", Json.Is(user));

    private static DispatchMatcher Member(Ref user) => Dispatch.Named(MemberUpdate).Where("user.id", Json.Is(user));

    // GUILD_MEMBER_UPDATE then VOICE_STATE_UPDATE is what the fake sends for mute and deaf.
    private static void MuteEvents(DispatchWindowBuilder window, Ref user, bool mute) =>
        window
            .InOrder(Member(user).Where("mute", Json.Is(mute)), Voice(user).Where("mute", Json.Is(mute)))
            .Or("VOICE_STATE_UPDATE comes first", other =>
                other.InOrder(Voice(user).Where("mute", Json.Is(mute)), Member(user).Where("mute", Json.Is(mute)))
            )
            .Or("no GUILD_MEMBER_UPDATE", other => other.InOrder(Voice(user).Where("mute", Json.Is(mute))).Never(Member(user)))
            .Or("no VOICE_STATE_UPDATE", other => other.InOrder(Member(user).Where("mute", Json.Is(mute))).Never(Voice(user)));

    // A move or a disconnection alone: VOICE_STATE_UPDATE and no GUILD_MEMBER_UPDATE. Step 2.b shows the latter is received.
    private static void VoiceOnly(DispatchWindowBuilder window, Ref user, JsonExpectation channel) =>
        window
            .InOrder(Voice(user).Where("channel_id", channel))
            .Never(Member(user))
            .Or("a GUILD_MEMBER_UPDATE comes first", other => other.InOrder(Member(user), Voice(user).Where("channel_id", channel)))
            .Or("a GUILD_MEMBER_UPDATE comes after", other => other.InOrder(Voice(user).Where("channel_id", channel), Member(user)));
}
