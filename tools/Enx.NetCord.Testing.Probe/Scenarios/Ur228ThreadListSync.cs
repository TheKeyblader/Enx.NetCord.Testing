using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrBotView;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-228: what the Gateway says of the threads when the bot gets an access back, <c>THREAD_LIST_SYNC</c> (ADR 0020). The bot takes
/// its access from itself through temporary roles of the run only, as UR-214 does. Step 5 times the bot out, by hand: a timed out bot
/// can write nothing, so the round that lifts the timeout early is played first, and the wait of the other one covers a timeout that
/// was not lifted.
/// </summary>
internal sealed class Ur228ThreadListSync : IProbeScenario
{
    private const string Sync = "THREAD_LIST_SYNC";
    private const string Created = "THREAD_CREATE";
    private const string Members = "THREAD_MEMBERS_UPDATE";

    private static readonly TimeSpan Expiry = TimeSpan.FromMinutes(6);

    /// <inheritdoc />
    public string Id => "UR-228";

    /// <inheritdoc />
    public string Title => "Threads: access gained back and THREAD_LIST_SYNC";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var roleA = scenario.TempRole(g1, "ur228-a");
        var roleB = scenario.TempRole(g1, "ur228-b");
        var roleC = scenario.TempRole(g1, "ur228-c");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);
        HidingGuards(scenario, g1, roleA, roleB, roleC);
        var withThreads = Channel(
            scenario,
            "0.d",
            "text channel a, which the first role of the run does not see",
            g1,
            $$"""{"name": "probe-ur228-a-<run>", "type": 0, "permission_overwrites": [{"id": {{roleA}}, "type": 0, "deny": "1024"}]}"""
        );
        var empty = Channel(
            scenario,
            "0.e",
            "text channel b, without threads, which the second role of the run does not see",
            g1,
            $$"""{"name": "probe-ur228-b-<run>", "type": 0, "permission_overwrites": [{"id": {{roleB}}, "type": 0, "deny": "1024"}]}"""
        );
        var managed = Channel(
            scenario,
            "0.f",
            "text channel c, where the third role of the run takes Manage Threads",
            g1,
            $$$"""{"name": "probe-ur228-c-<run>", "type": 0, "permission_overwrites": [{"id": {{{roleC}}}, "type": 0, "deny": {{{new PermissionMask(
                ManageThreads
            )}}}}]}"""
        );

        ViewGivenBack(scenario, bot, g1, withThreads, empty, roleA, roleB);
        ManageThreadsGained(scenario, bot, g1, managed, roleC);
        AddedWhileHidden(scenario, bot, g1, withThreads, roleA);
        Timeouts(scenario, bot, g1, operatorUser);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 3, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Quota("channels-create", 5, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, and WITH View Channels, Manage Channels, Manage Roles, Manage Threads, Send Messages, Send Messages in Threads, Create Public Threads, Create Private Threads and Read Message History; $Operator owns or administers $G1, so that it can time the bot out and add it to a thread"
            )
        );
        scenario.CostsOf(
            Cost.Note(
                "if the run is killed while the bot holds a role of the run that hides a channel, run sweep twice (the first pass deletes the roles, the second sees and deletes the channels)"
            ),
            "1.a",
            "2.a",
            "4.d"
        );
        scenario.CostsOf(
            Cost.Note("a timed out bot can delete nothing: if the run ends during 5, lift the timeout before running sweep"),
            "5.1",
            "5.5"
        );
        scenario.Deviation(
            "1 and 3: the bot takes the view, or Manage Threads, from itself through temporary roles of the run, and gives it back by removing the role"
        );
        scenario.Deviation(
            "1: the bot is the only member of the threads of the channel, so 1 cannot show that members leaves others out: 5.4 judges it, on the thread of a gesture, where $Operator is a member and the bot is not"
        );
        scenario.Deviation("4: the silence is judged while the view is still taken (4.s), and the addition is proved after it is back (4)");
        scenario.Deviation(
            "5: the round that lifts the timeout early is played before the one that lets it expire, so that the wait covers a timeout that was not lifted"
        );
    }

    // Steps 1 and 2: VIEW_CHANNEL given back, on a channel with two threads of the bot and on one without any.
    private static void ViewGivenBack(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref withThreads,
        Ref empty,
        Ref roleA,
        Ref roleB
    )
    {
        var open = PublicThread(scenario, "1.0", "a public thread of the bot", withThreads, "ur228-public");
        scenario
            .Step("1.0p", "a private thread of the bot")
            .Rest(HttpMethod.Post, $"/channels/{withThreads}/threads")
            .Json($$"""{"name": "probe-ur228-private-<run>", "type": 12}""")
            .Capture("id", out var secret)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(12)));
        GiveRole(scenario, "1.a", "give the bot the role that hides the channel", guild, roleA)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(MemberUpdate(scenario)));

        var expected = Synced(guild)
            .Where("channel_ids", Json.Holds(withThreads))
            .Where("channel_ids[1]", Json.Absent)
            .Where("threads", Json.Item(open, "member", Json.Absent))
            .Where("threads", Json.Item(secret, "member", Json.Absent))
            .Where("members[0].user_id", Json.Is(scenario.Bot))
            .Where("members[1].user_id", Json.Is(scenario.Bot))
            .Where("members[2]", Json.Absent)
            .Observing("channel_ids", "threads", "members");
        TakeRole(scenario, "1", "take it back: CHANNEL_UPDATE, then one THREAD_LIST_SYNC", guild, roleA)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Clear(withThreads), expected)
                    .AtMostOnce(Synced(guild))
                    .Or("THREAD_LIST_SYNC comes first", other => other.InOrder(expected, Clear(withThreads)))
                    .Or("no THREAD_LIST_SYNC", other => other.InOrder(Clear(withThreads)).Never(Sync))
                    .Or("a THREAD_LIST_SYNC of another shape", other =>
                        other.InOrder(Synced(guild).Observing("channel_ids", "threads", "members"))
                    )
            );

        GiveRole(scenario, "2.a", "give the bot the role that hides the channel without threads", guild, roleB)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(MemberUpdate(scenario)));
        var none = Synced(guild)
            .Where("channel_ids", Json.Holds(empty))
            .Where("threads", Json.Present)
            .Where("threads[0]", Json.Absent)
            .Observing("channel_ids", "threads", "members");
        TakeRole(scenario, "2", "take it back: the same event, threads empty", guild, roleB)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Clear(empty), none)
                    .AtMostOnce(Synced(guild))
                    .Or("THREAD_LIST_SYNC comes first", other => other.InOrder(none, Clear(empty)))
                    .Or("no THREAD_LIST_SYNC", other => other.InOrder(Clear(empty)).Never(Sync))
                    .Or("a THREAD_LIST_SYNC of another shape", other =>
                        other.InOrder(Synced(guild).Observing("channel_ids", "threads", "members"))
                    )
            );
    }

    // Step 3: MANAGE_THREADS gained in a channel the bot sees, with a private thread it is not in.
    private static void ManageThreadsGained(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref role)
    {
        scenario
            .Step("3.0", "a private thread of the bot")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur228-managed-<run>", "type": 12}""")
            .Capture("id", out var thread)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(12)));
        scenario
            .Step("3.a", "leave it, while the bot has Manage Threads")
            .Rest(HttpMethod.Delete, $"/channels/{thread}/thread-members/@me")
            .Expect(Expect.Status(204));
        GiveRole(scenario, "3.b", "give the bot the role that takes Manage Threads in that channel", guild, role)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(MemberUpdate(scenario)));
        var expected = Synced(guild)
            .Where("channel_ids", Json.Holds(channel))
            .Where("threads", Json.Item(thread, "member", Json.Absent))
            .Where("members[0]", Json.Absent)
            .Observing("channel_ids", "threads", "members");
        TakeRole(scenario, "3", "take it back: a THREAD_LIST_SYNC with the private thread", guild, role)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(MemberUpdate(scenario), expected)
                    .AtMostOnce(Synced(guild))
                    .Or("THREAD_LIST_SYNC comes first", other => other.InOrder(expected, MemberUpdate(scenario)))
                    .Or("no THREAD_LIST_SYNC", other => other.InOrder(MemberUpdate(scenario)).Never(Sync))
                    .Or("a THREAD_LIST_SYNC of another shape", other =>
                        other.InOrder(Synced(guild).Observing("channel_ids", "threads", "members"))
                    )
            );
    }

    // Step 4: a moderator adds the bot to a thread whose parent it does not see.
    private static void AddedWhileHidden(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref role)
    {
        var thread = PublicThread(scenario, "4.a", "another public thread of the first channel", channel, "ur228-outside");
        scenario.Step("4.b", "leave it").Rest(HttpMethod.Delete, $"/channels/{thread}/thread-members/@me").Expect(Expect.Status(204));
        GiveRole(scenario, "4.d", "hide the channel again", guild, role)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(MemberUpdate(scenario)));
        scenario
            .Step("4.act", "$Operator adds the bot to the thread")
            .Human(
                $"with your own account, open the thread probe-ur228-outside-… of the channel probe-ur228-a-… in $G1 and add the bot to it (member list of the thread, or a mention of the bot), then press Enter; type skip if the client will not let you",
                HumanCompletion.Enter()
            );
        var told = Dispatch.Named(Members).Where("id", Json.Is(thread));
        var given = Dispatch.Named(Created).Where("id", Json.Is(thread));
        scenario
            .Step("4.s", "read the bot as a member of the guild: nothing was said of the thread")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("4.act", bot, window =>
                window
                    .Scope(guild)
                    .Never(told, given, Synced(guild))
                    .Or("THREAD_MEMBERS_UPDATE is sent", other => other.InOrder(told))
                    .Or("THREAD_CREATE is sent", other => other.InOrder(given))
            );
        TakeRole(scenario, "4.r", "give the view back", guild, role);
        scenario
            .Step("4", "read the bot as a member of the thread: the gesture added it")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Expect(Expect.Status(200).Or("the bot is not in the thread: the gesture was not made", Expect.Status(404).Code(10007)));
    }

    // Step 5: the timeout, lifted early and then left to expire.
    private static void Timeouts(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser)
    {
        var lifted = Channel(
            scenario,
            "5.0",
            "a text channel for the timeout that is lifted",
            guild,
            $$"""{"name": "probe-ur228-lifted-<run>", "type": 0}"""
        );
        var expired = Channel(
            scenario,
            "5.0b",
            "a text channel for the timeout that expires",
            guild,
            $$"""{"name": "probe-ur228-expired-<run>", "type": 0}"""
        );
        var timeout = scenario.UndoByHand(
            "remove the timeout of the bot in $G1; if the run stopped during the timeout, then run sweep",
            first: true
        );
        LiftedEarly(scenario, bot, guild, operatorUser, lifted, timeout);
        Expired(scenario, bot, guild, operatorUser, expired, timeout);
    }

    private static void LiftedEarly(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref guild,
        Ref operatorUser,
        Ref channel,
        ManualUndo timeout
    )
    {
        var created = Dispatch.Named(Created).Where("parent_id", Json.Is(channel));
        scenario
            .Step("5.1", "$Operator times the bot out, then creates a private thread without it")
            .Human(
                $"in $G1: first time the bot out for 5 minutes (member list > the bot > Timeout); then, in the channel probe-ur228-lifted-…, create a PRIVATE thread named probe-ur228-thread and do NOT add or mention the bot; write one message in it, then press Enter",
                HumanCompletion.Enter()
            )
            .Leaves(timeout);
        scenario
            .Step("5.1r", "read the bot: it is timed out, and the thread was not announced")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var timedOut, "timedOut")
            .Expect(Expect.Status(200).WithBody("communication_disabled_until", Json.Present))
            .ExpectDispatchesSince("5.1", bot, window =>
                window.Scope(guild).Never(created).Or("the thread is announced", other => other.InOrder(created))
            );
        scenario
            .Step("5.2", "$Operator removes the timeout")
            .Human(
                $"remove the timeout of the bot in $G1 (member list > the bot > Remove Timeout)",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("GUILD_MEMBER_UPDATE")
                            .Where("user.id", Json.Is(scenario.Bot))
                            .Where("communication_disabled_until", Json.AbsentOrNull)
                    )
                    .On(bot)
                    .AboutTheBot()
            )
            .Needs(timedOut)
            .Undoes(timeout);
        scenario
            .Step("5.3", "read the active threads of the guild: the newest is the one of the gesture")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/threads/active")
            .Needs(timedOut)
            .CaptureIfMatched("threads[0].id", out var thread, "liftedThread")
            .Expect(Expect.Status(200).WithBody("threads[0].parent_id", Json.Is(channel)))
            .Observe("newest thread", "threads[0]");
        var synced = Synced(guild).Where("threads", Json.Item(thread, "parent_id", Json.Is(channel))).Observing("channel_ids", "members");
        // The bot is not in that thread and $Operator is: an entry of $Operator would be the membership of another one.
        var others = Synced(guild).Where("members", Json.Item(thread, "user_id", Json.Is(operatorUser))).Observing("members");
        scenario
            .Step("5.4", "what came when the timeout was lifted: GUILD_MEMBER_UPDATE, then THREAD_LIST_SYNC with the thread")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .Needs(thread)
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("5.2", bot, window =>
                window
                    .Scope(guild)
                    .InOrder(MemberUpdate(scenario), synced)
                    .AtMostOnce(Synced(guild))
                    .Never(others)
                    .Or("members names $Operator: not only the bot", other => other.InOrder(others))
                    .Or("THREAD_LIST_SYNC comes first", other => other.InOrder(synced, MemberUpdate(scenario)))
                    .Or("no THREAD_LIST_SYNC", other => other.InOrder(MemberUpdate(scenario)).Never(Sync))
                    .Or("the thread comes by THREAD_CREATE", other => other.InOrder(Dispatch.Named(Created).Where("id", Json.Is(thread))))
            );
    }

    private static void Expired(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser, Ref channel, ManualUndo timeout)
    {
        var created = Dispatch.Named(Created).Where("parent_id", Json.Is(channel));
        scenario
            .Step("5.5", "$Operator times the bot out again, then creates a private thread without it")
            .Human(
                $"in $G1: time the bot out for 5 minutes; then, in the channel probe-ur228-expired-…, create a PRIVATE thread named probe-ur228-thread2 and do NOT add or mention the bot; write one message in it, then press Enter",
                HumanCompletion.Enter()
            )
            .Leaves(timeout);
        scenario
            .Step("5.6", "read the bot: it is timed out, and the thread was not announced")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .CaptureIfMatched("user.id", out var timedOut, "timedOutAgain")
            .Expect(Expect.Status(200).WithBody("communication_disabled_until", Json.Present))
            .ExpectDispatchesSince("5.5", bot, window =>
                window.Scope(guild).Never(created).Or("the thread is announced", other => other.InOrder(created))
            );
        // Unconditional: it also outlasts a timeout of 5.1 that was not lifted, and the cleanup needs it to be over.
        scenario.Step("5.7", "wait for the timeout to expire").Wait(Expiry, "the 5 minutes of the timeout, and one more");
        // Only a write proves the expiry: a read of the member passes during a timeout too. No window here: a dispatch that
        // must not come would keep a timeout that is over in the list to undo.
        scenario
            .Step("5.8", "the bot writes again: the timeout is over")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(timedOut)
            .Json($$"""{"content": "probe ur228 after <run>"}""")
            .CaptureIfMatched("id", out var writes, "writesAgain")
            .Expect(Expect.Status(200))
            .Undoes(timeout);
        scenario
            .Step("5.8r", "nothing was said of the thread since the gesture, during the timeout or at its expiry")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/members/{scenario.Bot}")
            .Needs(writes)
            .Expect(Expect.Status(200))
            .ExpectDispatchesSince("5.5", bot, window =>
                window
                    .Scope(guild)
                    .Never(created, Synced(guild))
                    .Or("the thread is announced during the timeout or at its expiry", other => other.InOrder(created))
                    .Or("THREAD_LIST_SYNC during the timeout or at its expiry", other => other.InOrder(Synced(guild)))
            );
        scenario
            .Step("5.9", "read the active threads of the guild: the newest is the one of the second gesture")
            .Rest(HttpMethod.Get, $"/guilds/{guild}/threads/active")
            .Needs(writes)
            .CaptureIfMatched("threads[0].id", out var thread, "expiredThread")
            .Expect(Expect.Status(200).WithBody("threads[0].parent_id", Json.Is(channel)))
            .Observe("newest thread", "threads[0]");
        scenario
            .Step("5.10", "$Operator writes in the thread")
            .Human(
                $"with your own account, write one message in the thread probe-ur228-thread2 of the channel probe-ur228-expired-… in $G1, then press Enter",
                HumanCompletion.Enter()
            )
            .Needs(thread);
        var written = Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(thread)).Where("author.id", Json.Is(operatorUser));
        scenario
            .Step("5", "the message arrives, without THREAD_CREATE")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .Needs(thread)
            .Expect(Expect.Status(200).WithBody("[0].author.id", Json.Is(operatorUser)))
            .ExpectDispatchesSince("5.10", bot, window =>
                window
                    .Scope(guild)
                    .InOrder(written)
                    .Never(created)
                    .Or("THREAD_CREATE comes with the message", other =>
                        other.InOrder(Dispatch.Named(Created).Where("id", Json.Is(thread)), written)
                    )
                    .Or("nothing comes for the thread", other => other.Never(written))
            );
    }

    private static DispatchMatcher Synced(Ref guild) => Dispatch.Named(Sync).Where("guild_id", Json.Is(guild));
}
