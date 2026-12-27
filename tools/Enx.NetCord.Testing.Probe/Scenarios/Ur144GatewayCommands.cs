using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-144: the commands a bot sends on the Gateway (op 3, op 4 and op 8). They leave from raw connections of the bot, which read
/// what comes back. The only gestures are a join of <c>Users:Second</c> and a change of its status.
/// Expected, as the fake does it: a malformed <c>d</c> closes with 4001, a well formed command that cannot be served is ignored,
/// and a voice state ends with its channel or its session, not with a connection that resumes.
/// </summary>
internal sealed class Ur144GatewayCommands : IProbeScenario
{
    private const string Chunk = "GUILD_MEMBERS_CHUNK";
    private const string VoiceUpdate = "VOICE_STATE_UPDATE";
    private const string Nickname = "probe-ur144";

    // GUILDS, GUILDS | GUILD_MEMBERS, GUILDS | GUILD_VOICE_STATES, GUILDS | GUILD_PRESENCES.
    private const long GuildsOnly = 1;
    private const long WithMembers = 1 | 2;
    private const long WithVoice = 1 | 128;
    private const long WithPresences = 1 | 256;

    private static readonly TimeSpan NoAnswer = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan NoDeparture = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public string Id => "UR-144";

    /// <inheritdoc />
    public string Title => "Gateway commands of the bot: op 3, op 4, op 8";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var without = scenario.GuildWithoutBot("G2");
        var second = scenario.User("Second");
        var text = scenario.TempTextChannel(guild, "ur144", replaces: "T");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates | GatewayIntents.GuildPresences);
        var voiceStates = scenario.Gateway("voiceStates", GatewayIntents.Guilds | GatewayIntents.GuildVoiceStates);
        var noVoiceStates = scenario.Gateway("noVoiceStates", GatewayIntents.Guilds);

        DeclareCostsAndDeviations(scenario);

        scenario
            .Step("0.a", "guard: the bot has no nickname in $G1 (4 gives it one and removes it)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var unnamed)
            .Expect(Expect.Status(200).WithBody("nick", Json.Null).Or("the bot has a nickname", Expect.Status(200)));

        scenario
            .Step("0.b", "guard: $Second is in no voice channel (the join of 11 must be seen)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/voice-states/{second}")
            .Expect(Expect.Status(404).Code(10065).Or("$Second is in a voice channel", Expect.Status(200)))
            .Precondition("11");

        var first = VoiceChannel(scenario, guild, "0.c", "v1", "voiceOne");
        var other = VoiceChannel(scenario, guild, "0.d", "v2", "voiceTwo");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_VOICE_STATES, GUILD_PRESENCES)").Connect(bot);

        Malformed(scenario);
        MemberListWithoutIntent(scenario, guild);
        UnservedRequests(scenario, guild, without);
        Members(scenario, guild, second, unnamed);
        VoiceCommands(scenario, bot, guild, text, first);
        Sessions(scenario, guild, other);
        VoiceStatesOfGuildCreate(scenario, bot, voiceStates, noVoiceStates, guild, second, other);
        OwnPresence(scenario, bot, guild, second);

        scenario
            .Step("8.stage", "op 4 to a stage channel: suppress true")
            .NotAutomated("a stage channel needs a Community server, which the guild of the probe is not asked to be");
        scenario
            .Step("9.expel", "the bot in voice is expelled, then $Second in voice is expelled: departure before the member events")
            .NotAutomated("expelling an account loses its roles, and the bot cannot come back by itself");

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        // One IDENTIFY for each step that connects the bot or a raw connection with a new session.
        scenario.CostsOf(
            Cost.Quota("identify", 1, Ur039GatewaySession.IdentifyLimit),
            "0.connect",
            "1.a",
            "1.b",
            "1.c",
            "1.d",
            "2.a",
            "3.0",
            "3.c",
            "4.0",
            "7.0",
            "10.0",
            "10.a",
            "10.c",
            "11.b",
            "11.c",
            "12"
        );
        scenario.Costs(
            Cost.Note(
                "before the run: $Second is in no voice channel and Online, $Operator is in no voice channel; neither account changes state (voice, status, membership) other than by the gestures asked; the bot has no nickname in $G1, has VIEW_CHANNEL, CONNECT, CHANGE_NICKNAME and MANAGE_CHANNELS; Server Members and Presence intents enabled; $G2 is a guild without the bot"
            ),
            Cost.Note(
                "select 0 with any part (--steps 0,4): it holds the channels and the connection of the bot; 9.a also needs 7.0 and 7.c"
            )
        );
        scenario.UndoPreparationByHand("set back the status you want on $Second (12.w asks for Do Not Disturb)");
        scenario.Deviation("the commands leave from raw connections of the bot, one per part, which read the events that answer them");
        scenario.Deviation("3: the other shard is shard 0 of 2 asking for a configured guild of shard 1; without one, 3.c is inconclusive");
        scenario.Deviation("4: the prefix is read on a nickname given to the bot, asked in another case");
        scenario.Deviation("4 and 5: the limits of 100 members and of 100 user_ids are not checked: the guild and Users:* are too small");
        scenario.Deviation("6: the order of members by ID is not judged: the analysis reads it in the frame of 6");
        scenario.Deviation("7: \"ignored\" is no VOICE_STATE_UPDATE within 5 s; 7.c shows that the connection receives them");
        scenario.Deviation(
            "10: the second session of the point is a raw connection (observer); a departure that does not come leaves 10.b inconclusive"
        );
        scenario.Deviation(
            "the bot never opens a voice connection: if Discord ends its voice state by itself, the departures of 9, 10 and 11 are not those of the point"
        );
        scenario.Deviation(
            "the voice states, members and presences of the other accounts of $G1 are left out of the frames (MP-01P); the field filtered of a frame counts them"
        );
    }

    private static Ref VoiceChannel(ScenarioBuilder scenario, Ref guild, string number, string suffix, string name)
    {
        scenario
            .Step(number, $"create the temporary voice channel probe-ur144-{suffix}")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json(
                ProbeJson.FromLiteral(
                    new System.Text.Json.Nodes.JsonObject { ["name"] = $"probe-ur144-{suffix}-<run>", ["type"] = 2 }.ToJsonString()
                )
            )
            .Capture("id", out var channel, name)
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));
        return channel;
    }

    /// <summary>Step 1: a <c>d</c> that is not what the command takes.</summary>
    private static void Malformed(ScenarioBuilder scenario)
    {
        foreach (var (letter, op) in new[] { ("a", 3), ("b", 4), ("c", 8) })
        {
            var connection = scenario.RawGateway("bad" + op.ToString(System.Globalization.CultureInfo.InvariantCulture));
            scenario
                .Step("1." + letter, $"op {op} with an empty d")
                .Raw(connection, e =>
                    e.Open()
                        .ExpectOp(10)
                        .Send(Frames.Identify(TokenKind.Bot, GuildsOnly))
                        .ExpectDispatch("READY")
                        .Send(Frames.Op(op, "{}"))
                        .Send(Frames.Heartbeat(null))
                        .Expect(
                            Frame.Close(4001).Or("ignored: the connection stays open", Frame.Op(11)).Or("closing 4002", Frame.Close(4002))
                        )
                );
        }

        var presence = scenario.RawGateway("badPresence");
        scenario
            .Step("1.d", "IDENTIFY with presence: {}")
            .Raw(presence, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, GuildsOnly).With("presence", "{}"))
                    .Expect(Frame.Close(4001).Or("accepted: READY", Frame.Dispatch("READY")).Or("closing 4002", Frame.Close(4002)))
            );
    }

    /// <summary>Step 2: the member list without <c>GUILD_MEMBERS</c>.</summary>
    private static void MemberListWithoutIntent(ScenarioBuilder scenario, Ref guild)
    {
        var plain = scenario.RawGateway("plain");
        scenario
            .Step("2.a", "op 8, query empty and limit 0, without GUILD_MEMBERS: no answer")
            .Raw(plain, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, GuildsOnly))
                    .ExpectDispatch("READY")
                    .Send(Frames.Targeting(8, $$"""{"guild_id": {{guild}}, "query": "", "limit": 0}"""))
                    .Expect(Frame.NoDispatch(Chunk, NoAnswer))
            );
        scenario
            .Step("2.b", "op 8, query empty and limit 5, without GUILD_MEMBERS: no answer, and the connection stays open")
            .Raw(plain, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{guild}}, "query": "", "limit": 5}"""))
                    .Expect(Frame.NoDispatch(Chunk, NoAnswer))
                    .Send(Frames.Heartbeat(null))
                    .ExpectOp(11)
                    .CloseClient()
            );
    }

    /// <summary>Step 3: a guild that cannot be asked.</summary>
    private static void UnservedRequests(ScenarioBuilder scenario, Ref guild, Ref without)
    {
        var unserved = scenario.RawGateway("unserved");
        scenario
            .Step("3.0", "identify the connection of 3.a and 3.b (GUILDS, GUILD_MEMBERS)")
            .Raw(unserved, e => e.Open().ExpectOp(10).Send(Frames.Identify(TokenKind.Bot, WithMembers)).ExpectDispatch("READY"));
        scenario
            .Step("3.a", "op 8 to a guild that does not exist: no answer")
            .Raw(unserved, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{scenario.Unknown}}, "query": "", "limit": 1}"""))
                    .Expect(Frame.NoDispatch(Chunk, NoAnswer))
            );
        scenario
            .Step("3.b", "op 8 to $G2, a guild without the bot: no answer")
            .Raw(unserved, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{without}}, "query": "", "limit": 1}"""))
                    .Expect(Frame.NoDispatch(Chunk, NoAnswer))
            );

        var elsewhere = scenario.RawGateway("elsewhere");
        var onShardOne = scenario.GuildOnShard(1, 2);
        scenario
            .Step("3.c", "op 8, on shard 0 of 2, to a guild of shard 1: no answer")
            .Raw(elsewhere, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, WithMembers, (0, 2)))
                    .ExpectDispatch("READY")
                    .Send(Frames.Targeting(8, $$"""{"guild_id": {{onShardOne}}, "query": "", "limit": 1}"""))
                    .Expect(Frame.NoDispatch(Chunk, NoAnswer))
                    .CloseClient()
            );
    }

    /// <summary>Steps 4 to 6: by prefix, by IDs, and the shape of the answer.</summary>
    private static void Members(ScenarioBuilder scenario, Ref guild, Ref second, Ref unnamed)
    {
        var members = scenario.RawGateway("members");
        scenario
            .Step("4.0", "identify the connection of 4, 5 and 6 (GUILDS, GUILD_MEMBERS)")
            .Raw(members, e => e.Open().ExpectOp(10).Send(Frames.Identify(TokenKind.Bot, WithMembers)).ExpectDispatch("READY"));

        scenario
            .Step("4.a", $"give the bot the nickname {Nickname}")
            .Rest(HttpMethod.Patch, $"/guilds/{guild}/members/@me")
            .Needs(unnamed)
            .Json($$"""{"nick": "probe-ur144"}""")
            .Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/@me", $$"""{"nick": null}""")
            .CaptureIfMatched("user.id", out var named)
            .Expect(Expect.Status(200).WithBody("nick", Json.Is(Nickname)).Or("refused", Expect.Status(403)));

        scenario
            .Step("4.b", "op 8 by prefix, in another case than the nickname")
            .Needs(named)
            .Raw(members, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{guild}}, "query": "PROBE-UR144", "limit": 10}"""))
                    .Expect(
                        Frame
                            .Dispatch(Chunk)
                            .Where("d.members[0].user.id", Json.Is(scenario.Bot))
                            .Where("d.members[1]", Json.Absent)
                            .Or("the case counts: nobody", Frame.Dispatch(Chunk).Where("d.members[0]", Json.Absent))
                    )
            );

        scenario
            .Step("4.c", "op 8 by a prefix nobody has: one empty chunk")
            .Raw(members, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{guild}}, "query": "probe-nobody-ur144", "limit": 10}"""))
                    .Expect(
                        Frame
                            .Dispatch(Chunk)
                            .Where("d.members", Json.Present)
                            .Where("d.members[0]", Json.Absent)
                            .Where("d.chunk_count", Json.Is(1))
                    )
            );

        scenario
            .Step("4.wait", "wait before asking for all the members again")
            .Wait(TimeSpan.FromSeconds(30), "Discord admits one request for all the members per guild every 30 s, and 2.a made one");

        scenario
            .Step("4.d", "op 8, query empty and limit 0, with GUILD_MEMBERS: the members")
            .Raw(members, e =>
                e.Send(Frames.Targeting(8, $$"""{"guild_id": {{guild}}, "query": "", "limit": 0}"""))
                    .Expect(Frame.Dispatch(Chunk).Where("d.members[0]", Json.Present))
            );

        scenario
            .Step("5", "op 8 with a query nobody matches and user_ids: user_ids wins")
            .Raw(members, e =>
                e.Send(
                        Frames.Targeting(
                            8,
                            $$"""{"guild_id": {{guild}}, "query": "probe-nobody-ur144", "limit": 1, "user_ids": [{{second}}]}"""
                        )
                    )
                    .Expect(
                        Frame
                            .Dispatch(Chunk)
                            .Where("d.members[0].user.id", Json.Is(second))
                            .Where("d.not_found", Json.Absent)
                            .Or("the query wins: nobody", Frame.Dispatch(Chunk).Where("d.members[0]", Json.Absent))
                    )
            );

        scenario
            .Step("6", "op 8 by IDs, one of them unknown: the shape of the answer")
            .Raw(members, e =>
                e.Send(
                        Frames.Targeting(
                            8,
                            $$"""{"guild_id": {{guild}}, "user_ids": [{{second}}, {{scenario.Bot}}, {{scenario.Unknown}}]}"""
                        )
                    )
                    .Expect(
                        Frame
                            .Dispatch(Chunk)
                            .Where("d.members[1]", Json.Present)
                            .Where("d.members[2]", Json.Absent)
                            .Where("d.not_found[0]", Json.Is(scenario.Unknown))
                            .Where("d.not_found[1]", Json.Absent)
                    )
            );
    }

    /// <summary>Steps 7, 8 and 9: op 4, then the deletion of the channel the bot is in.</summary>
    private static void VoiceCommands(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref text, Ref voice)
    {
        var connection = scenario.RawGateway("voice");
        Ref session = null!;
        // The guild of the join of 7.c: without it, the silence of 7.d and a departure missing at 9.a would mean nothing.
        Ref inVoice = null!;
        scenario
            .Step("7.0", "identify the connection of 7 (GUILDS, GUILD_VOICE_STATES)")
            .Raw(connection, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, WithVoice))
                    .ExpectDispatch("READY")
                    .Capture("d.session_id", out session)
            );

        scenario
            .Step("7.a", "op 4 to the text channel: ignored")
            .Raw(connection, e =>
                e.Send(Join(guild, text)).Expect(Frame.NoDispatch(VoiceUpdate, NoAnswer)).Send(Frames.Heartbeat(null)).ExpectOp(11)
            );

        scenario
            .Step("7.b", "op 4 to a channel that does not exist: ignored")
            .Raw(connection, e =>
                e.Send(Join(guild, scenario.Unknown))
                    .Expect(Frame.NoDispatch(VoiceUpdate, NoAnswer))
                    .Send(Frames.Heartbeat(null))
                    .ExpectOp(11)
            );

        scenario
            .Step("7.c", "op 4 to the voice channel: the session_id of the connection that asked (UR-144, 8)")
            .Raw(connection, e =>
            {
                var joined = Joined(scenario.Bot, voice);
                e.Send(Join(guild, voice))
                    .Expect(joined.Where("d.session_id", Json.Is(session)).Where("d.suppress", Json.Is(false)).Or("another state", joined))
                    .Capture("d.guild_id", out inVoice);
            });

        scenario
            .Step("7.d", "op 4 to the same voice channel again: no second event")
            .Needs(inVoice)
            .Raw(connection, e => e.Send(Join(guild, voice)).Expect(Frame.NoDispatch(VoiceUpdate, NoAnswer)));

        scenario
            .Step("9.a", "delete the voice channel the bot is in: CHANNEL_DELETE, then its departure")
            .Rest(HttpMethod.Delete, $"/channels/{voice}")
            .Needs(inVoice)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
            {
                var deleted = Dispatch.Named("CHANNEL_DELETE").Where("id", Json.Is(voice));
                var left = Dispatch.Named(VoiceUpdate).Where("user_id", Json.Is(scenario.Bot)).Where("channel_id", Json.Null);
                window
                    .Scope(guild, session)
                    .InOrder(deleted, left)
                    .Or("the departure comes first", other => other.InOrder(left, deleted))
                    .Or("no departure", other => other.InOrder(deleted).Never(left));
            });
    }

    /// <summary>Step 10: the end of a session and a resumed connection, read by a second session.</summary>
    private static void Sessions(ScenarioBuilder scenario, Ref guild, Ref voice)
    {
        var joined = Joined(scenario.Bot, voice);
        var left = Frame.Dispatch(VoiceUpdate).Where("d.user_id", Json.Is(scenario.Bot)).Where("d.channel_id", Json.Null);

        var observer = scenario.RawGateway("observer");
        scenario
            .Step("10.0", "identify the second session (GUILDS, GUILD_VOICE_STATES)")
            .Raw(observer, e => e.Open().ExpectOp(10).Send(Frames.Identify(TokenKind.Bot, WithVoice)).ExpectDispatch("READY"));

        var closing = scenario.RawGateway("closing");
        scenario
            .Step("10.a", "the bot joins voice, then closes that connection with 1000")
            .Raw(closing, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, WithVoice))
                    .ExpectDispatch("READY")
                    .Send(Join(guild, voice))
                    .Expect(joined)
                    .CloseClient()
            );
        scenario.Step("10.b", "the second session: the join, then the departure").Raw(observer, e => e.Expect(joined).Expect(left));

        var cut = scenario.RawGateway("cut");
        Ref session = null!;
        scenario
            .Step("10.c", "the bot joins voice, then that connection is cut")
            .Raw(cut, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, WithVoice))
                    .ExpectDispatch("READY")
                    .Capture("d.session_id", out session)
                    .Send(Join(guild, voice))
                    .Expect(joined)
                    .Abort()
            );
        // Seen by the observer: without it, 10.f would read a silence about a voice state that may never have been there.
        Ref stillIn = null!;
        scenario
            .Step("10.d", "the second session: the join, and no departure at the cut")
            .Raw(observer, e => e.Expect(joined).Capture("d.guild_id", out stillIn).Expect(Frame.NoDispatch(VoiceUpdate, NoDeparture)));

        var resumed = scenario.RawGateway("resumed");
        scenario
            .Step("10.e", "RESUME the cut session")
            .Raw(resumed, e =>
                e.Open().ExpectOp(10).Send(Frames.Resume(TokenKind.Bot, session, SeqSpec.LastOf(cut))).ExpectDispatch("RESUMED")
            );
        scenario
            .Step("10.f", "the second session: no departure after the RESUME")
            .Needs(stillIn)
            .Raw(observer, e => e.Expect(Frame.NoDispatch(VoiceUpdate, NoDeparture)));

        scenario
            .Step("10.g", "the resumed connection leaves voice (op 4, channel_id null)")
            .Raw(resumed, e =>
                e.Send(Frames.Targeting(4, $$"""{"guild_id": {{guild}}, "channel_id": null, "self_mute": false, "self_deaf": false}"""))
                    .Expect(left)
            );
        scenario.Step("10.h", "the second session: the departure asked by the resumed connection").Raw(observer, e => e.Expect(left));
    }

    /// <summary>Step 11: <c>voice_states</c> of <c>GUILD_CREATE</c>, with and without the intent.</summary>
    private static void VoiceStatesOfGuildCreate(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        GatewayHandle voiceStates,
        GatewayHandle noVoiceStates,
        Ref guild,
        Ref second,
        Ref voice
    )
    {
        var secondVoice = Dispatch.Named(VoiceUpdate).Where("user_id", Json.Is(second));
        scenario
            .Step("11.a", "$Second joins $V2")
            .Human(
                $"with the account $Second, join the voice channel probe-ur144-v2-… of $G1, and stay until the run ends",
                HumanCompletion.Event(secondVoice).By(HumanActor.Second).In(voice).On(bot)
            )
            .Capture("guild_id", out var joinedIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(secondVoice.Where("channel_id", Json.Is(voice))));

        foreach (var (number, handle, title) in new[] { ("11.b", voiceStates, "with"), ("11.c", noVoiceStates, "without") })
        {
            scenario
                .Step(number, $"connect {title} GUILD_VOICE_STATES: voice_states of GUILD_CREATE, without member")
                .Connect(handle)
                .ExpectDispatches(handle, window =>
                {
                    var created = Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(guild));
                    window
                        .Scope(guild, joinedIn)
                        .InOrder(created.Where("voice_states[0].user_id", Json.Is(second)).Where("voice_states[0].member", Json.Absent))
                        .Or("a voice state carries member", other => other.InOrder(created.Where("voice_states[0].member", Json.Present)))
                        .Or("no voice state", other => other.InOrder(created.Where("voice_states[0]", Json.Absent)));
                });
        }

        scenario.Step("11.d", "close the connection with GUILD_VOICE_STATES").Disconnect(voiceStates);
        scenario.Step("11.e", "close the connection without GUILD_VOICE_STATES").Disconnect(noVoiceStates);
    }

    /// <summary>Step 12: the presence a bot sets is not dispatched to itself.</summary>
    private static void OwnPresence(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second)
    {
        var changed = Dispatch.Named("PRESENCE_UPDATE").Where("user.id", Json.Is(second));
        scenario
            .Step("12.w", "control: a PRESENCE_UPDATE of $Second is received")
            .Human(
                $"with the account $Second (Online now), set the status to Do Not Disturb",
                HumanCompletion.Event(changed.Where("status", Json.Is("dnd"))).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var dndIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(changed));

        var presence = scenario.RawGateway("presence");
        scenario
            .Step("12", "op 3 with GUILD_PRESENCES: no PRESENCE_UPDATE of the bot")
            .Needs(dndIn)
            .Raw(presence, e =>
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, WithPresences))
                    .ExpectDispatch("READY")
                    .Send(Frames.Op(3, """{"since":null,"activities":[],"status":"dnd","afk":false}"""))
                    .Expect(Frame.NoDispatch("PRESENCE_UPDATE", NoDeparture))
                    .Send(Frames.Heartbeat(null))
                    .ExpectOp(11)
            );
    }

    private static TargetingFrame Join(Ref guild, Ref channel) =>
        Frames.Targeting(4, $$"""{"guild_id": {{guild}}, "channel_id": {{channel}}, "self_mute": false, "self_deaf": false}""");

    private static FrameExpectation Joined(Ref bot, Ref channel) =>
        Frame.Dispatch(VoiceUpdate).Where("d.user_id", Json.Is(bot)).Where("d.channel_id", Json.Is(channel));
}
