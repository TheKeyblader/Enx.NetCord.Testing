using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-230: the direct messages an account refuses, the invite that is used up and the emoji of another guild written by a bot without
/// <c>USE_EXTERNAL_EMOJIS</c> (amendments 04S and 04H of ADR 0004, 19B of ADR 0019). <c>Users:Second</c> closes its direct messages,
/// leaves <c>$G1</c> and joins it again twice, the second time by an invite that gives two roles of the run, one of them deleted before
/// the arrival (M4-REST-03F, 03G); the emoji of another guild is the first one of <c>Guilds:G5</c> (optional: without it, the steps
/// that write it are inconclusive).
/// </summary>
internal sealed class Ur230DirectMessagesInvitesEmojis : IProbeScenario
{
    private const int RestoredRoles = 3;
    private const string Button = "probe_ur230";
    private const string Reduced = "probe :probe_ext:";

    /// <inheritdoc />
    public string Id => "UR-230";

    /// <inheritdoc />
    public string Title => "Refused direct messages, used up invite, external emoji";

    private sealed record Run(
        ScenarioBuilder Scenario,
        GatewayHandle Bot,
        Ref Guild,
        Ref Operator,
        Ref Second,
        Ref Room,
        Ref PairRoom,
        Ref Kept,
        Ref Gone,
        Ref BotRole,
        Ref Command,
        ManualUndo Closed,
        ManualUndo Rejoin,
        ManualUndo Membership
    );

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildInvites | GatewayIntents.GuildUsers);
        var room = scenario.TempTextChannel(g1, "ur230");
        // Its own channel: no invite of a gesture counts among the two of 2.ge.
        var pairRoom = scenario.TempTextChannel(g1, "ur230-pair");
        var kept = scenario.TempRole(g1, "ur230-kept");
        var gone = scenario.TempRole(g1, "ur230-gone");
        var rejoin = scenario.UndoByHand(
            "$Second left $G1: join it again with an invite of $Operator, then check its nickname and its roles",
            first: true
        );
        // Coming back does not give them back, and the cleanup gives three roles at the most: never struck.
        var membership = scenario.UndoByHand(
            "check the nickname and every role of $Second in $G1 against what 0.m read, and give back what is missing",
            first: true
        );
        var closed = scenario.UndoByHand(
            "$Second closed its direct messages: allow them again in the Privacy Settings of $G1",
            first: true
        );

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_INVITES, GUILD_MEMBERS)").Connect(bot);
        KeepMember(scenario, g1, second);
        var botRole = OwnRole(scenario, "0.o", g1);
        scenario
            .Step("0.g", "create the global command of the run, usable in the direct message of the bot")
            .Rest(HttpMethod.Post, $"/applications/{scenario.Application}/commands")
            .Json($$"""{"name": "probe-ur230-<run>", "description": "probe: UR-230", "type": 1}""")
            .Capture("id", out var command)
            .Cleanup(HttpMethod.Delete, $"/applications/{scenario.Application}/commands/{command}")
            .Expect(Expect.Status(201));

        var run = new Run(
            scenario,
            bot,
            g1,
            operatorUser,
            second,
            room,
            pairRoom,
            kept,
            gone,
            botRole,
            command,
            closed,
            rejoin,
            membership
        );
        DirectMessages(run, out var dm);
        Invites(run, dm);
        Emojis(run);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("global application-command creates", 1, "200 per day"),
            Cost.Quota("guild role creations", 2, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, which is above the roles of $Second and has View Channels, Manage Channels, Create Invite, Manage Server, Manage Roles, Manage Nicknames, Manage Webhooks, Send Messages, Embed Links and Use External Emojis; the Server Members intent of the portal is on; $G1 is the only guild $Second shares with the bot, $Second accepts direct messages from it and does not own $G1; $Operator manages $G1; Guilds:G5 (optional) is another guild of the bot that has a custom emoji; 2.f gives $Second a role of the run, without any permission, deleted at the end"
            )
        );
        scenario.CostsOf(
            Cost.Destructive(
                $"1.leave and 2.f make $Second LEAVE $G1: its roles and nickname are lost until the cleanup gives back the nickname and up to {RestoredRoles} roles read by 0.n and 0.r1 to 0.r{RestoredRoles} (none if $Second did not join again, nor for a managed role): write them down before the run; --steps adds 0.m only, which records them and gives nothing back: ALWAYS take 0 with 1 and 2"
            ),
            "1.leave",
            "2.f"
        );
        scenario.Deviation(
            "1: the opening is judged on a direct message opened before $Second closes: a first opening needs an account the bot never wrote to"
        );
        scenario.Deviation("1: the account without a common guild is $Second once it left $G1");
        scenario.Deviation(
            "1: Discord sends nothing for 1.close, only 1.e shows it: skipped, 1.d to 1.m are not sent; if 1.e is not refused, discard 1.d to 1.m and check the direct messages of $Second by hand (the 200 of 2.i strikes their entry without proving anything)"
        );
        scenario.Deviation("2: $Operator reads the code of the invite in the settings of the server: no instruction can hold it");
        scenario.Deviation("2: of the invites of the guild, only those of the channels of the run are read");
        scenario.Deviation(
            "2: the roles are carried by the unlimited invite that $Second uses the second time; the two invites that differ by their roles are made on a second channel"
        );
        scenario.Deviation(
            "2: of the two cases of the point for the managed role of the bot, only the first is played: it is the highest role of the bot (2.gf expects 403); 'left out without an error' needs a bot with a higher role"
        );
        scenario.Deviation("2: if 2.ed is not a match, discard what 2.f, 2.fm and 2.ga say of the roles");
        scenario.Deviation(
            "3: the emoji of the text is written probe_ext, not the name of the emoji of $G5, so that the reduced text says which name Discord keeps"
        );
        scenario.Deviation("3: no button by the webhook (an interactive component needs a webhook owned by an application)");
        scenario.Deviation(
            "3: the permission changes between the command and the response one way only (denied at 3.k, given back before 3.x and 3.y); the other way needs another command"
        );
    }

    // The nickname and the roles of $Second are read first, to give them back once it joined again.
    private static void KeepMember(ScenarioBuilder scenario, Ref guild, Ref second)
    {
        // Also added by --steps: what the leave loses is recorded even when nothing is selected to give it back.
        scenario
            .Step("0.m", "record the nickname and the roles of $Second before it leaves")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{second}")
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)))
            .Precondition("1.leave", "2.f")
            .Observe("nickname before the run", "nick")
            .Observe("roles before the run", "roles");

        var nickname = scenario
            .Step("0.n", "keep the nickname of $Second, to give it back at the end (none: inconclusive)")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{second}")
            .Capture("nick", out var nick)
            .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)));
        nickname.Cleanup(HttpMethod.Patch, $"/guilds/{guild}/members/{second}", $$"""{"nick": {{nick}} }""");

        for (var index = 0; index < RestoredRoles; index++)
        {
            var step = scenario
                .Step($"0.r{index + 1}", $"keep role {index + 1} of $Second, to give it back at the end (none: inconclusive)")
                .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{second}")
                .Capture($"roles[{index}]", out var held, $"originalRole{index + 1}")
                .Expect(Expect.Status(200).WithBody("user.id", Json.Is(second)));
            step.Cleanup(HttpMethod.Put, $"/guilds/{guild}/members/{second}/roles/{held}");
        }
    }

    // Step 1 of the point: direct messages closed for the only common guild, then no common guild at all.
    private static void DirectMessages(Run run, out Ref dm)
    {
        var scenario = run.Scenario;
        scenario
            .Step("1.a", "open the direct message with $Second")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{run.Second}} }""")
            .Capture("id", out dm)
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)));
        scenario
            .Step("1.b", "a message of the bot there, before $Second closes: the old message")
            .Rest(HttpMethod.Post, $"/channels/{dm}/messages")
            .Json($$"""{"content": "probe ur230 old"}""")
            .Capture("id", out var old)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{old}")
            .Expect(Expect.Status(200));
        scenario
            .Step("1.close", "$Second closes its direct messages for $G1")
            .Human(
                $"As $Second: right-click the server $G1 > Privacy Settings, turn OFF Direct Messages, then press Enter.",
                HumanCompletion.Enter()
            )
            .Leaves(run.Closed)
            .Confirm(out var closed);
        scenario
            .Step("1.d", "open the direct message again")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Needs(closed)
            .Json($$"""{"recipient_id": {{run.Second}} }""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(dm)).Or("refused", Expect.Status(403).Code(50007)))
            .Observe("error", "message");
        Refused(run, ["1.e", "1.f", "1.g", "1.h", "1.i"], dm, old, closed);
        CommandInDm(
            run,
            "1.j",
            "Closed",
            dm,
            $"As $Second, in the direct message with the bot, run /probe-ur230-… (its direct messages are still closed).",
            out var click,
            out var token,
            closed
        );
        Answer(run, "1.k", "1.kr", dm, click, token, closed);
        scenario
            .Step("1.l", "a followup to that interaction")
            .Rest(HttpMethod.Post, $"/webhooks/{scenario.Application}/{token}", ProbeAuth.None)
            .Needs(click, closed)
            .Json($$"""{"content": "probe ur230 followup"}""")
            .CaptureIfCreated("id", out var followup)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{followup}")
            .Expect(Expect.Status(200).Or("refused for the direct message", Expect.Status(403).Code(50007)))
            .Observe("error", "message");
        scenario
            .Step("1.m", "PATCH @original of that interaction")
            .Rest(HttpMethod.Patch, $"/webhooks/{scenario.Application}/{token}/messages/@original", ProbeAuth.None)
            .Needs(click, closed)
            .Json($$"""{"content": "probe ur230 edited"}""")
            .Expect(Expect.Status(200).Or("refused for the direct message", Expect.Status(403).Code(50007)))
            .Observe("error", "message");

        NoCommonGuild(run, dm, old);
    }

    private static void NoCommonGuild(Run run, Ref dm, Ref old)
    {
        var scenario = run.Scenario;
        var removed = Dispatch.Named("GUILD_MEMBER_REMOVE").Where("guild_id", Json.Is(run.Guild)).Where("user.id", Json.Is(run.Second));
        scenario
            .Step("1.leave", "$Second leaves $G1: no common guild left")
            .Human(
                $"As $Second: LEAVE the server $G1 (right-click it > Leave Server).",
                HumanCompletion.Event(removed).On(run.Bot).By(HumanActor.Second)
            )
            .Capture("user.id", out var left)
            .Leaves(run.Rejoin, run.Membership);
        scenario
            .Step("1.n", "open the direct message, without a common guild")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Needs(left)
            .Json($$"""{"recipient_id": {{run.Second}} }""")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(dm))
                    .Or("no common guild", Expect.Status(403).Code(50278))
                    .Or("refused", Expect.Status(403).Code(50007))
            )
            .Observe("error", "message");
        Refused(run, ["1.o", "1.p", "1.q", "1.r", "1.s"], dm, old, left);
        CommandInDm(
            run,
            "1.t",
            "Away",
            dm,
            $"As $Second, which left $G1, run /probe-ur230-… again in the direct message with the bot; type skip if the client no longer offers it.",
            out var click,
            out var token,
            left
        );
        Answer(run, "1.u", "1.ur", dm, click, token);
    }

    // The writes of a bot in a direct message that refuses it: only the sending is expected to be refused.
    private static void Refused(Run run, string[] numbers, Ref dm, Ref old, params Ref[] needs)
    {
        var scenario = run.Scenario;
        var (send, invalid, edit, react, typing) = (numbers[0], numbers[1], numbers[2], numbers[3], numbers[4]);
        scenario
            .Step(send, "send a valid message")
            .Rest(HttpMethod.Post, $"/channels/{dm}/messages")
            .Needs(needs)
            .Json($$"""{"content": "probe ur230"}""")
            .CaptureIfCreated("id", out var sent, "sent" + send.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{sent}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50007)
                    .Or("no common guild", Expect.Status(403).Code(50278))
                    .Or("no common guild, as a bad request", Expect.Status(400).Code(50278))
                    .Or("accepted", Expect.Status(200))
            )
            .Observe("error", "message");
        scenario
            .Step(invalid, "send a content of 2001 characters")
            .Rest(HttpMethod.Post, $"/channels/{dm}/messages")
            .Needs(needs)
            .Json(ProbeJson.FromLiteral($$"""{"content":"{{new string('x', 2001)}}"}"""))
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldErrorPresent("content")
                    .Or("the direct message is judged first", Expect.Status(403).Code(50007))
                    .Or("the missing guild is judged first", Expect.Status(403).Code(50278))
            )
            .Observe("error", "message");
        scenario
            .Step(edit, "edit the old message")
            .Rest(HttpMethod.Patch, $"/channels/{dm}/messages/{old}")
            .Needs(needs)
            .Json($$"""{"content": "probe ur230 edit"}""")
            .Expect(Expect.Status(200).Or("refused", Expect.Status(403).Code(50007)))
            .Observe("error", "message");
        scenario
            .Step(react, "react to the old message")
            .Rest(HttpMethod.Put, $"/channels/{dm}/messages/{old}/reactions/%E2%9C%85/@me")
            .Needs(needs)
            .Expect(
                Expect
                    .Status(204)
                    .Or("refused", Expect.Status(403).Code(50007))
                    .Or("the reaction is blocked", Expect.Status(403).Code(90001))
            )
            .Observe("error", "message");
        scenario
            .Step(typing, "type there")
            .Rest(HttpMethod.Post, $"/channels/{dm}/typing")
            .Needs(needs)
            .Expect(Expect.Status(204).Or("refused", Expect.Status(403).Code(50007)))
            .Observe("error", "message");
    }

    private static void CommandInDm(
        Run run,
        string number,
        string label,
        Ref dm,
        ProbeText instruction,
        out Ref click,
        out SecretRef token,
        params Ref[] needs
    ) =>
        run
            .Scenario.Step(number, "$Second runs the command in the direct message")
            .Human(instruction, HumanCompletion.Command(run.Command).On(run.Bot).In(dm).By(HumanActor.Second))
            .Needs(needs)
            .Capture("id", out click, "click" + label)
            .CaptureSecret("token", "interaction-token", out token, "token" + label);

    // The callback gives no ID: the answer is read back, so that it does not stay in the direct message of $Second.
    private static void Answer(Run run, string number, string read, Ref dm, Ref click, SecretRef token, params Ref[] needs)
    {
        var scenario = run.Scenario;
        scenario
            .Step(number, "answer the command with a message")
            .Rest(HttpMethod.Post, $"/interactions/{click}/{token}/callback", ProbeAuth.None)
            .Needs([click, .. needs])
            .Json($$"""{"type": 4, "data": {"content": "probe ur230 answer"} }""")
            .Expect(Expect.Status(204).Or("refused for the direct message", Expect.Status(403).Code(50007)))
            .Observe("error", "message");
        scenario
            .Step(read, "read the answer back, to delete it at the end")
            .Rest(HttpMethod.Get, $"/webhooks/{scenario.Application}/{token}/messages/@original", ProbeAuth.None)
            .Needs([click, .. needs])
            .CaptureIfCreated("id", out var answer, "answer" + read.Replace(".", "", StringComparison.Ordinal))
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{answer}")
            .Expect(Expect.Status(200).Or("there is no answer", Expect.Status(404)))
            .Observe("error", "message");
    }

    // Step 2: a single-use invite, then an unlimited one; then the direct messages come back.
    private static void Invites(Run run, Ref dm)
    {
        var scenario = run.Scenario;
        var deleted = Dispatch.Named("INVITE_DELETE").Where("channel_id", Json.Is(run.Room)).Observing("code", "guild_id");
        var added = Dispatch
            .Named("GUILD_MEMBER_ADD")
            .Where("guild_id", Json.Is(run.Guild))
            .Where("user.id", Json.Is(run.Second))
            .Observing("roles", "flags");
        var removed = Dispatch.Named("GUILD_MEMBER_REMOVE").Where("guild_id", Json.Is(run.Guild)).Where("user.id", Json.Is(run.Second));
        var created = Dispatch
            .Named("INVITE_CREATE")
            .Where("guild_id", Json.Is(run.Guild))
            .Where("channel_id", Json.Is(run.Room))
            .Observing("role_ids");

        Invite(
                scenario,
                "2.0",
                "Once",
                "an invite of one use",
                run.Room,
                ProbeJson.FromLiteral("""{"max_uses":1,"max_age":3600,"unique":true}"""),
                out var once,
                out var made
            )
            .ExpectDispatches(run.Bot, window =>
                window
                    .Scope(run.Guild)
                    .InOrder(created.Where("role_ids", Json.Absent))
                    .Or("role_ids is an empty list", other => other.InOrder(created.Where("role_ids", Json.Empty)))
            );
        scenario
            .Step("2.a", "$Second joins by the single-use invite")
            .Human(
                $"As $Operator: Server Settings > Invites, copy the code of the invite of {run.Room}. As $Second: join with it (+ > Join a Server).",
                HumanCompletion.Event(added).On(run.Bot).By(HumanActor.Second)
            )
            .Needs(made)
            .Capture("user.id", out var joined)
            .Undoes(run.Rejoin)
            .ExpectDispatches(run.Bot, window =>
                window
                    .Scope(run.Guild)
                    .InOrder(deleted, added)
                    .Or("GUILD_MEMBER_ADD first", other => other.InOrder(added, deleted))
                    .Or("no INVITE_DELETE", other => other.InOrder(added).Never(deleted))
            );
        scenario
            .Step("2.b", "the invites of the channel: the used one is gone")
            .Rest(HttpMethod.Get, $"/channels/{run.Room}/invites")
            .Needs(joined)
            .Expect(Expect.Status(200).WithBody("$", Json.CountAtMost(0)).Or("still listed", Expect.Status(200)))
            .Observe("first invite", "[0].uses");
        scenario
            .Step("2.c", "read the used invite by its code")
            .Rest(HttpMethod.Get, $"/invites/{once}")
            .Needs(joined)
            .Expect(Expect.Status(404).Code(10006).Or("still readable", Expect.Status(200)))
            .Observe("error", "message");
        scenario
            .Step("2.d", "the invites of the guild, those of the run only: the used one is gone")
            .Rest(HttpMethod.Get, $"/guilds/{run.Guild}/invites")
            .Needs(joined)
            .Expect(Expect.Status(200).WithBody("$", Json.CountAtMost(0)).Or("still listed", Expect.Status(200)));

        Invite(
                scenario,
                "2.e",
                "Unlimited",
                "an unlimited invite that gives two roles of the run",
                run.Room,
                $$"""{"max_uses":0,"max_age":3600,"unique":true,"role_ids":[{{run.Kept}},{{run.Gone}}]}""",
                out var unlimited,
                out var second
            )
            .Observe("roles", "roles")
            .ExpectDispatches(run.Bot, window =>
                window
                    .Scope(run.Guild)
                    .InOrder(created.Where("role_ids", Json.Holds(run.Kept)).Where("role_ids", Json.Holds(run.Gone)))
                    .Or("no role_ids", other => other.InOrder(created.Where("role_ids", Json.Absent)))
                    .Or("role_ids is an empty list", other => other.InOrder(created.Where("role_ids", Json.Empty)))
            );
        scenario
            .Step("2.ed", "delete one of the two roles, before the arrival")
            .Rest(HttpMethod.Delete, $"/guilds/{run.Guild}/roles/{run.Gone}")
            .Expect(Expect.Status(204));
        JoinAgain(run, second, deleted, added, removed, out var again);
        scenario
            .Step("2.fm", "the roles of $Second once arrived")
            .Rest(HttpMethod.Get, $"/guilds/{run.Guild}/members/{run.Second}")
            .Needs(again)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles", Json.CountAtMost(1))
                    .WithBody("roles", Json.Holds(run.Kept))
                    .Or("no role is given", Expect.Status(200).WithBody("roles", Json.CountAtMost(0)))
                    .Or("the deleted role is listed", Expect.Status(200).WithBody("roles", Json.Holds(run.Gone)))
            )
            .Observe("roles", "roles");
        scenario
            .Step("2.g", "the uses of the unlimited invite")
            .Rest(HttpMethod.Get, $"/channels/{run.Room}/invites")
            .Needs(again)
            .Expect(Expect.Status(200).WithBody("[0].uses", Json.Is(1)).WithBody("[0].max_uses", Json.Is(0)))
            .Observe("uses", "[0].uses");
        InviteRoles(run, unlimited);

        scenario
            .Step("2.h", "$Second allows the direct messages of $G1 again")
            .Human(
                $"As $Second: right-click $G1 > Privacy Settings, turn ON Direct Messages (it may already be on), then press Enter.",
                HumanCompletion.Enter()
            );
        scenario
            .Step("2.i", "a message in the direct message goes through again")
            .Rest(HttpMethod.Post, $"/channels/{dm}/messages")
            .Json($$"""{"content": "probe ur230 reopened"}""")
            .CaptureIfCreated("id", out var sent, "reopened")
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{sent}")
            .Expect(Expect.Status(200).Or("still refused", Expect.Status(403).Code(50007)))
            .Undoes(run.Closed);
    }

    // The second arrival, by the invite that gives the roles: what GUILD_MEMBER_ADD holds, and whether an update follows.
    private static void JoinAgain(
        Run run,
        Ref invite,
        DispatchMatcher deleted,
        DispatchMatcher added,
        DispatchMatcher removed,
        out Ref again
    )
    {
        var updated = Dispatch
            .Named("GUILD_MEMBER_UPDATE")
            .Where("guild_id", Json.Is(run.Guild))
            .Where("user.id", Json.Is(run.Second))
            .Observing("roles", "flags");
        var arrived = added.Where("roles", Json.CountAtMost(1)).Where("roles", Json.Holds(run.Kept));
        run.Scenario.Step("2.f", "$Second leaves $G1 and joins again by the unlimited invite")
            .Human(
                $"As $Second: LEAVE $G1 (if you are in it), then join with the code of the new invite of {run.Room} (Server Settings > Invites).",
                HumanCompletion.Event(added).On(run.Bot).By(HumanActor.Second)
            )
            .Needs(invite)
            .Capture("user.id", out again)
            .Leaves(run.Rejoin, run.Membership)
            .Undoes(run.Rejoin)
            .ExpectDispatches(run.Bot, window =>
                window
                    .Scope(run.Guild)
                    .InOrder(removed, arrived)
                    .Never(deleted, updated)
                    .Or("only the join", other => other.InOrder(arrived).Never(updated))
                    .Or("the role is there at the arrival and a GUILD_MEMBER_UPDATE follows", other => other.InOrder(arrived, updated))
                    .Or("the role comes by a GUILD_MEMBER_UPDATE after the arrival", other =>
                        other.InOrder(added, updated.Where("roles", Json.Holds(run.Kept)))
                    )
                    .Or("the deleted role is listed at the arrival", other => other.InOrder(added.Where("roles", Json.Holds(run.Gone))))
                    .Or("the arrival names no role", other => other.InOrder(added.Where("roles", Json.CountAtMost(0))))
                    // Longer than usual: an update that follows the arrival is what the window looks for.
                    .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20))
            );
    }

    // Who sees the roles of an invite, what two invites that differ by them are, and the managed role of the bot.
    private static void InviteRoles(Run run, SecretRef unlimited)
    {
        var scenario = run.Scenario;
        scenario
            .Step("2.ga", "read the unlimited invite without any authentication, so without Manage Server")
            .Rest(HttpMethod.Get, $"/invites/{unlimited}", ProbeAuth.None)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles", Json.CountAtMost(1))
                    .WithBody("roles", Json.Item(run.Kept, "id", Json.Is(run.Kept)))
                    .Or("the deleted role is listed", Expect.Status(200).WithBody("roles", Json.Item(run.Gone, "id", Json.Is(run.Gone))))
                    .Or("no roles", Expect.Status(200).WithBody("roles", Json.Absent))
            )
            .Observe("roles", "roles");
        scenario
            .Step("2.gb", "the invites of the guild read by the bot without Manage Server")
            .NotAutomated(
                "the bot cannot lose Manage Server, held by its own managed role, without a gesture: 2.ga reads the invite without any permission instead"
            );
        scenario
            .Step("2.gc", "an invite that gives a role, on the second channel")
            .Rest(HttpMethod.Post, $"/channels/{run.PairRoom}/invites")
            .Json($$"""{"max_uses":0,"max_age":1800,"role_ids":[{{run.Kept}}]}""")
            .CaptureIfMatched("channel.id", out var first, "pairFirst")
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(run.PairRoom)))
            .Observe("code", "code")
            .Observe("roles", "roles");
        scenario
            .Step("2.gd", "the same invite without the role")
            .Rest(HttpMethod.Post, $"/channels/{run.PairRoom}/invites")
            .Needs(first)
            .Json(ProbeJson.FromLiteral("""{"max_uses":0,"max_age":1800}"""))
            .CaptureIfMatched("channel.id", out var other, "pairOther")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("channel.id", Json.Is(run.PairRoom))
                    .WithBody("roles", Json.Absent)
                    .Or(
                        "the invite with the role is returned",
                        Expect.Status(200).WithBody("roles", Json.Item(run.Kept, "id", Json.Is(run.Kept)))
                    )
            )
            .Observe("code", "code");
        scenario
            .Step("2.ge", "the invites of the second channel: two codes")
            .Rest(HttpMethod.Get, $"/channels/{run.PairRoom}/invites")
            .Needs(first, other)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[1]", Json.Present)
                    .Or("one code for both", Expect.Status(200).WithBody("[0]", Json.Present).WithBody("[1]", Json.Absent))
            );
        scenario
            .Step("2.gf", "an invite that gives the managed role of the bot")
            .Rest(HttpMethod.Post, $"/channels/{run.PairRoom}/invites")
            .Needs(run.BotRole)
            .Json($$"""{"max_uses":0,"max_age":600,"role_ids":[{{run.BotRole}}]}""")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50013)
                    .Or("accepted, the managed role left out", Expect.Status(200).WithBody("roles", Json.Absent))
                    .Or(
                        "accepted, the managed role listed",
                        Expect.Status(200).WithBody("roles", Json.Item(run.BotRole, "id", Json.Is(run.BotRole)))
                    )
            )
            .Observe("error", "message")
            .Observe("roles", "roles");
    }

    private static StepBuilder Invite(
        ScenarioBuilder scenario,
        string number,
        string label,
        string title,
        Ref channel,
        ProbeJson body,
        out SecretRef code,
        out Ref made
    ) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/invites")
            .Json(body)
            .CaptureSecret("code", "invite", out code, "code" + label)
            .CaptureIfMatched("channel.id", out made, "made" + label)
            .Expect(Expect.Status(200).WithBody("channel.id", Json.Is(channel)))
            .Observe("uses", "uses")
            .Observe("max_uses", "max_uses");

    // Step 3: the emoji of another guild written by a bot that may not use external emojis.
    private static void Emojis(Run run)
    {
        var scenario = run.Scenario;
        var g5 = scenario.OptionalGuild("G5");
        var app = scenario.Application;
        var room = run.Room;

        // An administrator keeps every permission despite the overwrite of 3.d: the steps under it would prove nothing.
        var limited = NotAdministrator(scenario, "3.0b", run.Guild, run.BotRole);

        scenario
            .Step("3.0", "read the custom emojis of $G5, to take the first one")
            .Rest(HttpMethod.Get, $"/guilds/{g5}/emojis")
            .Capture("[0].id", out var foreign)
            .Expect(Expect.Status(200));
        scenario
            .Step("3.1", "create an application emoji, which needs no permission")
            .Rest(HttpMethod.Post, $"/applications/{app}/emojis")
            .Json(ProbeJson.FromLiteral($$"""{"name":"probe_ur230_<run>","image":"{{EmojiImages.Png}}"}"""))
            .Capture("id", out var own)
            .Cleanup(HttpMethod.Delete, $"/applications/{app}/emojis/{own}")
            .Expect(Expect.Status(201));
        var (webhook, webhookToken) = Webhook(scenario, "3.w", "a webhook of the channel", room, "ur230");

        var external = new EmojiText(foreign, "probe_ext");
        var kept = Json.Kept("probe ", external);
        scenario
            .Step("3.c", "control: the emoji while the bot has the permission")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Needs(foreign)
            .Json($$"""{"content": "probe {{external}}"}""")
            .Capture("id", out var control)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("content", kept)
                    .Or("reduced although permitted", Expect.Status(200).WithBody("content", Json.Is(Reduced)))
            )
            .Observe("content", "content");
        scenario
            .Step("3.d", "deny the bot Use External Emojis in the channel")
            .Rest(HttpMethod.Put, $"/channels/{room}/permissions/{scenario.Bot}")
            .Needs(limited)
            .Json($$"""{"type": 1, "deny": "262144"}""")
            .Cleanup(HttpMethod.Delete, $"/channels/{room}/permissions/{scenario.Bot}")
            .Expect(Expect.Status(204));
        scenario
            .Step("3.dr", "read the overwrite back")
            .Rest(HttpMethod.Get, $"/channels/{room}")
            .Needs(limited)
            .CaptureIfMatched("id", out var denied)
            .Expect(Expect.Status(200).WithBody("permission_overwrites", Json.Item(scenario.Bot, "deny", Json.Is("262144"))));

        Ref[] ready = [foreign, denied, limited];
        ProbeJson Content() => $$"""{"content": "probe {{external}}", "embeds": [{"description": "probe {{external}}"}]}""";
        ProbeJson Buttons() =>
            $$"""{"content": "probe ur230", "components": [{"type": 1, "components": [{"type": 2, "style": 2, "custom_id": "probe_ur230", "emoji": {"id": {{foreign}}, "name": "probe_ext"} }] }] }""";
        ProbeJson Display() => $$"""{"flags": 32768, "components": [{"type": 10, "content": "probe {{external}}"}] }""";

        var reducedContent = Expect
            .Status(200)
            .WithBody("content", Json.Is(Reduced))
            .WithBody("embeds[0].description", kept)
            .Or(
                "the embed is reduced too",
                Expect.Status(200).WithBody("content", Json.Is(Reduced)).WithBody("embeds[0].description", Json.Is(Reduced))
            )
            .Or("the emoji is kept", Expect.Status(200).WithBody("content", kept))
            .Or("refused for the permission", Expect.Status(403).Code(50013))
            .Or("a form error", Expect.Status(400).Code(50035));
        var keptButton = Expect
            .Status(200)
            .WithBody("components[0].components[0].emoji.id", Json.Is(foreign))
            .Or("refused for the permission", Expect.Status(403).Code(50013))
            .Or("a form error", Expect.Status(400).Code(50035));
        var reducedDisplay = Expect
            .Status(200)
            .WithBody("components[0].content", Json.Is(Reduced))
            .Or("the emoji is kept", Expect.Status(200).WithBody("components[0].content", kept))
            .Or("refused for the permission", Expect.Status(403).Code(50013))
            .Or("a form error", Expect.Status(400).Code(50035));

        // By a send.
        Write(
            scenario,
            "3.a",
            "send content and an embed",
            HttpMethod.Post,
            $"/channels/{room}/messages",
            Content(),
            reducedContent,
            ready
        );
        Write(
            scenario,
            "3.b",
            "send a button that shows the emoji",
            HttpMethod.Post,
            $"/channels/{room}/messages",
            Buttons(),
            keptButton,
            ready
        );
        Write(scenario, "3.t", "send a Text Display", HttpMethod.Post, $"/channels/{room}/messages", Display(), reducedDisplay, ready);

        // By an edit.
        var plain = Plain(scenario, "3.e0", "a plain message", room, """{"content":"probe ur230"}""");
        var shown = Plain(
            scenario,
            "3.f0",
            "a plain components V2 message",
            room,
            """{"flags":32768,"components":[{"type":10,"content":"probe ur230"}]}"""
        );
        Write(
            scenario,
            "3.e",
            "edit content and an embed in",
            HttpMethod.Patch,
            $"/channels/{room}/messages/{plain}",
            Content(),
            reducedContent,
            ready
        );
        Write(
            scenario,
            "3.f",
            "edit a Text Display in",
            HttpMethod.Patch,
            $"/channels/{room}/messages/{shown}",
            Display(),
            reducedDisplay,
            ready
        );
        Write(scenario, "3.g", "edit a button in", HttpMethod.Patch, $"/channels/{room}/messages/{plain}", Buttons(), keptButton, ready);
        Write(
            scenario,
            "3.r",
            "edit the control message without its content: is the kept text judged again?",
            HttpMethod.Patch,
            $"/channels/{room}/messages/{control}",
            $$"""{"embeds": []}""",
            Expect.Status(200).WithBody("content", kept).Or("judged again", Expect.Status(200).WithBody("content", Json.Is(Reduced))),
            ready
        );

        // By the webhook of the bot.
        scenario
            .Step("3.h", "content and an embed by the webhook")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{webhookToken}", ProbeAuth.None)
            .Query("wait", "true")
            .Needs(ready)
            .Json(Content())
            .Capture("id", out var posted)
            .Expect(reducedContent)
            .Observe("content", "content");
        scenario
            .Step("3.i", "edit content and an embed by the token of the webhook")
            .Rest(HttpMethod.Patch, $"/webhooks/{webhook}/{webhookToken}/messages/{posted}", ProbeAuth.None)
            .Needs(ready)
            .Json(Content())
            .Expect(reducedContent)
            .Observe("content", "content");
        scenario
            .Step("3.j", "a Text Display by the webhook")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{webhookToken}", ProbeAuth.None)
            .Query("wait", "true")
            .Query("with_components", "true")
            .Needs(ready)
            .Json(Display())
            .Expect(reducedDisplay)
            .Observe("error", "message");

        // By the answer to an interaction.
        scenario
            .Step("3.k", "$Operator runs the command in the channel")
            .Human($"As $Operator, in {room}, run /probe-ur230-….", HumanCompletion.Command(run.Command).On(run.Bot).In(room))
            .Needs(limited)
            .Capture("id", out var click)
            .CaptureSecret("token", "interaction-token", out var token);
        scenario
            .Step("3.l", "answer it with content and an embed")
            .Rest(HttpMethod.Post, $"/interactions/{click}/{token}/callback", ProbeAuth.None)
            .Needs(click, foreign, denied, limited)
            .Json($$"""{"type": 4, "data": {"content": "probe {{external}}", "embeds": [{"description": "probe {{external}}"}] } }""")
            .Expect(Expect.Status(204).Or("a form error", Expect.Status(400).Code(50035)))
            .Observe("error", "errors");
        scenario
            .Step("3.m", "read the response")
            .Rest(HttpMethod.Get, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Needs(click, foreign, denied, limited)
            .Expect(reducedContent)
            .Observe("content", "content");
        Follow(scenario, "3.n", "a followup with a button", app, token, Buttons(), keptButton, [click, foreign, denied, limited]);
        Follow(scenario, "3.o", "a followup with a Text Display", app, token, Display(), reducedDisplay, [click, foreign, denied, limited]);
        scenario
            .Step("3.p", "PATCH @original with content and an embed")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Needs(click, foreign, denied, limited)
            .Json(Content())
            .Expect(reducedContent)
            .Observe("content", "content");

        // The emojis that need no permission, or that do not exist.
        var application = new EmojiText(own, "probe_app");
        Write(
            scenario,
            "3.q",
            "send an application emoji",
            HttpMethod.Post,
            $"/channels/{room}/messages",
            $$"""{"content": "probe {{application}}"}""",
            Expect
                .Status(200)
                .WithBody("content", Json.Kept("probe ", application))
                .Or("reduced", Expect.Status(200).WithBody("content", Json.Is("probe :probe_app:"))),
            [own, denied, limited]
        );
        Write(
            scenario,
            "3.s",
            "send an emoji that does not exist",
            HttpMethod.Post,
            $"/channels/{room}/messages",
            $$"""{"content": "probe <:ghost:1>"}""",
            Expect
                .Status(200)
                .WithBody("content", Json.Is("probe <:ghost:1>"))
                .Or("reduced", Expect.Status(200).WithBody("content", Json.Is("probe :ghost:"))),
            [denied, limited]
        );

        // The permission changes between the command and the response: given back once everything under the denial is sent.
        scenario
            .Step("3.u", "give the bot Use External Emojis back in the channel, with the token of 3.k still alive")
            .Rest(HttpMethod.Delete, $"/channels/{room}/permissions/{scenario.Bot}")
            .Needs(ready)
            .Expect(Expect.Status(204));
        // Without this witness, a reduced followup would say nothing: the permission might not be back.
        scenario
            .Step("3.v", "control: the emoji is kept again in a message of the bot")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Needs(ready)
            .Json($$"""{"content": "probe {{external}}"}""")
            .CaptureIfMatched("id", out var back, "back")
            .Expect(
                Expect.Status(200).WithBody("content", kept).Or("still reduced", Expect.Status(200).WithBody("content", Json.Is(Reduced)))
            )
            .Observe("content", "content");
        var asAtTheCommand = Expect
            .Status(200)
            .WithBody("content", Json.Is(Reduced))
            .Or("the permission of the moment decides", Expect.Status(200).WithBody("content", kept));
        ProbeJson Text() => $$"""{"content": "probe {{external}}"}""";
        Follow(scenario, "3.x", "a followup once it is back", app, token, Text(), asAtTheCommand, [click, back, .. ready]);
        scenario
            .Step("3.y", "PATCH @original once it is back")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Needs([click, back, .. ready])
            .Json(Text())
            .Expect(asAtTheCommand)
            .Observe("content", "content")
            .Observe("error", "message");
        scenario
            .Step("3.z", "answer a component with callback 7")
            .NotAutomated("callback 7 answers a component or a modal only: it needs a click, one gesture more");
        scenario
            .Step("3.z2", "the same responses in a group DM, by an application installed by the user only, and by one without its bot")
            .NotAutomated(
                "each needs its own command of a user, and a group DM, a user installation or a guild without the bot that the run does not ask for"
            );
    }

    private static Ref Plain(ScenarioBuilder scenario, string number, string title, Ref channel, string body)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(ProbeJson.FromLiteral(body))
            .Capture("id", out var message, "plain" + number.Replace(".", "", StringComparison.Ordinal))
            .Expect(Expect.Status(200));
        return message;
    }

    private static void Write(
        ScenarioBuilder scenario,
        string number,
        string title,
        HttpMethod method,
        ProbeRoute route,
        ProbeJson body,
        RestExpectation expected,
        Ref[] needs
    ) =>
        scenario
            .Step(number, title)
            .Rest(method, route)
            .Needs(needs)
            .Json(body)
            .Expect(expected)
            .Observe("content", "content")
            .Observe("error", "message");

    private static void Follow(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref application,
        SecretRef token,
        ProbeJson body,
        RestExpectation expected,
        Ref[] needs
    ) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/webhooks/{application}/{token}", ProbeAuth.None)
            .Needs(needs)
            .Json(body)
            .Expect(expected)
            .Observe("content", "content")
            .Observe("error", "message");
}
