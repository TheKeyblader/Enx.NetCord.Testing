using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-205 and UR-221: the members of a thread (ADR 0020, § 3, hypotheses T9 to T14, T22, T31 and T32 of
/// <c>rest-validation.md</c>, "Fils"). The main expectation is what the fake of M4-REST-01B does, and, for the events
/// (M4-REST-01E) and the archiving (M4-REST-01C), what the ADR intends. The writes that name a user other than <c>@me</c> are never
/// sent: they notify or expel whoever they name, so those parts are by hand.
/// </summary>
internal sealed class Ur205ThreadMembers : IProbeScenario
{
    private const string Members = "THREAD_MEMBERS_UPDATE";

    private const string ByHand =
        "PUT and DELETE …/thread-members/{user_id} are never sent, whoever the ID names: they notify and expel; do it by hand";

    /// <inheritdoc />
    public string Id => "UR-205";

    /// <inheritdoc />
    public string Title => "Threads: members (with UR-221)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildUsers | GatewayIntents.GuildMessages);
        var channel = scenario.TempTextChannel(g1, "ur205");
        var command = scenario.TempGuildCommand(g1, "ur221");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MEMBERS, GUILD_MESSAGES)").Connect(bot);

        var thread = PublicThread(scenario, "0.a", "a public thread of the bot", channel, "ur205");
        OwnMembership(scenario, bot, g1, thread);
        Archived(scenario, bot, g1, thread);
        scenario.Step("4.b", "add an unknown ID to the thread").NotAutomated(ByHand);
        scenario
            .Step("5", "a member of the thread leaves the guild")
            .NotAutomated("it takes an account out of the guild and invites it back, to observe that one event is absent: do it by hand");
        AddedByAnother(scenario, bot, g1, channel, operatorUser);
        InteractionInAThread(scenario, bot, g1, channel, command);
        OnATextChannel(scenario, channel);
        PinnedByAnother(scenario, bot, g1, channel, operatorUser);
        LeftByHand(scenario);

        scenario.Step("9.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("channels-create", 1, "no documented limit: Discord may rate-limit the creation of channels in a guild"),
            Cost.Note(
                "before the run: the bot of $G1 has (by its role or @everyone) View Channels, Manage Channels, Send Messages, Send Messages in Threads, Create Public Threads, Create Private Threads, Manage Threads and Read Message History; $Operator has Manage Threads and Pin Messages in $G1"
            )
        );
        scenario.Deviation("1: the thread the bot has not joined is one it created, then left by @me");
        scenario.Deviation(
            "2 and 3: the bot joins and leaves by @me in place of another member: the system messages of an addition and of a removal are read at 6 and 7, where $Operator is their author"
        );
        scenario.Deviation("6 and 7: one private thread; the loss of access of 7 is not made (see 7.a)");
        scenario.Deviation("UR-221 is joined: its steps are 221.1 to 221.8");
        scenario.Deviation("221.8 is run before 221.7, on one thread: the pin of $Operator makes the second member that the list needs");
    }

    // Steps 1, 4 and 2: the bot leaves, is seen out, joins by writing, then leaves and joins by @me, twice each.
    private static void OwnMembership(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref thread)
    {
        Leave(scenario, "1.a", "leave the thread", thread)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Removed(thread, scenario.Bot)));
        scenario
            .Step("4.a", "read the bot as a member of the thread: it is none (step 4 of the point)")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Expect(NotAMember().Or("still a member", Expect.Status(200)));
        // 1.r proves nothing without the departure, and neither the 204 of 1.a nor the 404 of 4.a gives a value to rest on.
        scenario
            .Step("1.b", "read the thread: the bot was its only member, none is left")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .CaptureIfMatched("id", out var left)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("member_count", Json.Is(0))
                    .Or("the thread still counts a member", Expect.Status(200).WithBody("member_count", Json.Is(1)))
            )
            .Observe("member count", "member_count");

        scenario
            .Step("1", "send a message in the thread the bot has left")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Json($$"""{"content": "probe ur205 joins"}""")
            .CaptureIfMatched("id", out var written)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Added(thread, scenario.Bot), Created(thread, 0))
                    .Or("the message comes first", other => other.InOrder(Created(thread, 0), Added(thread, scenario.Bot)))
                    .Or("writing does not join", other => other.InOrder(Created(thread, 0)).Never(Members))
            );
        scenario
            .Step("1.r", "read the bot as a member of the thread: it is one again")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{scenario.Bot}")
            .Needs(left)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("user_id", Json.Is(scenario.Bot))
                    .WithBody("id", Json.Is(thread))
                    .Or("writing does not join", NotAMember())
            )
            .Observe("thread member", "$");

        Leave(scenario, "2.a", "leave", thread)
            .Needs(written)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Removed(thread, scenario.Bot)));
        Leave(scenario, "2.b", "leave again: nothing changes", thread).ExpectDispatches(bot, window => Silent(window, guild, thread));
        Join(scenario, "2.c", "join", thread).ExpectDispatches(bot, window => window.Scope(guild).InOrder(Added(thread, scenario.Bot)));
        Join(scenario, "2.d", "join again: nothing changes", thread).ExpectDispatches(bot, window => Silent(window, guild, thread));
        scenario
            .Step("2.r", "read the messages of the thread: no system message for who joins or leaves on their own")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .Needs(written)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(written))
                    .WithBody("[1]", Json.Absent)
                    .Or("another message was written", Expect.Status(200).WithBody("[1]", Json.Present))
            )
            .Observe("newest message", "[0]");
        scenario.Step("2.x", "the same with another member, twice each").NotAutomated(ByHand);
    }

    // Step 3: the same on an archived thread.
    private static void Archived(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref thread)
    {
        scenario
            .Step("3.a", "archive the thread")
            .Rest(HttpMethod.Patch, $"/channels/{thread}")
            .Json($$"""{"archived": true}""")
            .CaptureIfMatched("id", out var archived)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        Leave(scenario, "3.b", "leave the archived thread", thread)
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Removed(thread, scenario.Bot))
                    .Or("no event on an archived thread", other => other.Never(Members))
            );
        Join(scenario, "3.c", "join the archived thread", thread)
            .Needs(archived)
            .Expect(Expect.Status(204).Or("refused: thread is archived", ThreadArchived()))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Added(thread, scenario.Bot))
                    .Never("THREAD_UPDATE")
                    .Or("joining unarchives", other => other.InOrder(Dispatch.Named("THREAD_UPDATE")))
                    .Or("no event on an archived thread", other => other.Never(Members))
            );
        scenario
            .Step("3.r", "read the thread: still archived")
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Needs(archived)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(true))
                    .Or("unarchived", Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(false)))
            )
            .Observe("thread metadata", "thread_metadata");
        scenario.Step("3.x", "the same with another member on the archived thread").NotAutomated(ByHand);
    }

    // Steps 6 and 7: $Operator adds the bot to a private thread it is not in, then removes it.
    private static void AddedByAnother(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref operatorUser)
    {
        scenario
            .Step("6.a", "a private thread of the bot")
            .Rest(HttpMethod.Post, $"/channels/{channel}/threads")
            .Json($$"""{"name": "probe-ur205-private-<run>", "type": 12}""")
            .Capture("id", out var secret)
            .Expect(Expect.Status(201).WithBody("type", Json.Is(12)));
        // Its own window, so that the departure cannot fall in the window of the gesture.
        Leave(scenario, "6.b", "leave it", secret)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Removed(secret, scenario.Bot)));

        scenario
            .Step("6", "$Operator adds the bot to the private thread")
            .Human(
                $"with your own account, open the thread probe-ur205-private-… of {channel} in $G1 and add the bot to it from its member list (not by mentioning it)",
                HumanCompletion.Event(Added(secret, scenario.Bot)).On(bot)
            )
            .Capture("id", out var added)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(AddedTo(secret), Added(secret, scenario.Bot))
                    .Or("the members first", other => other.InOrder(Added(secret, scenario.Bot), AddedTo(secret)))
                    .Or("THREAD_CREATE with newly_created", other =>
                        other.InOrder(Dispatch.Named("THREAD_CREATE").Where("newly_created", Json.Is(true)))
                    )
                    .Or("no THREAD_CREATE", other => other.InOrder(Added(secret, scenario.Bot)).Never("THREAD_CREATE"))
            );
        SystemMessage(
            scenario,
            "6.r",
            "read the system message of the addition (type 1)",
            secret,
            1,
            operatorUser,
            added,
            Expect.Status(200).WithBody("$", Json.CountAtMost(0))
        );

        scenario
            .Step("7", "$Operator removes the bot from the thread")
            // The completion cites what step 6 captured: without the addition, nothing is asked.
            .Human(
                $"with your own account, remove the bot from the thread probe-ur205-private-… of {channel} in $G1 (member list of the thread > the bot > Remove)",
                HumanCompletion.Event(Removed(added, scenario.Bot)).On(bot)
            )
            .Capture("id", out var removed)
            .ExpectDispatches(bot, window => window.Scope(guild).InOrder(Removed(added, scenario.Bot)));
        // The thread already holds the message of the addition: without one of the removal, that one is still the newest.
        SystemMessage(
            scenario,
            "7.r",
            "read the system message of the removal (type 2)",
            secret,
            2,
            operatorUser,
            removed,
            Expect.Status(200).WithBody("[0].type", Json.Is(1))
        );
        scenario
            .Step("7.a", "the bot loses View Channel on the parent while it is in a thread")
            .NotAutomated(
                "the bot would have to deny itself View Channel on the channel, and could then neither give it back nor delete the channel: do it by hand"
            );
    }

    // UR-221, step 1: a response and a followup of an interaction in a thread the bot is not in.
    private static void InteractionInAThread(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref command)
    {
        var app = scenario.Application;
        var quiet = PublicThread(scenario, "221.1a", "a public thread for the command", channel, "ur221-command");
        Leave(scenario, "221.1b", "leave it", quiet);
        scenario
            .Step("221.1c", "witness: the bot is not a member")
            .Rest(HttpMethod.Get, $"/channels/{quiet}/thread-members/{scenario.Bot}")
            .Expect(NotAMember().Or("still a member", Expect.Status(200)));
        scenario
            .Step("221.1", "$Operator runs the command in the thread")
            .Human(
                $"in $G1, open the thread probe-ur221-command-… of {channel} and run {command} there",
                HumanCompletion.Command(command).In(quiet).On(bot)
            )
            .Capture("id", out var id)
            .CaptureSecret("token", "interaction-token", out var token);
        scenario
            .Step("221.1d", "respond with a message")
            .Rest(HttpMethod.Post, $"/interactions/{id}/{token}/callback", ProbeAuth.None)
            .Needs(id)
            .Json($$$"""{"type": 4, "data": {"content": "probe ur221 response"}}""")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => NotJoined(window, guild, quiet, scenario.Bot));
        scenario
            .Step("221.1e", "send a followup")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Needs(id)
            .Json($$"""{"content": "probe ur221 followup"}""")
            .CaptureIfMatched("id", out var followed)
            .Expect(Expect.Status(200))
            .ExpectDispatches(bot, window => NotJoined(window, guild, quiet, scenario.Bot));
        scenario
            .Step("221.1r", "read the bot as a member of the thread: still none")
            .Rest(HttpMethod.Get, $"/channels/{quiet}/thread-members/{scenario.Bot}")
            .Needs(followed)
            .Expect(NotAMember().Or("answering an interaction joins the thread", Expect.Status(200)));
    }

    // UR-221, step 2: the routes of the members on a channel that is not a thread.
    private static void OnATextChannel(ScenarioBuilder scenario, Ref channel)
    {
        scenario
            .Step("221.2a", "list the thread members of the text channel")
            .Rest(HttpMethod.Get, $"/channels/{channel}/thread-members")
            .Expect(NotAThread().Or("an empty list", Expect.Status(200)));
        scenario
            .Step("221.2b", "read the bot as a thread member of the text channel")
            .Rest(HttpMethod.Get, $"/channels/{channel}/thread-members/{scenario.Bot}")
            .Expect(NotAThread().Or("not a member", NotAMember()).Or("accepted", Expect.Status(200)));
        scenario
            .Step("221.2c", "join the text channel as a thread")
            .Rest(HttpMethod.Put, $"/channels/{channel}/thread-members/@me")
            .Expect(NotAThread().Or("accepted", Expect.Status(204)));
        scenario
            .Step("221.2d", "leave the text channel as a thread")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/thread-members/@me")
            .Expect(NotAThread().Or("accepted", Expect.Status(204)));
    }

    // UR-221, steps 8 then 7, with one gesture: does a pin make a member, and does limit page the list without with_member?
    private static void PinnedByAnother(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel, Ref operatorUser)
    {
        var thread = PublicThread(scenario, "221.8a", "a public thread of the bot for the pin", channel, "ur221-pin");
        var message = Message(scenario, "221.8b", "a message of the bot there", thread, "ur221 pin");
        scenario
            .Step("221.8w", "witness: $Operator is not a member of the thread")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{operatorUser}")
            .Expect(NotAMember().Or("already a member", Expect.Status(200)))
            .Precondition("221.8", "221.8r", "221.7a", "221.7b");

        // The message of this pin, by this account: no other change of the thread ends the gesture.
        var pinned = Dispatch
            .Named("MESSAGE_CREATE")
            .Where("channel_id", Json.Is(thread))
            .Where("type", Json.Is(6))
            .Where("author.id", Json.Is(operatorUser))
            .Where("message_reference.message_id", Json.Is(message));
        scenario
            .Step("221.8", "$Operator pins a message of the thread, and does nothing else there")
            .Human(
                $"with your own account, open the thread probe-ur221-pin-… of {channel} in $G1 and pin the message \"probe ur221 pin\"; write nothing there and do not press Join",
                HumanCompletion.Event(pinned).On(bot)
            )
            .Capture("id", out var system)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(guild)
                    .InOrder(Added(thread, operatorUser), pinned)
                    .Or("the message of the pin first", other => other.InOrder(pinned, Added(thread, operatorUser)))
                    .Or("pinning does not join", other => other.InOrder(pinned).Never(Added(thread, operatorUser)))
            );
        scenario
            .Step("221.8r", "read $Operator as a member of the thread: the pin made it one")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members/{operatorUser}")
            .Needs(system)
            .CaptureIfMatched("user_id", out var joined)
            .Expect(Expect.Status(200).WithBody("user_id", Json.Is(operatorUser)).Or("pinning does not join", NotAMember()));
        scenario
            .Step("221.7a", "list the members with limit=1: both, the limit is ignored")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members")
            .Query("limit", "1")
            .Needs(joined)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[1]", Json.Present)
                    .WithBody("[2]", Json.Absent)
                    .Or("limit applies without with_member", Expect.Status(200).WithBody("[1]", Json.Absent))
            )
            .Observe("thread members", "$");
        scenario
            .Step("221.7b", "the same with with_member=true: one")
            .Rest(HttpMethod.Get, $"/channels/{thread}/thread-members")
            .Query("limit", "1")
            .Query("with_member", "true")
            .Needs(joined)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].member", Json.Present)
                    .WithBody("[1]", Json.Absent)
                    .Or("limit ignored with with_member", Expect.Status(200).WithBody("[1]", Json.Present))
            )
            .Observe("thread members", "$");
    }

    // UR-221, steps 3 to 6: they all name a user other than @me.
    private static void LeftByHand(ScenarioBuilder scenario)
    {
        scenario.Step("221.3", "add a member of the guild who cannot view the parent channel").NotAutomated(ByHand);
        scenario.Step("221.4", "without Manage Threads, remove then add the bot by its ID").NotAutomated(ByHand);
        scenario.Step("221.5", "without Send Messages in Threads, add an unknown user").NotAutomated(ByHand);
        scenario.Step("221.6", "on a private thread of another, not invitable, add who is already a member").NotAutomated(ByHand);
    }

    private static void SystemMessage(
        ScenarioBuilder scenario,
        string number,
        string title,
        Ref thread,
        int type,
        Ref author,
        Ref gesture,
        RestExpectation none
    ) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .Needs(gesture)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(type))
                    .WithBody("[0].author.id", Json.Is(author))
                    .WithBody("[0].mentions[0].id", Json.Is(scenario.Bot))
                    .Or("no such system message", none)
            )
            .Observe("system message", "[0]");

    private static StepBuilder Leave(ScenarioBuilder scenario, string number, string title, Ref thread) =>
        scenario.Step(number, title).Rest(HttpMethod.Delete, $"/channels/{thread}/thread-members/@me").Expect(Expect.Status(204));

    private static StepBuilder Join(ScenarioBuilder scenario, string number, string title, Ref thread) =>
        scenario.Step(number, title).Rest(HttpMethod.Put, $"/channels/{thread}/thread-members/@me").Expect(Expect.Status(204));

    private static RestExpectation NotAMember() => Expect.Status(404).Code(10007);

    private static RestExpectation NotAThread() => Expect.Status(400).Code(50024);

    private static RestExpectation ThreadArchived() => Expect.Status(400).Code(50083);

    private static DispatchMatcher Added(Ref thread, Ref bot) =>
        Dispatch.Named(Members).Where("id", Json.Is(thread)).Where("added_members[0].user_id", Json.Is(bot));

    private static DispatchMatcher Removed(Ref thread, Ref bot) =>
        Dispatch.Named(Members).Where("id", Json.Is(thread)).Where("removed_member_ids[0]", Json.Is(bot));

    private static DispatchMatcher AddedTo(Ref thread) =>
        Dispatch.Named("THREAD_CREATE").Where("id", Json.Is(thread)).Where("newly_created", Json.Absent).Where("member", Json.Present);

    private static DispatchMatcher Created(Ref thread, int type) =>
        Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(thread)).Where("type", Json.Is(type));

    private static void Silent(DispatchWindowBuilder window, Ref guild, Ref thread)
    {
        var changed = Dispatch.Named(Members).Where("id", Json.Is(thread));
        window
            .Scope(guild)
            .Never(changed)
            .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
            .Or("THREAD_MEMBERS_UPDATE sent anyway", other => other.InOrder(changed));
    }

    private static void NotJoined(DispatchWindowBuilder window, Ref guild, Ref thread, Ref bot) =>
        window
            .Scope(guild)
            .Never(Added(thread, bot))
            .Window(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(15))
            .Or("the bot joins the thread", other => other.InOrder(Added(thread, bot)));
}
