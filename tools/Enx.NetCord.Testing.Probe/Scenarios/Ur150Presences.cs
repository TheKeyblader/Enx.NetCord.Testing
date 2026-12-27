using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-150: the shape of <c>PRESENCE_UPDATE</c>, of the <c>presences</c> of <c>GUILD_CREATE</c> and the members listed without
/// <c>GUILD_PRESENCES</c>; with UR-151: the departure and the arrival of a member who is online, and
/// <c>approximate_presence_count</c>. Every status, voice and membership change is a gesture of <c>Users:Second</c>. No step
/// records <c>activities</c>: a game or a song would be copied into the summary.
/// </summary>
internal sealed class Ur150Presences : IProbeScenario
{
    private const string PresenceUpdate = "PRESENCE_UPDATE";

    /// <inheritdoc />
    public string Id => "UR-150";

    /// <inheritdoc />
    public string Title => "Presences: PRESENCE_UPDATE and presences (with UR-151, departure and arrival of an online member)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        const GatewayIntents Presences = GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildPresences;
        var bot = scenario.Gateway("bot", Presences | GatewayIntents.GuildVoiceStates);
        var offline = scenario.Gateway("offline", Presences);
        var online = scenario.Gateway("online", Presences);
        var plain = scenario.Gateway("plain", GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildVoiceStates);

        DeclareCostsAndDeviations(scenario);
        var undos = DeclareUndos(scenario);

        UrKnownMembers.Require(scenario, "0.g1", "guard: $Second is a member of $G1", guild, second);
        UrKnownMembers.Require(
            scenario,
            "0.g2",
            "guard: $Operator is a member of $G1 (4.b needs a known member who is not in voice)",
            guild,
            operatorUser
        );

        scenario
            .Step("0.a", "guard: $Second is in no voice channel (the join of 4.a must be seen)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/voice-states/{second}")
            .Expect(Expect.Status(404).Code(10065).Or("$Second is in a voice channel", Expect.Status(200)))
            .Precondition();

        scenario
            .Step("0.b", "create the temporary voice channel probe-ur150-voice")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur150-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS, GUILD_PRESENCES, GUILD_VOICE_STATES)").Connect(bot);

        var offlineIn = Updates(scenario, bot, guild, second, undos.CustomStatus);
        var onlineIn = GuildCreatePresences(scenario, bot, offline, online, guild, second, offlineIn);

        ChunkPresences(scenario, guild, second, onlineIn);
        MembersWithoutPresences(scenario, bot, plain, guild, second, voice);
        DepartureAndArrival(scenario, bot, guild, second, undos.Departure, undos.Membership);

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.CostsOf(
            Cost.Destructive(
                "151.3 asks $Second to LEAVE $G1: the roles and the nickname of $Second are lost and not given back; 151.1 rejoins with an invite link prepared BEFORE the run; if the run stops between them, rejoin by hand"
            ),
            "151.3"
        );
        scenario.Costs(
            Cost.Note(
                "before the run: $Operator AND $Second are Invisible, $Operator is in no voice channel; $Second has no custom status, runs no game and no music (activities go to the journal), is in no voice channel, does not own $G1 and has an invite link to it; Server Members and Presence intents enabled; bot has MANAGE_CHANNELS"
            ),
            Cost.Note(
                "select 0 with 1, 4 or 151 (--steps 0,151): it holds the preconditions and the connection of the bot; step 2 also needs step 1 (--steps 0,1,2), as 2.a reads the state 1.c leaves, and step 3 needs step 2 (--steps 0,1,2,3)"
            )
        );
        scenario.Deviation(
            "the presences, voice states and members of the other accounts of $G1 are left out of the frames (MP-01P): the indexes and counts of 2.a, 2.c and 4.b are those of the bot, $Operator and $Second; the field filtered of a frame counts what was left out"
        );
        scenario.Deviation(
            "151.2b and 151.3b expect 1 and 0 with no other member of $G1 online; else the analysis subtracts the presences left out of the GUILD_CREATE of 0.connect"
        );
        scenario.Deviation("1.b: the activity the point asks to start is a custom status with the text probe");
        scenario.Deviation("3: the op 8 is sent on a raw connection of its own, with the guild_id read at the gesture 2.b");
        scenario.Deviation(
            "2: \"reconnect the bot\" is a second and a third connection (offline, online) while the first one stays, to read the gestures"
        );
        scenario.Deviation(
            "4: the connection without GUILD_PRESENCES keeps GUILD_MEMBERS and GUILD_VOICE_STATES; members are counted, not searched by ID"
        );
        scenario.Deviation(
            "151: $Second starts in $G1, so the departure (151.3) comes before the arrival (151.1); 151.w is added: it shows that the connection receives a PRESENCE_UPDATE of $Second before the silences"
        );
        scenario.Deviation("151.2: the count is read after 30 s, as approximate counts may be cached; $Operator is Invisible");
        scenario.Deviation("151.3b is added: the same count while $Second is out of $G1 tells whether 1 in 151.2b is $Second or the bot");
    }

    private static (ManualUndo Departure, ManualUndo Membership, ManualUndo CustomStatus) DeclareUndos(ScenarioBuilder scenario)
    {
        var departure = scenario.UndoByHand("$Second may be out of $G1 (151.3): join again with the invite link", first: true);
        // Coming back does not give them: nothing in the run removes this one.
        var membership = scenario.UndoByHand("give $Second its roles and nickname back in $G1 (lost if it left at 151.3)", first: true);
        var customStatus = scenario.UndoByHand("remove the custom status probe of $Second");
        scenario.UndoPreparationByHand(
            "set back the status you want on $Operator and $Second (both Invisible before the run; the run asks $Second for Online and Do Not Disturb)"
        );
        scenario.UndoPreparationByHand("revoke the invite link to $G1 if it should not stay");
        return (departure, membership, customStatus);
    }

    /// <summary>Step 1: online, an activity, offline.</summary>
    private static Ref Updates(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref second, ManualUndo customStatus)
    {
        scenario
            .Step("1.a", "UR-150 (1): $Second goes online")
            .Human(
                $"with the account $Second (Invisible now), set the status to Online",
                HumanCompletion.Event(Presence(second, "online")).By(HumanActor.Second).On(bot)
            )
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        Presence(second, "online")
                            .Where("guild_id", Json.Is(guild))
                            .Where("user.username", Json.Absent)
                            .Where("client_status", Json.Present)
                            .Where("activities", Json.Present)
                            .Observing("client_status")
                    )
                    .Or("user holds more than the id", other =>
                        other.InOrder(Presence(second, "online").Where("user.username", Json.Present))
                    )
                    .Or("activities is absent", other => other.InOrder(Presence(second, "online").Where("activities", Json.Absent)))
                    .Or("client_status is absent", other => other.InOrder(Presence(second, "online").Where("client_status", Json.Absent)))
            );

        scenario
            .Step("1.b", "UR-150 (1): $Second starts an activity (a custom status)")
            .Human(
                $"with the account $Second, set a custom status with the text probe",
                HumanCompletion.Event(Presence(second, "online").Where("activities[0]", Json.Present)).By(HumanActor.Second).On(bot)
            )
            .Leaves(customStatus)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Presence(second, "online").Where("activities[0].type", Json.Is(4)).Where("user.username", Json.Absent))
                    .Or("the first activity is not the custom status", other =>
                        other.InOrder(Presence(second, "online").Where("activities[0]", Json.Present))
                    )
            );

        scenario
            .Step("1.c", "UR-150 (1): $Second goes offline (Invisible)")
            .Human(
                $"with the account $Second, set the status to Invisible",
                HumanCompletion.Event(Presence(second, "offline")).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var offlineIn)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(
                        Presence(second, "offline")
                            .Where("user.username", Json.Absent)
                            .Where("client_status", Json.Present)
                            .Where("client_status.desktop", Json.Absent)
                            .Where("client_status.mobile", Json.Absent)
                            .Where("client_status.web", Json.Absent)
                            .Where("activities", Json.Present)
                            .Where("activities[0]", Json.Absent)
                            .Observing("client_status")
                    )
                    .Or("client_status is absent when offline", other =>
                        other.InOrder(Presence(second, "offline").Where("client_status", Json.Absent))
                    )
                    .Or("activities is absent when offline", other =>
                        other.InOrder(Presence(second, "offline").Where("activities", Json.Absent))
                    )
                    .Or("an activity is kept when offline", other =>
                        other.InOrder(Presence(second, "offline").Where("activities[0]", Json.Present))
                    )
            );

        return offlineIn;
    }

    /// <summary>Step 2: the presences of <c>GUILD_CREATE</c>, the member offline then online.</summary>
    private static Ref GuildCreatePresences(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        GatewayHandle offline,
        GatewayHandle online,
        Ref guild,
        Ref second,
        Ref offlineIn
    )
    {
        scenario
            .Step("2.a", "UR-150 (2): connect again, $Second offline: presences of GUILD_CREATE")
            .Connect(offline)
            .ExpectDispatches(offline, window =>
                window
                    .Scope(guild, offlineIn)
                    .InOrder(Created(guild).Where("presences", Json.Present).Where("presences[0]", Json.Absent))
                    .Or("an offline member is listed", other =>
                        other.InOrder(Created(guild).Where("presences[0].user.id", Json.Is(second)))
                    )
                    .Or("the bot is listed", other => other.InOrder(Created(guild).Where("presences[0].user.id", Json.Is(scenario.Bot))))
                    .Or("presences is absent", other => other.InOrder(Created(guild).Where("presences", Json.Absent)))
            );

        scenario
            .Step("2.b", "UR-150 (2): $Second goes online again")
            .Human(
                $"with the account $Second, set the status to Online",
                HumanCompletion.Event(Presence(second, "online")).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var onlineIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Presence(second, "online")));

        scenario
            .Step("2.c", "UR-150 (2): connect again, $Second online: presences of GUILD_CREATE")
            .Connect(online)
            .ExpectDispatches(online, window =>
                window
                    .Scope(guild, onlineIn)
                    .InOrder(
                        Listed(guild, second)
                            .Where("presences[0].guild_id", Json.Absent)
                            .Where("presences[0].user.username", Json.Absent)
                            .Where("presences[0].client_status", Json.Present)
                            .Where("presences[0].activities", Json.Present)
                            .Where("presences[1]", Json.Absent)
                    )
                    .Or("presences carry guild_id", other =>
                        other.InOrder(Listed(guild, second).Where("presences[0].guild_id", Json.Present))
                    )
                    .Or("the bot is listed first", other =>
                        other.InOrder(Listed(guild, scenario.Bot).Where("presences[1].user.id", Json.Is(second)))
                    )
                    .Or("the bot is listed after", other =>
                        other.InOrder(Listed(guild, second).Where("presences[1].user.id", Json.Is(scenario.Bot)))
                    )
                    .Or("$Second is not listed", other => other.InOrder(Created(guild).Where("presences[0]", Json.Absent)))
            );

        scenario.Step("2.d", "close the offline connection").Disconnect(offline);
        scenario.Step("2.e", "close the online connection").Disconnect(online);
        return onlineIn;
    }

    /// <summary>Step 3: the <c>presences</c> of <c>GUILD_MEMBERS_CHUNK</c>, the member online. The guild is the one 2.b was read in.</summary>
    private static void ChunkPresences(ScenarioBuilder scenario, Ref guild, Ref second, Ref onlineIn)
    {
        // GUILDS | GUILD_MEMBERS | GUILD_PRESENCES.
        var members = scenario.RawGateway("members");
        scenario
            .Step("3", "UR-150 (3): op 8 with presences: true, $Second online: presences of GUILD_MEMBERS_CHUNK")
            .Raw(members, e =>
            {
                var chunk = Frame.Dispatch("GUILD_MEMBERS_CHUNK");
                var listed = chunk.Where("d.presences[0].user.id", Json.Is(second));
                e.Open()
                    .ExpectOp(10)
                    .Send(Frames.Identify(TokenKind.Bot, 1 | 2 | 256))
                    .ExpectDispatch("READY")
                    .Send(Frames.Targeting(8, $$"""{"guild_id": {{onlineIn}}, "query": "", "limit": 0, "presences": true}"""))
                    .Expect(
                        listed
                            .Where("d.presences[0].guild_id", Json.Absent)
                            .Where("d.presences[0].user.username", Json.Absent)
                            .Where("d.presences[0].client_status", Json.Present)
                            .Where("d.presences[0].activities", Json.Present)
                            .Where("d.presences[1]", Json.Absent)
                            .Or("presences carry guild_id", listed.Where("d.presences[0].guild_id", Json.Present))
                            .Or("the bot is listed first", chunk.Where("d.presences[0].user.id", Json.Is(scenario.Bot)))
                            .Or("the bot is listed after", listed.Where("d.presences[1].user.id", Json.Is(scenario.Bot)))
                            .Or("presences is absent", chunk.Where("d.presences", Json.Absent))
                            .Or("$Second is not listed", chunk.Where("d.presences[0]", Json.Absent))
                    )
                    .CloseClient();
            })
            .Needs(onlineIn);
    }

    /// <summary>Step 4: the members of <c>GUILD_CREATE</c> without <c>GUILD_PRESENCES</c>, a member in voice.</summary>
    private static void MembersWithoutPresences(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        GatewayHandle plain,
        Ref guild,
        Ref second,
        Ref voice
    )
    {
        scenario
            .Step("4.a", "UR-150 (4): $Second joins the voice channel")
            .Human(
                $"with the account $Second, join the voice channel probe-ur150-voice-… of $G1",
                HumanCompletion.Event(Voice(second)).By(HumanActor.Second).In(voice).On(bot)
            )
            .Capture("guild_id", out var voiceIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Voice(second).Where("channel_id", Json.Is(voice))));

        scenario
            .Step("4.b", "UR-150 (4): connect without GUILD_PRESENCES: members of GUILD_CREATE")
            .Connect(plain)
            .ExpectDispatches(plain, window =>
                window
                    .Scope(guild, voiceIn)
                    .InOrder(
                        Created(guild)
                            .Where("members[1]", Json.Present)
                            .Where("members[2]", Json.Absent)
                            .Observing("members[0].user.id", "members[1].user.id")
                    )
                    .Or("every member is listed", other => other.InOrder(Created(guild).Where("members[2]", Json.Present)))
                    .Or("a single member is listed", other =>
                        other.InOrder(Created(guild).Where("members[1]", Json.Absent).Observing("members[0].user.id"))
                    )
            );

        scenario.Step("4.c", "close the connection without GUILD_PRESENCES").Disconnect(plain);

        scenario
            .Step("4.d", "$Second leaves the voice channel")
            .Human(
                $"with the account $Second, leave the voice channel (disconnect button)",
                HumanCompletion.Event(Voice(second).Where("channel_id", Json.Null)).By(HumanActor.Second).On(bot)
            )
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Voice(second).Where("channel_id", Json.Null)));
    }

    /// <summary>UR-151: the departure and the arrival of an online member, then the counts.</summary>
    private static void DepartureAndArrival(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref second,
        ManualUndo departure,
        ManualUndo membership
    )
    {
        scenario
            .Step("151.w", "UR-151, control: a PRESENCE_UPDATE of $Second is received")
            .Human(
                $"with the account $Second, set the status to Do Not Disturb",
                HumanCompletion.Event(Presence(second, "dnd")).By(HumanActor.Second).On(bot)
            )
            .Capture("guild_id", out var dndIn)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Presence(second, "dnd")));

        scenario
            .Step("151.3", "UR-151 (3): $Second, online, leaves $G1")
            .Human(
                $"with the account $Second, leave the server $G1 (server menu, Leave Server); keep the invite link to come back",
                HumanCompletion.Event(Member("GUILD_MEMBER_REMOVE", second)).By(HumanActor.Second).On(bot)
            )
            .Leaves(departure, membership)
            .Capture("guild_id", out var leftIn)
            .ExpectDispatches(bot, window => Alone(window.Scope(guild, dndIn), Member("GUILD_MEMBER_REMOVE", second), second));

        scenario
            .Step("151.3a", "wait before reading the approximate counts")
            .Wait(TimeSpan.FromSeconds(30), "the approximate counts may be cached");

        scenario
            .Step("151.3b", "UR-151 (2), control: approximate_presence_count, $Second gone and $Operator invisible")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Needs(dndIn, leftIn)
            .Query("with_counts", "true")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("approximate_presence_count", Json.Is(0))
                    .Or(
                        "one: the bot is counted, or $Operator is not invisible",
                        Expect.Status(200).WithBody("approximate_presence_count", Json.Is(1))
                    )
            )
            .Observe("approximate_presence_count", "approximate_presence_count")
            .Observe("approximate_member_count", "approximate_member_count");

        scenario
            .Step("151.1", "UR-151 (1): $Second, online, joins $G1 again")
            .Human(
                $"with the account $Second, still Do Not Disturb, join $G1 again with the invite link",
                HumanCompletion.Event(Member("GUILD_MEMBER_ADD", second)).By(HumanActor.Second).On(bot)
            )
            .Undoes(departure)
            .Capture("guild_id", out var rejoinedIn)
            .ExpectDispatches(bot, window => Alone(window.Scope(guild, dndIn), Member("GUILD_MEMBER_ADD", second), second));

        scenario
            .Step("151.2a", "wait before reading the approximate counts")
            .Wait(TimeSpan.FromSeconds(30), "the approximate counts may be cached");

        scenario
            .Step("151.2b", "UR-151 (2): approximate_presence_count, $Second online and $Operator invisible")
            .Rest(HttpMethod.Get, $"/guilds/{guild}")
            .Needs(dndIn, rejoinedIn)
            .Query("with_counts", "true")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("approximate_presence_count", Json.Is(1))
                    .Or(
                        "two: the bot is counted, or $Operator is not invisible",
                        Expect.Status(200).WithBody("approximate_presence_count", Json.Is(2))
                    )
                    .Or("none is counted", Expect.Status(200).WithBody("approximate_presence_count", Json.Is(0)))
            )
            .Observe("approximate_presence_count", "approximate_presence_count")
            .Observe("approximate_member_count", "approximate_member_count");
    }

    // The member event alone, judged after 10 s of silence: step 151.w shows that a PRESENCE_UPDATE of $Second is received.
    private static void Alone(DispatchWindowBuilder window, DispatchMatcher member, Ref second)
    {
        var presence = Dispatch.Named(PresenceUpdate).Where("user.id", Json.Is(second));
        window
            .Window(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20))
            .InOrder(member)
            .Never(presence)
            .Or("a PRESENCE_UPDATE comes before", other => other.InOrder(presence, member))
            .Or("a PRESENCE_UPDATE comes after", other => other.InOrder(member, presence));
    }

    private static DispatchMatcher Presence(Ref user, string status) =>
        Dispatch.Named(PresenceUpdate).Where("user.id", Json.Is(user)).Where("status", Json.Is(status));

    private static DispatchMatcher Member(string name, Ref user) => Dispatch.Named(name).Where("user.id", Json.Is(user));

    private static DispatchMatcher Voice(Ref user) => Dispatch.Named("VOICE_STATE_UPDATE").Where("user_id", Json.Is(user));

    private static DispatchMatcher Created(Ref guild) => Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(guild));

    private static DispatchMatcher Listed(Ref guild, Ref first) => Created(guild).Where("presences[0].user.id", Json.Is(first));
}
