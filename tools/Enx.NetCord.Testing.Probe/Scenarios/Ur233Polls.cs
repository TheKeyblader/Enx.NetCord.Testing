using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.UrBotView;
using static Enx.NetCord.Testing.Probe.Scenarios.UrPermissions;
using static Enx.NetCord.Testing.Probe.Scenarios.UrThreads;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-233: polls, their edit, their end, their voters and their votes (ADR 0021, hypotheses P1 to P23), and the polls of the
/// routes of an interaction (step 11). A bot does not vote: the
/// votes are gestures of <c>Users:Operator</c> and <c>Users:Second</c>. The tool never ends a poll (<c>expire</c> posts a message
/// that mentions its author, a guard of ADR 0015): the end is observed on a poll the operator ends, and on the natural end of polls
/// of one hour, in the steps 3 and 4 that only <c>--steps</c> sends. Step 12 gives an answer a custom animated emoji of the run by
/// its ID alone; the result message of such a poll is read at the natural end of a second poll of 3.
/// </summary>
internal sealed class Ur233Polls : IProbeScenario
{
    private const string VoteAdded = "MESSAGE_POLL_VOTE_ADD";
    private const string VoteRemoved = "MESSAGE_POLL_VOTE_REMOVE";
    private const string Button = "probe_ur233";
    private const int Loading = 1 << 7;

    private const string Conversion =
        """{"flags":32768,"content":null,"poll":null,"components":[{"type":10,"content":"probe ur233 converted"}]}""";

    private static readonly TimeSpan NaturalEnd = TimeSpan.FromMinutes(62);

    /// <inheritdoc />
    public string Id => "UR-233";

    /// <inheritdoc />
    public string Title => "Polls: edit, end, voters and votes";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var operatorUser = scenario.User("Operator");
        var second = scenario.User("Second");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessagePolls);
        var room = scenario.TempTextChannel(g1, "ur233", replaces: "CH1");
        var command = scenario.TempGuildCommand(g1, "ur233");
        var hiding = scenario.TempRole(g1, "ur233-hide");

        DeclareCostsAndDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES, GUILD_MESSAGE_POLLS)").Connect(bot);
        var botRole = OwnRole(scenario, "0.a", g1);
        var limited = NotAdministrator(scenario, "0.b", g1, botRole);
        scenario
            .Step("0.c", "guard: the role of the bot is above the role of the run")
            .Rest(HttpMethod.Get, $"/guilds/{g1}/roles")
            .Needs(botRole)
            .CaptureIfMatched("[0].id", out var above)
            .Expect(Expect.Status(200).WithBody("$", Json.RoleAbove(botRole, hiding)));

        Edits(scenario, room);
        Combinations(scenario, g1, room, operatorUser, out var rich);
        Voters(scenario, g1, room, limited);
        Branch(scenario, room);
        Interaction(scenario, bot, room, command);
        Followups(scenario, bot, room, command);
        Click(scenario, room, rich);
        ByTheOperator(scenario, bot, room, operatorUser);
        Votes(scenario, bot, room, operatorUser, second);
        Unseen(scenario, bot, g1, hiding, operatorUser, limited, above);
        Archived(scenario, bot, room, operatorUser);
        AnswerEmoji(scenario, g1, room);
        Expiry(scenario, bot, g1, operatorUser);

        scenario.Step("13.disconnect", "close the Gateway connection").Disconnect(bot);
    }

    private static void DeclareCostsAndDeviations(ScenarioBuilder scenario)
    {
        scenario.Costs(
            Cost.Quota("guild role creations", 1, "about 250 role creations per 48 h and guild, refusals included"),
            Cost.Note(
                "before the run: the bot of $G1 has ONE role, WITHOUT Administrator, with View Channels, Manage Channels, Manage Roles, Manage Webhooks, Send Messages, Send Polls, Embed Links, Attach Files, Read Message History, Create Public Threads, Send Messages in Threads and Create Expressions; $Operator and $Second are members of $G1 who can see its channels and vote; $Operator accepts a direct message of the bot; the Message Content intent of the portal is on, so that the REST reads show the poll of $Operator"
            ),
            Cost.Note("6 writes one poll in the direct message of $Operator and deletes it at the end"),
            Cost.Note(
                "12.0 and, on request, 3.e create one animated emoji in $G1 (a free animated slot), deleted at the end; without Create Expressions 12, 12.r and 12.w are not sent, nor 3.b0, 3.b, 3.v and 3.f"
            )
        );
        scenario.CostsOf(Cost.Quota("guild emoji creates", 1, "a quota of its own per guild"), "12.0", "3.e");
        scenario.CostsOf(
            Cost.Note("steps 3 and 4 are sent on request only (--steps 0.connect,3,4): they wait 62 minutes for polls of one hour to end"),
            "3.w"
        );
        scenario.Deviation(
            "the tool never sends POST …/polls/…/expire (guard of ADR 0015): 2, the expire of 3 and of 10 are by hand; the end is read on a poll $Operator ends (2.e) and on the natural ends (3, 4)"
        );
        scenario.Deviation(
            "7: only answers/1 is read, since the guard takes another number in a path for an ID: answers/5 and answers/11 are by hand"
        );
        scenario.Deviation("7: the voter order is read on two votes for the same answer, then after $Operator votes again");
        scenario.Deviation("1: the response with a poll is a deferred response to which PATCH @original adds the poll (P4)");
        scenario.Deviation("8: the silence in a channel the bot does not see is taken through a temporary role of the run");
        scenario.Deviation(
            "11: its two ephemeral polls use the gestures of 5 and of 1, its callback 7 is 1.o; the command is run twice more, once deferred in public (11.f, then 11.e and 11.g, each once a read shows the response still pending) and once answered with a text (11.d)"
        );
        scenario.Deviation(
            "12: the emoji is one the run creates in $G1; its poll is neither voted nor ended: the result message is read on the natural end of a second poll of 3, whose answer a carries such an emoji (3.e, 3.b0, 3.b, 3.v and 3.f, on request)"
        );
        scenario.Deviation("12.u and 12.w are added: an emoji ID that does not exist, and the emoji of the run with another name");
    }

    private static string PollObject(string question) =>
        "{\"question\":{\"text\":\"probe ur233 "
        + question
        + "\"},\"answers\":[{\"poll_media\":{\"text\":\"a\"}},{\"poll_media\":{\"text\":\"b\"}}],\"duration\":1}";

    private static ProbeJson PollBody(string question) => ProbeJson.FromLiteral("{\"poll\":" + PollObject(question) + "}");

    private static Ref Poll(ScenarioBuilder scenario, string number, string title, Ref channel, string question, params Ref[] needs)
    {
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Needs(needs)
            .Json(PollBody(question))
            .Capture("id", out var message, Label("poll", number))
            .Expect(Expect.Status(200).WithBody("poll.question.text", Json.Is("probe ur233 " + question)));
        return message;
    }

    private static RestExpectation CannotEdit() => Expect.Status(400).Code(520003).Or("the edit is accepted", Expect.Status(200));

    // Step 1: the edit of a poll message by the bot and by the token of its webhook (P1 to P3).
    private static void Edits(ScenarioBuilder scenario, Ref room)
    {
        var poll = Poll(scenario, "1.0", "a poll of the bot", room, "edit");
        Edit(scenario, "1.a", "PATCH content", room, poll, """{"content":"probe ur233"}""");
        Edit(scenario, "1.b", "PATCH flags only (SUPPRESS_EMBEDS)", room, poll, """{"flags":4}""");
        Edit(scenario, "1.c", "PATCH {}", room, poll, """{}""");
        scenario
            .Step("1.d", "PATCH with flags that are not a number: which refusal comes first")
            .Rest(HttpMethod.Patch, $"/channels/{room}/messages/{poll}")
            .Json($$"""{"flags":"x"}""")
            .Expect(Expect.Status(400).Code(50035).Or("the poll is judged first", Expect.Status(400).Code(520003)))
            .Observe("error", "errors");
        Edit(scenario, "1", "PATCH that turns it into a components V2 message, last: it would take the poll away", room, poll, Conversion);

        var (webhook, token) = Webhook(scenario, "1.w0", "a webhook of the channel", room, "ur233");
        scenario
            .Step("1.w1", "a poll of the webhook")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{token}", ProbeAuth.None)
            .Query("wait", "true")
            .Json(PollBody("webhook"))
            .Capture("id", out var posted)
            .Expect(Expect.Status(200).WithBody("poll.question.text", Json.Is("probe ur233 webhook")));
        scenario
            .Step("1.w", "PATCH content by the token of the webhook")
            .Rest(HttpMethod.Patch, $"/webhooks/{webhook}/{token}/messages/{posted}", ProbeAuth.None)
            .Json($$"""{"content":"probe ur233"}""")
            .Expect(CannotEdit())
            .Observe("error message", "message");
    }

    private static void Edit(ScenarioBuilder scenario, string number, string title, Ref channel, Ref message, string body) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{message}")
            .Json(ProbeJson.FromLiteral(body))
            .Expect(CannotEdit())
            .Observe("error message", "message")
            .Observe("poll after", "poll");

    // Step 6: what goes with a poll, and where a poll may be sent (P6, P7).
    private static void Combinations(ScenarioBuilder scenario, Ref guild, Ref room, Ref operatorUser, out Ref rich)
    {
        RestExpectation Sent() =>
            Expect
                .Status(200)
                .WithBody("poll.question.text", Json.Present)
                .Or("refused: a form error", Expect.Status(400).Code(50035))
                .Or("refused: polls not available in this channel", Expect.Status(400).Code(520002))
                .Or("another refusal", Expect.Status(400));

        scenario
            .Step("6", "a poll with content, an embed, a file and a row of components")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json(
                ProbeJson.FromLiteral(
                    "{\"content\":\"probe ur233\",\"embeds\":[{\"description\":\"probe\"}],\"components\":[{\"type\":1,\"components\":[{\"type\":2,\"style\":2,\"label\":\"probe ur233\",\"custom_id\":\""
                        + Button
                        + "\"}]}],\"poll\":"
                        + PollObject("rich")
                        + "}"
                )
            )
            .Files(ProbeFile.Text("probe.txt", "probe"))
            .Capture("id", out rich)
            .Expect(Sent())
            .Observe("error", "errors");
        scenario
            .Step("6.b", "a reply that carries a poll")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Needs(rich)
            .Json(
                $$$"""{"message_reference":{"message_id":{{{rich}}} },"poll":{"question":{"text":"probe ur233 reply"},"answers":[{"poll_media":{"text":"a"} }],"duration":1} }"""
            )
            .Expect(Sent())
            .Observe("error", "errors");

        var news = Channel(
            scenario,
            "6.n0",
            "an announcement channel (needs Community)",
            guild,
            $$"""{"name":"probe-ur233-news-<run>","type":5}"""
        );
        PollIn(scenario, "6.n", "a poll in an announcement channel", news, "news").Expect(Sent());
        var stage = Channel(
            scenario,
            "6.s0",
            "a stage channel (needs Community)",
            guild,
            $$"""{"name":"probe-ur233-stage-<run>","type":13}"""
        );
        PollIn(scenario, "6.s", "a poll in the chat of a stage channel", stage, "stage").Expect(Sent());
        var thread = PublicThread(scenario, "6.t0", "a public thread", room, "ur233-thread");
        PollIn(scenario, "6.t", "a poll in a thread", thread, "thread").Expect(Sent());
        scenario
            .Step("6.d0", "open the direct message of $Operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            .Expect(Expect.Status(200));
        PollIn(scenario, "6.d", "a poll in a direct message", dm, "dm")
            .CaptureIfCreated("id", out var direct)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}/messages/{direct}")
            .Expect(Sent());
    }

    private static StepBuilder PollIn(ScenarioBuilder scenario, string number, string title, Ref channel, string question) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(PollBody(question))
            .Observe("error", "errors");

    // Step 7, without a vote (P19).
    private static void Voters(ScenarioBuilder scenario, Ref guild, Ref room, Ref limited)
    {
        var poll = Poll(scenario, "7.0", "a poll nobody votes in", room, "voters");
        scenario
            .Step("7.a", "the voters of its first answer")
            .Rest(HttpMethod.Get, $"/channels/{room}/polls/{poll}/answers/{scenario.Unknown}")
            .Expect(Expect.Status(200).WithBody("users", Json.Empty).Or("unknown", Expect.Status(404)));
        scenario
            .Step("7.b", "answers/5 of a poll of two answers, then answers/11")
            .NotAutomated(
                "the guard takes a number other than 1 in a path for an ID: send GET /channels/{channel}/polls/{message}/answers/5 and /answers/11 by hand with the bot token; the fake answers 200 with an empty list, then 400 50035"
            );
        var plain = Message(scenario, "7.c0", "a message without a poll", room, "ur233 plain");
        scenario
            .Step("7.c", "the voters of a message without a poll")
            .Rest(HttpMethod.Get, $"/channels/{room}/polls/{plain}/answers/{scenario.Unknown}")
            .Expect(
                Expect
                    .Status(404)
                    .Code(10008)
                    .Or("not a poll message", Expect.Status(400).Code(520006))
                    .Or("an empty list", Expect.Status(200))
            )
            .Observe("error message", "message");

        var blind = Channel(
            scenario,
            "7.d0",
            "a channel where the bot has no Read Message History",
            guild,
            $$$"""{"name":"probe-ur233-blind-<run>","type":0,"permission_overwrites":[{"id":{{{scenario.Bot}}},"type":1,"deny":{{{new PermissionMask(
                ReadMessageHistory
            )}}}}]}""",
            limited
        );
        var unread = Poll(scenario, "7.d1", "a poll of the bot in it", blind, "blind");
        scenario
            .Step("7.d2", "witness: the history is withheld")
            .Rest(HttpMethod.Get, $"/channels/{blind}/messages")
            .Needs(unread)
            .Expect(Expect.Status(200).WithBody("[0]", Json.Absent).Or("refused", Expect.Status(403).Code(50013)))
            .Observe("error message", "message");
        scenario
            .Step("7.d", "its voters without Read Message History")
            .Rest(HttpMethod.Get, $"/channels/{blind}/polls/{unread}/answers/{scenario.Unknown}")
            .Needs(unread)
            .Expect(
                Expect
                    .Status(200)
                    .Or("missing permissions", Expect.Status(403).Code(50013))
                    .Or("missing access", Expect.Status(403).Code(50001))
            )
            .Observe("error message", "message");
    }

    // Step 10: the thread started from a poll message.
    private static void Branch(ScenarioBuilder scenario, Ref room)
    {
        var poll = Poll(scenario, "10.0", "a poll to start a thread from", room, "starter");
        FromMessage(scenario, "10.a", "start a thread from it", room, poll, "ur233-starter")
            .Capture("id", out var thread)
            .Expect(Expect.Status(201));
        scenario
            .Step("10.b", "read the thread: its first message is of type 21")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .CaptureIfMatched("[0].id", out var starter)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(21)))
            .Observe("starter message", "[0]");
        scenario
            .Step("10", "the voters of the starter message")
            .Rest(HttpMethod.Get, $"/channels/{thread}/polls/{starter}/answers/{scenario.Unknown}")
            .Needs(starter)
            .Expect(Expect.Status(404).Code(10008).Or("the voters of the source poll", Expect.Status(200)))
            .Observe("error message", "message");
        scenario
            .Step("10.e", "expire the starter message")
            .NotAutomated(
                "expire is never sent by the tool: send POST /channels/{thread}/polls/{starter message}/expire by hand with the bot token; the fake answers 400 520006"
            );
    }

    // Steps 1 (@original), 5: one slash command of the operator.
    private static void Interaction(ScenarioBuilder scenario, GatewayHandle bot, Ref room, Ref command)
    {
        var app = scenario.Application;
        scenario
            .Step("5.run", "$Operator runs the command")
            .Human($"In {room}, run {command}. The answer comes from the next steps.", HumanCompletion.Command(command).On(bot).In(room))
            .Capture("id", out var interaction)
            .CaptureSecret("token", "interaction-token", out var token);
        scenario
            .Step("5", "respond with an ephemeral poll")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral("{\"type\":4,\"data\":{\"flags\":64,\"poll\":" + PollObject("ephemeral") + "}}"))
            .Expect(Expect.Status(400).Code(50035).Or("accepted", Expect.Status(204)))
            .Observe("error", "errors");
        scenario
            .Step("1.i", "defer the response")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback", ProbeAuth.None)
            .Json($$"""{"type":5}""")
            .Expect(Expect.Status(204).Or("5 was accepted: already answered", Expect.Status(400).Code(40060)));
        scenario
            .Step("1.j", "PATCH @original adds a poll to the deferred response")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
            .Json(PollBody("deferred"))
            .CaptureIfMatched("id", out var original)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.question.text", Json.Is("probe ur233 deferred"))
                    .Or("the poll is ignored", Expect.Status(200))
                    .Or("refused", Expect.Status(400))
            )
            .Observe("error", "errors");

        foreach (
            var (number, title, body) in (ReadOnlySpan<(string, string, string)>)
                [
                    ("1.k", "PATCH @original content", """{"content":"probe ur233"}"""),
                    ("1.l", "PATCH @original flags only", """{"flags":4}"""),
                    ("1.m", "PATCH @original {}", """{}"""),
                    ("1.n", "PATCH @original that turns it into a components V2 message", Conversion),
                ]
        )
        {
            scenario
                .Step(number, title)
                .Rest(HttpMethod.Patch, $"/webhooks/{app}/{token}/messages/@original", ProbeAuth.None)
                .Needs(original)
                .Json(ProbeJson.FromLiteral(body))
                .KeepAllowedMentions()
                .Expect(CannotEdit())
                .Observe("error message", "message")
                .Observe("poll after", "poll");
        }

        scenario
            .Step("11.a", "an ephemeral followup with a poll")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{token}", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral("{\"flags\":64,\"poll\":" + PollObject("followup") + "}"))
            .Expect(PollRefused())
            .Observe("error", "errors");
    }

    // Step 11: the followups and edits of a response still pending, then of one already shown, each on its own run of the command.
    private static void Followups(ScenarioBuilder scenario, GatewayHandle bot, Ref room, Ref command)
    {
        var app = scenario.Application;
        scenario
            .Step("11.run", "$Operator runs the command again: its response stays pending")
            .Human(
                $"In {room}, run {command} a second time. The answer comes from the next steps.",
                HumanCompletion.Command(command).On(bot).In(room)
            )
            .Capture("id", out var deferred)
            .CaptureSecret("token", "interaction-token", out var deferredToken);
        scenario
            .Step("11.f0", "defer the response, in public")
            .Rest(HttpMethod.Post, $"/interactions/{deferred}/{deferredToken}/callback", ProbeAuth.None)
            .Json($$"""{"type":5}""")
            .Expect(Expect.Status(204));
        scenario
            .Step("11.f", "its first followup: an ephemeral poll")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{deferredToken}", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral("{\"flags\":64,\"poll\":" + PollObject("first followup") + "}"))
            .Expect(PollRefused())
            .Observe("error", "errors")
            .Observe("flags", "flags");
        var pending = Pending(scenario, "11.e0", app, deferredToken);
        scenario
            .Step("11.e", "PATCH @original of the pending response with a poll and the components V2 flag")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{deferredToken}/messages/@original", ProbeAuth.None)
            .Needs(pending)
            .Json(
                ProbeJson.FromLiteral(
                    "{\"flags\":32768,\"components\":[{\"type\":10,\"content\":\"probe ur233\"}],\"poll\":" + PollObject("v2") + "}"
                )
            )
            .Expect(PollRefused())
            .Observe("error", "errors");
        var still = Pending(scenario, "11.g0", app, deferredToken);
        scenario
            .Step("11.g1", "edit the pending message by the route of the channel")
            .Rest(HttpMethod.Patch, $"/channels/{room}/messages/{still}")
            .Needs(still)
            .Json($$"""{"content":"probe ur233 pending"}""")
            .CaptureIfMatched("id", out var edited)
            .Expect(Expect.Status(200))
            .Observe("error message", "message");
        scenario
            .Step("11.g", "a followup with a poll alone: it completes the response")
            .Rest(HttpMethod.Post, $"/webhooks/{app}/{deferredToken}", ProbeAuth.None)
            .Needs(edited)
            .Json(PollBody("completed"))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(still))
                    .WithBody("poll.question.text", Json.Is("probe ur233 completed"))
                    .Or("a message of its own", Expect.Status(200).WithBody("poll.question.text", Json.Present))
                    .Or("the poll is ignored", Expect.Status(200))
                    .Or("refused", Expect.Status(400))
            )
            .Observe("error", "errors")
            .Observe("flags", "flags");

        scenario
            .Step("11.run2", "$Operator runs the command once more: its response is shown")
            .Human(
                $"In {room}, run {command} a third time. The answer comes from the next steps.",
                HumanCompletion.Command(command).On(bot).In(room)
            )
            .Capture("id", out var shown)
            .CaptureSecret("token", "interaction-token", out var shownToken);
        scenario
            .Step("11.d0", "answer with a text")
            .Rest(HttpMethod.Post, $"/interactions/{shown}/{shownToken}/callback", ProbeAuth.None)
            .Json($$$"""{"type":4,"data":{"content":"probe ur233 shown"} }""")
            .Expect(Expect.Status(204));
        scenario
            .Step("11.d", "PATCH @original with a poll on the response already shown")
            .Rest(HttpMethod.Patch, $"/webhooks/{app}/{shownToken}/messages/@original", ProbeAuth.None)
            .Json(ProbeJson.FromLiteral("{\"content\":\"probe ur233 edited\",\"poll\":" + PollObject("shown") + "}"))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("content", Json.Is("probe ur233 edited"))
                    .WithBody("poll", Json.AbsentOrNull)
                    .Or("the poll is added", Expect.Status(200).WithBody("poll.question.text", Json.Present))
                    .Or("refused as the edit of a poll message", Expect.Status(400).Code(520003))
                    .Or("refused: a form error", Expect.Status(400).Code(50035))
            )
            .Observe("error", "errors");
    }

    // A pending (loading) response: what follows only means something while it is one.
    private static Ref Pending(ScenarioBuilder scenario, string number, Ref application, SecretRef token)
    {
        scenario
            .Step(number, "read the response: still pending")
            .Rest(HttpMethod.Get, $"/webhooks/{application}/{token}/messages/@original", ProbeAuth.None)
            .CaptureIfMatched("id", out var pending, Label("pending", number))
            .Expect(Expect.Status(200).WithBody("flags", Json.AnyBit(Loading)).Or("already completed", Expect.Status(200)))
            .Observe("flags", "flags");
        return pending;
    }

    private static RestExpectation PollRefused() =>
        Expect
            .Status(400)
            .Code(50035)
            .FieldErrorPresent("poll")
            .Or("another form error", Expect.Status(400).Code(50035))
            .Or("accepted", Expect.Status(200));

    // Step 1, callback 7 on a poll message (P3): the button of the poll of 6.
    private static void Click(ScenarioBuilder scenario, Ref room, Ref rich)
    {
        scenario
            .Step("1.o0", "$Operator clicks the button under a poll")
            .Human(
                $"In {room}, click the button \"probe ur233\" under the poll \"probe ur233 rich\"; the next steps answer it, and a message only you see may stay thinking.",
                HumanCompletion.Component(Button).In(room)
            )
            .Needs(rich)
            .Capture("id", out var click)
            .CaptureSecret("token", "interaction-token", out var clickToken);
        scenario
            .Step("1.o", "respond with callback 7, which updates the poll message")
            .Rest(HttpMethod.Post, $"/interactions/{click}/{clickToken}/callback", ProbeAuth.None)
            .Needs(click)
            .Json($$$"""{"type":7,"data":{"content":"probe ur233 updated"} }""")
            .Expect(Expect.Status(400).Code(520003).Or("accepted", Expect.Status(204)))
            .Observe("error message", "message");
        // The refused callback 7 leaves the click unanswered: it takes the ephemeral deferred response of 11.
        scenario
            .Step("11.b0", "defer the response to the click, ephemeral")
            .Rest(HttpMethod.Post, $"/interactions/{click}/{clickToken}/callback", ProbeAuth.None)
            .Needs(click)
            .Json($$$"""{"type":5,"data":{"flags":64} }""")
            .Expect(Expect.Status(204).Or("7 was accepted: already answered", Expect.Status(400).Code(40060)));
        scenario
            .Step("11.b", "PATCH @original adds a poll to the ephemeral deferred response")
            .Rest(HttpMethod.Patch, $"/webhooks/{scenario.Application}/{clickToken}/messages/@original", ProbeAuth.None)
            .Needs(click)
            .Json(PollBody("ephemeral deferred"))
            .Expect(PollRefused())
            .Observe("error", "errors");
    }

    // Steps 2 and 3: a poll of another account, which its author ends (P2, P11 to P14).
    private static void ByTheOperator(ScenarioBuilder scenario, GatewayHandle bot, Ref room, Ref operatorUser)
    {
        scenario
            .Step("2", "expire a message without a poll, a poll already ended, the poll of another account")
            .NotAutomated(
                "expire is never sent by the tool: send POST …/polls/{message}/expire by hand with the bot token on a plain message of the bot, on the poll 2.h after 2.e, and on a poll of $Operator; the fake answers 400 520006, 400 520001 (on a poll of the bot already ended), 403 50005"
            );
        scenario
            .Step("2.h", "$Operator creates a poll")
            .Human(
                $"In {room}, create a poll yourself (the + button > Create Poll): any question, two answers, duration 1 hour.",
                HumanCompletion
                    .Event(Dispatch.Named("MESSAGE_CREATE").Where("channel_id", Json.Is(room)).Where("author.id", Json.Is(operatorUser)))
                    .On(bot)
            )
            .Capture("id", out var theirs);
        scenario
            .Step("2.p", "read it back: what follows is only done on a poll")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{theirs}")
            .Needs(theirs)
            .CaptureIfMatched("id", out var poll, "theirPoll")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.question", Json.Present)
                    .Or("no poll: another message than the one asked, or the Message Content intent is off", Expect.Status(200))
            );
        scenario
            .Step("2.b", "the bot edits the poll of $Operator: which refusal comes first")
            .Rest(HttpMethod.Patch, $"/channels/{room}/messages/{poll}")
            .Needs(poll)
            .Json($$"""{"content":"probe ur233"}""")
            .Expect(Expect.Status(400).Code(520003).Or("the message of another account", Expect.Status(403).Code(50005)))
            .Observe("error message", "message");

        var updated = Dispatch
            .Named("MESSAGE_UPDATE")
            .Where("id", Json.Is(poll))
            .Where("channel_id", Json.Is(room))
            .Observing("edited_timestamp", "poll.expiry", "poll.results");
        var result = Dispatch
            .Named("MESSAGE_CREATE")
            .Where("type", Json.Is(46))
            .Where("message_reference.message_id", Json.Is(poll))
            .Where("channel_id", Json.Is(room))
            .Observing("flags", "mentions", "message_reference", "referenced_message");
        scenario
            .Step("2.e", "$Operator ends its poll")
            .Human(
                $"In {room}, open the menu of YOUR poll and choose End Poll.",
                HumanCompletion
                    .Event(Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(46)).Where("message_reference.message_id", Json.Is(poll)))
                    .On(bot)
            )
            .Needs(poll)
            .Capture("id", out var ended)
            .ExpectDispatches(bot, window =>
                window
                    .Scope(room)
                    .InOrder(updated, result)
                    .AtMostOnce(updated)
                    .Or("the result comes first", other => other.InOrder(result, updated))
                    .Or("two MESSAGE_UPDATE of the poll", other => other.InOrder(updated, updated))
                    .Or("no MESSAGE_UPDATE of the poll", other => other.InOrder(result).Never(updated))
            );
        scenario
            .Step("2.r", "read the ended poll")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{poll}")
            .Needs(ended)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.results.is_finalized", Json.Is(true))
                    .Or("not finalized yet, or the poll is not shown", Expect.Status(200))
            )
            .Observe("created at", "timestamp")
            .Observe("edited", "edited_timestamp")
            .Observe("expiry", "poll.expiry")
            .Observe("results", "poll.results");
        scenario
            .Step("2.t", "read the result message")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{ended}")
            .Needs(ended)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("type", Json.Is(46))
                    .WithBody("flags", Json.Is(0))
                    .WithBody("message_reference.type", Json.Is(0))
                    .WithBody("referenced_message", Json.Absent)
                    .Or("another shape of the result", Expect.Status(200))
            )
            .Observe("result message", "$");
    }

    // Step 8, and the voters of 7 once two accounts voted (P17, P19, P20).
    private static void Votes(ScenarioBuilder scenario, GatewayHandle bot, Ref room, Ref operatorUser, Ref second)
    {
        var poll = Poll(scenario, "8.0", "a poll to vote in", room, "votes");
        var updated = Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(poll));

        ProbeText first = $"In {room}, with your own account, vote for the answer \"a\" of the poll \"probe ur233 votes\".";
        ProbeText other = $"In {room}, with the account of $Second, vote for the answer \"a\" of the poll \"probe ur233 votes\".";
        ProbeText removal = $"In {room}, with your own account, remove your vote from the poll \"probe ur233 votes\".";
        ProbeText again = $"In {room}, with your own account, vote again for the answer \"a\" of the poll \"probe ur233 votes\".";

        var voted = Vote(scenario, bot, "8.a", "$Operator votes", room, poll, VoteAdded, operatorUser, HumanActor.Operator, first);
        Counts(scenario, "8.r", "read the counts: one vote", room, poll, 1, voted);
        var alsoVoted = Vote(scenario, bot, "7.v", "$Second votes", room, poll, VoteAdded, second, HumanActor.Second, other);
        Listed(scenario, "7.o", "the voters, $Operator having voted first", room, poll, voted, alsoVoted);
        var removed = Vote(
            scenario,
            bot,
            "8.b",
            "$Operator removes the vote",
            room,
            poll,
            VoteRemoved,
            operatorUser,
            HumanActor.Operator,
            removal,
            voted
        );
        Counts(scenario, "8.s", "read the counts: one vote left", room, poll, 1, alsoVoted, removed);
        var back = Vote(
            scenario,
            bot,
            "8.c",
            "$Operator votes again",
            room,
            poll,
            VoteAdded,
            operatorUser,
            HumanActor.Operator,
            again,
            removed
        );
        Listed(scenario, "7", "the voters again, $Operator having voted last: the order tells ID from time", room, poll, alsoVoted, back);
        scenario
            .Step("7.l", "the first page of one voter")
            .Rest(HttpMethod.Get, $"/channels/{room}/polls/{poll}/answers/{scenario.Unknown}")
            .Needs(alsoVoted, back)
            .Query("limit", "1")
            .Expect(Expect.Status(200).WithBody("users[0].id", Json.Present).WithBody("users[1]", Json.Absent))
            .Observe("first voter", "users[0].id");
        scenario
            .Step("7.p", "the voters after $Operator: read below whether $Operator is left out (after is exclusive)")
            .Rest(HttpMethod.Get, $"/channels/{room}/polls/{poll}/answers/{scenario.Unknown}")
            .Needs(alsoVoted, back)
            .Query("after", operatorUser)
            .Expect(Expect.Status(200))
            .Observe("voters after $Operator", "users");
        scenario
            .Step("8", "read the counts and the absence of MESSAGE_UPDATE since the first vote")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{poll}")
            .Needs(alsoVoted, back)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.results.answer_counts[0].count", Json.Is(2))
                    .WithBody("poll.results.answer_counts[0].me_voted", Json.Is(false))
                    .WithBody("poll.results.answer_counts[1]", Json.Absent)
                    .Or("another shape of the counts", Expect.Status(200))
            )
            .Observe("results", "poll.results")
            .Observe("edited", "edited_timestamp")
            .ExpectDispatchesSince("8.a", bot, window =>
                window.Scope(room).Never(updated).Or("a vote sends MESSAGE_UPDATE", other => other.InOrder(updated))
            );
    }

    // Returns what the dispatch of the vote gives: without a value, the vote was not seen and nothing may rest on it.
    private static Ref Vote(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        string number,
        string title,
        Ref room,
        Ref poll,
        string name,
        Ref account,
        HumanActor actor,
        ProbeText instruction,
        params Ref[] needs
    )
    {
        // Every vote of these gestures is for "a", the first answer: another one does not end the gesture.
        var vote = Dispatch
            .Named(name)
            .Where("message_id", Json.Is(poll))
            .Where("user_id", Json.Is(account))
            .Where("channel_id", Json.Is(room))
            .Where("answer_id", Json.Is(1));
        scenario
            .Step(number, title)
            .Human(instruction, HumanCompletion.Event(vote).On(bot).By(actor))
            .Needs([poll, .. needs])
            .Capture("message_id", out var seen, Label("voted", number))
            .ExpectDispatches(bot, window => window.Scope(room).InOrder(vote.Observing("answer_id", "guild_id", "channel_id")));
        return seen;
    }

    private static void Counts(ScenarioBuilder scenario, string number, string title, Ref room, Ref poll, int count, params Ref[] needs) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{poll}")
            .Needs(needs)
            .Expect(Expect.Status(200).WithBody("poll.results.answer_counts[0].count", Json.Is(count)))
            .Observe("results", "poll.results");

    private static void Listed(ScenarioBuilder scenario, string number, string title, Ref room, Ref poll, params Ref[] needs) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{room}/polls/{poll}/answers/{scenario.Unknown}")
            .Needs(needs)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("users[0].id", Json.Present)
                    .WithBody("users[1].id", Json.Present)
                    .WithBody("users[2]", Json.Absent)
                    .Or("not two voters", Expect.Status(200))
            )
            .Observe("voters in order", "users");

    // Step 8, a vote in a channel the bot does not see (P21).
    private static void Unseen(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref hiding, Ref operatorUser, Ref limited, Ref above)
    {
        var hidden = Channel(
            scenario,
            "8.h0",
            "a channel the role of the run does not see",
            guild,
            $$"""{"name":"probe-ur233-hidden-<run>","type":0,"permission_overwrites":[{"id":{{hiding}},"type":0,"deny":"1024"}]}""",
            limited,
            above
        );
        var poll = Poll(scenario, "8.h1", "a poll of the bot in it", hidden, "unseen");
        GiveRole(scenario, "8.h2", "the bot takes the view from itself", guild, hiding).Needs(poll);
        scenario
            .Step("8.h3", "$Operator votes in the hidden channel")
            .Human(
                $"In the channel probe-ur233-hidden-… of $G1, vote for the answer \"a\" of the poll, then press Enter.",
                HumanCompletion.Enter()
            )
            .Needs(poll)
            .Confirm(out var hiddenVote);
        TakeRole(scenario, "8.h4", "the bot takes the view back", guild, hiding);
        var vote = Dispatch.Named(VoteAdded).Where("message_id", Json.Is(poll));
        scenario
            .Step("8.h", "the voters show the vote was made, and nothing was said of it")
            .Rest(HttpMethod.Get, $"/channels/{hidden}/polls/{poll}/answers/{scenario.Unknown}")
            .Needs(hiddenVote)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("users[0].id", Json.Is(operatorUser))
                    .Or("no vote: the gesture was not made", Expect.Status(200))
            )
            .ExpectDispatchesSince("8.h3", bot, window =>
                window.Scope(hidden).Never(vote).Or("the vote is sent", other => other.InOrder(vote))
            );
    }

    // Step 9: votes in an archived thread (P23).
    private static void Archived(ScenarioBuilder scenario, GatewayHandle bot, Ref room, Ref operatorUser)
    {
        var thread = PublicThread(scenario, "9.0", "a public thread", room, "ur233-archived");
        var poll = Poll(scenario, "9.p", "a poll of the bot in it", thread, "archived");
        // Nobody votes in it before 9.b: a removal refused at 9.a would leave a second vote in the first poll nothing to say.
        var untouched = Poll(scenario, "9.q", "a second poll of the bot, for the vote after the archiving", thread, "archived second");
        var added = Dispatch
            .Named(VoteAdded)
            .Where("message_id", Json.Is(poll))
            .Where("user_id", Json.Is(operatorUser))
            .Where("channel_id", Json.Is(thread));
        var removed = Dispatch
            .Named(VoteRemoved)
            .Where("message_id", Json.Is(poll))
            .Where("user_id", Json.Is(operatorUser))
            .Where("channel_id", Json.Is(thread));
        scenario
            .Step("9.v", "$Operator votes before the archiving")
            .Human(
                $"Open the thread probe-ur233-archived-… of {room} and vote for the answer \"a\" of the poll \"probe ur233 archived\" (not the second one).",
                HumanCompletion.Event(added.Where("answer_id", Json.Is(1))).On(bot)
            )
            .Needs(poll)
            .Capture("message_id", out var before, "voted9v");
        scenario
            .Step("9.1", "archive the thread")
            .Rest(HttpMethod.Patch, $"/channels/{thread}")
            .Needs(before)
            .Json($$"""{"archived":true}""")
            .CaptureIfMatched("id", out var archived)
            .Expect(Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(true)));
        scenario
            .Step("9.a", "$Operator removes the vote in the archived thread")
            .Human(
                $"Do not write in the archived thread. Try to remove your vote from the poll \"probe ur233 archived\", whether the client lets you or not, then press Enter; type skip only if you did not try.",
                HumanCompletion.Enter()
            )
            .Needs(archived)
            .Confirm(out var triedRemoval);
        ArchivedRead(scenario, "9", "the thread is still archived, and what the removal sent", thread, triedRemoval)
            .ExpectDispatchesSince("9.a", bot, window =>
                window
                    .Scope(thread)
                    .InOrder(removed.Where("answer_id", Json.Is(1)))
                    .Never(VoteAdded)
                    .Or("no removal", other => other.Never(removed))
            );
        scenario
            .Step("9.r", "the voters of the first answer")
            .Rest(HttpMethod.Get, $"/channels/{thread}/polls/{poll}/answers/{scenario.Unknown}")
            .Needs(triedRemoval)
            .Expect(Expect.Status(200).WithBody("users", Json.Empty).Or("the vote for a stands", Expect.Status(200)))
            .Observe("voters", "users");
        // Silence is judged on any vote of the second poll; only one for "b" proves the vote accepted.
        var vote = Dispatch.Named(VoteAdded).Where("message_id", Json.Is(untouched));
        scenario
            .Step("9.b", "$Operator votes in the archived thread")
            .Human(
                $"Try to vote for the answer \"b\" of the poll \"probe ur233 archived second\", whether the client lets you or not, then press Enter; type skip only if you did not try.",
                HumanCompletion.Enter()
            )
            .Needs(archived, untouched)
            .Confirm(out var triedVote);
        ArchivedRead(scenario, "9.c", "the thread is still archived, and what the vote sent", thread, triedVote)
            .ExpectDispatchesSince("9.b", bot, window =>
                window.Scope(thread).Never(vote).Or("the vote is accepted", other => other.InOrder(vote.Where("answer_id", Json.Is(2))))
            );
    }

    private static StepBuilder ArchivedRead(ScenarioBuilder scenario, string number, string title, Ref thread, Ref tried) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{thread}")
            .Needs(tried)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("thread_metadata.archived", Json.Is(true))
                    .Or("the gesture unarchived the thread", Expect.Status(200).WithBody("thread_metadata.archived", Json.Is(false)))
            );

    private const string AnswerEmojiPath = "poll.answers[0].poll_media.emoji";

    // Step 12: an answer whose custom animated emoji is given by its ID alone (ADR 0017, § 7). The fake echoes what it was given.
    private static void AnswerEmoji(ScenarioBuilder scenario, Ref guild, Ref room)
    {
        AnimatedEmoji(scenario, "12.0", guild, "probe_ur233_<run>", out var emoji, out var name);

        scenario
            .Step("12", "a poll whose first answer carries it, by its ID alone")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Needs(emoji)
            .Json(EmojiPollBody("emoji", emoji))
            .Capture("id", out var message)
            .Expect(EchoedEmoji(emoji, name))
            .Observe("emoji of the answer", AnswerEmojiPath)
            .Observe("error", "errors");
        scenario
            .Step("12.r", "read it back")
            .Rest(HttpMethod.Get, $"/channels/{room}/messages/{message}")
            .Expect(EchoedEmoji(emoji, name))
            .Observe("emoji of the answer", AnswerEmojiPath);

        scenario
            .Step("12.u", "a poll whose first answer carries an emoji ID that does not exist")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Json(EmojiPollBody("unknown emoji", scenario.Unknown))
            .Expect(
                Expect
                    .Status(200)
                    .WithBody(AnswerEmojiPath + ".id", Json.Is(scenario.Unknown))
                    .WithBody(AnswerEmojiPath + ".name", Json.Null)
                    .Or("cannot use an emoji of the poll", Expect.Status(400).Code(520004))
                    .Or("unknown emoji", Expect.Status(400).Code(10014))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("another answer", Expect.Status(200))
                    .Or("another refusal", Expect.Status(400))
            )
            .Observe("emoji of the answer", AnswerEmojiPath)
            .Observe("error", "errors");

        scenario
            .Step("12.w", "the same emoji with a name that is not its own")
            .Rest(HttpMethod.Post, $"/channels/{room}/messages")
            .Needs(emoji)
            .Json(
                $$$"""{"poll":{"question":{"text":"probe ur233 misnamed emoji"},"answers":[{"poll_media":{"text":"a","emoji":{"id":{{{emoji}}},"name":"probe_wrong"} } },{"poll_media":{"text":"b"} }],"duration":1} }"""
            )
            .Expect(
                Expect
                    .Status(200)
                    .WithBody(AnswerEmojiPath + ".id", Json.Is(emoji))
                    .WithBody(AnswerEmojiPath + ".name", Json.Is("probe_wrong"))
                    .Or("Discord writes the real name", Expect.Status(200).WithBody(AnswerEmojiPath + ".name", Json.Is(name)))
                    .Or("the name is dropped", Expect.Status(200).WithBody(AnswerEmojiPath + ".name", Json.AbsentOrNull))
                    .Or("another answer", Expect.Status(200))
                    .Or("cannot use an emoji of the poll", Expect.Status(400).Code(520004))
                    .Or("a form error", Expect.Status(400).Code(50035))
                    .Or("another refusal", Expect.Status(400))
            )
            .Observe("emoji of the answer", AnswerEmojiPath)
            .Observe("error", "errors");
    }

    // What the fake answers, and the alternative the point names: Discord completes the name and the animation of the emoji.
    private static RestExpectation EchoedEmoji(Ref emoji, Ref name) =>
        Expect
            .Status(200)
            .WithBody(AnswerEmojiPath + ".id", Json.Is(emoji))
            .WithBody(AnswerEmojiPath + ".name", Json.Null)
            .WithBody(AnswerEmojiPath + ".animated", Json.Is(false))
            .Or(
                "Discord completes name and animated",
                Expect
                    .Status(200)
                    .WithBody(AnswerEmojiPath + ".id", Json.Is(emoji))
                    .WithBody(AnswerEmojiPath + ".name", Json.Is(name))
                    .WithBody(AnswerEmojiPath + ".animated", Json.Is(true))
            )
            .Or("another shape of the emoji", Expect.Status(200))
            .Or("refused", Expect.Status(400));

    // Two answers, the first with a custom emoji given by its ID alone.
    private static ProbeJson EmojiPollBody(string question, Ref emoji)
    {
        var body = ProbeJson.FromLiteral(
            "{\"poll\":{\"question\":{\"text\":\"probe ur233 "
                + question
                + "\"},\"answers\":[{\"poll_media\":{\"text\":\"a\",\"emoji\":{\"id\":"
        );
        body.AppendFormatted(emoji);
        body.AppendLiteral("}}},{\"poll_media\":{\"text\":\"b\"}}],\"duration\":1}}");
        return body;
    }

    // An animated emoji of the run: the Create Expressions permission is enough to create it and to delete it.
    private static StepBuilder AnimatedEmoji(
        ScenarioBuilder scenario,
        string number,
        Ref guild,
        string emojiName,
        out Ref emoji,
        out Ref name
    ) =>
        scenario
            .Step(number, "create an animated emoji in $G1")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/emojis")
            .Json(ProbeJson.FromLiteral($$"""{"name":"{{emojiName}}","image":"{{EmojiImages.AnimatedGif}}"}"""))
            .CaptureIfCreated("id", out emoji, Label("emoji", number))
            .CaptureIfCreated("name", out name, Label("emojiName", number))
            .Cleanup(HttpMethod.Delete, $"/guilds/{guild}/emojis/{emoji}")
            .Expect(
                Expect
                    .Status(201)
                    .WithBody("animated", Json.Is(true))
                    .Or("no Create Expressions: nothing that uses the emoji is sent", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");

    // Steps 3 and 4, on request: polls of one hour left to their end (P12 to P15, P22).
    private static void Expiry(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref operatorUser)
    {
        scenario
            .Step("3.0", "a channel for the poll of the bot that expires")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name":"probe-ur233-end-<run>","type":0}""")
            .Capture("id", out var ending)
            .Cleanup(HttpMethod.Delete, $"/channels/{ending}")
            .Expect(Expect.Status(201))
            .OnRequest();
        scenario
            .Step("3.a", "a poll of the bot, of one hour")
            .Rest(HttpMethod.Post, $"/channels/{ending}/messages")
            .Json(PollBody("natural"))
            .Capture("id", out var natural)
            .CaptureIfMatched("poll.expiry", out var expiry)
            .Expect(Expect.Status(200).WithBody("poll.expiry", Json.Present))
            .Observe("created at", "timestamp")
            .Observe("expiry at creation", "poll.expiry")
            .OnRequest();
        scenario
            .Step("4.0", "a channel for the poll of the webhook that expires")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name":"probe-ur233-hook-<run>","type":0}""")
            .Capture("id", out var hooked)
            .Cleanup(HttpMethod.Delete, $"/channels/{hooked}")
            .Expect(Expect.Status(201))
            .OnRequest();
        scenario
            .Step("4.w", "a webhook of it")
            .Rest(HttpMethod.Post, $"/channels/{hooked}/webhooks")
            .Json($$"""{"name":"probe-ur233-hook-<run>"}""")
            .Capture("id", out var webhook)
            .CaptureSecret("token", "webhook-token", out var hookToken)
            .Cleanup(HttpMethod.Delete, $"/webhooks/{webhook}")
            .Expect(Expect.Status(200))
            .OnRequest();
        scenario
            .Step("4.c", "a poll of the webhook, of one hour")
            .Rest(HttpMethod.Post, $"/webhooks/{webhook}/{hookToken}", ProbeAuth.None)
            .Query("wait", "true")
            .Json(PollBody("natural webhook"))
            .Capture("id", out var hookPoll)
            .Expect(Expect.Status(200).WithBody("poll.expiry", Json.Present))
            .OnRequest();
        // A second poll, in a channel of its own, takes the emoji and the vote: without the emoji, 3 and 3.t read the first one all
        // the same, and the end of this one stays out of their scope.
        AnimatedEmoji(scenario, "3.e", guild, "probe_ur233n_<run>", out var emoji, out var emojiName).OnRequest();
        scenario
            .Step("3.b0", "a channel for the poll with that emoji")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Needs(emoji)
            .Json($$"""{"name":"probe-ur233-emoji-<run>","type":0}""")
            .Capture("id", out var emojiRoom)
            .Cleanup(HttpMethod.Delete, $"/channels/{emojiRoom}")
            .Expect(Expect.Status(201))
            .OnRequest();
        scenario
            .Step("3.b", "a poll of the bot, of one hour, whose first answer carries it by its ID alone")
            .Rest(HttpMethod.Post, $"/channels/{emojiRoom}/messages")
            .Json(EmojiPollBody("natural emoji", emoji))
            .Capture("id", out var emojiPoll)
            .Expect(Expect.Status(200).WithBody("poll.expiry", Json.Present))
            .OnRequest();
        var vote = Dispatch
            .Named(VoteAdded)
            .Where("message_id", Json.Is(emojiPoll))
            .Where("user_id", Json.Is(operatorUser))
            .Where("answer_id", Json.Is(1));
        scenario
            .Step("3.v", "$Operator votes in the poll with the emoji")
            .Human(
                $"In the channel probe-ur233-emoji-… of $G1, vote for the answer \"a\" of the poll.",
                HumanCompletion.Event(vote).On(bot)
            )
            .Needs(emojiPoll)
            .Capture("message_id", out var voted, "voted3v")
            .OnRequest();
        // The title is printed before the wait: it is where the hour is announced, whether or not 3.v was asked.
        scenario
            .Step("3.w", "wait 62 minutes for the polls of one hour to end: nothing to do until then")
            .Wait(NaturalEnd, "one hour of poll, and a margin")
            .OnRequest();

        var poll = natural;
        var updated = Dispatch
            .Named("MESSAGE_UPDATE")
            .Where("id", Json.Is(poll))
            .Where("channel_id", Json.Is(ending))
            .Observing("edited_timestamp", "poll.expiry", "poll.results");
        var result = Dispatch
            .Named("MESSAGE_CREATE")
            .Where("type", Json.Is(46))
            .Where("message_reference.message_id", Json.Is(poll))
            .Where("channel_id", Json.Is(ending))
            .Observing("content", "flags", "mentions", "embeds", "message_reference", "referenced_message");
        scenario
            .Step("3", "read the poll of the bot: ended, its expiry unchanged, and what its end sent")
            .Rest(HttpMethod.Get, $"/channels/{ending}/messages/{poll}")
            .Needs(poll)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("poll.results.is_finalized", Json.Is(true))
                    .WithBody("poll.expiry", Json.Is(expiry))
                    .Or("another expiry", Expect.Status(200).WithBody("poll.results.is_finalized", Json.Is(true)))
                    .Or("not finalized", Expect.Status(200))
            )
            .Observe("expiry at the end", "poll.expiry")
            .Observe("edited", "edited_timestamp")
            .Observe("results", "poll.results")
            .ExpectDispatchesSince("3.w", bot, window =>
                window
                    .Scope(ending)
                    .InOrder(updated, result)
                    .AtMostOnce(updated)
                    .Or("the result comes first", other => other.InOrder(result, updated))
                    .Or("two MESSAGE_UPDATE of the poll", other => other.InOrder(updated, updated))
                    .Or("no MESSAGE_UPDATE of the poll", other => other.InOrder(result).Never(updated))
                    .Or("nothing was sent", other => other.Never(updated, result))
            )
            .OnRequest();
        scenario
            .Step("3.t", "read the result message of the bot: its embed")
            .Rest(HttpMethod.Get, $"/channels/{ending}/messages")
            .Query("limit", "1")
            .Needs(poll)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(46))
                    .WithBody("[0].content", Json.Empty)
                    .WithBody("[0].flags", Json.Is(0))
                    .WithBody("[0].embeds[0].type", Json.Is("poll_result"))
                    .WithBody("[0].referenced_message", Json.Absent)
                    .Or("another shape of the result", Expect.Status(200).WithBody("[0].type", Json.Is(46)))
                    .Or("no result message", Expect.Status(200))
            )
            .Observe("result message", "[0]")
            .OnRequest();
        // The victor is answer a, voted by $Operator. The names are read in the order of the table of message.mdx ("Poll Result
        // Embed Fields"): the emoji ID is the sixth field, the last one the fake writes; Discord adds two if it completes the emoji.
        const string Fields = "[0].embeds[0].fields";
        scenario
            .Step("3.f", "the result of that poll: the fields of the victor's emoji in its embed")
            .Rest(HttpMethod.Get, $"/channels/{emojiRoom}/messages")
            .Query("limit", "1")
            .Needs(voted, emojiName)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody(Fields + "[5].name", Json.Is("victor_answer_emoji_id"))
                    .WithBody(Fields + "[6]", Json.Absent)
                    .Or(
                        "the name and the animation are written",
                        Expect
                            .Status(200)
                            .WithBody(Fields + "[5].name", Json.Is("victor_answer_emoji_id"))
                            .WithBody(Fields + "[6].name", Json.Is("victor_answer_emoji_name"))
                            .WithBody(Fields + "[6].value", Json.Is(emojiName))
                            .WithBody(Fields + "[7].name", Json.Is("victor_answer_emoji_animated"))
                    )
                    .Or("another order or shape", Expect.Status(200))
            )
            .Observe("result message", "[0]")
            .OnRequest();
        scenario
            .Step("4", "read the result of the poll of the webhook: its author and its mentions")
            .Rest(HttpMethod.Get, $"/channels/{hooked}/messages")
            .Query("limit", "1")
            .Needs(hookPoll)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(46))
                    .WithBody("[0].webhook_id", Json.Present)
                    .WithBody("[0].mentions", Json.Empty)
                    .Or(
                        "the webhook result mentions an account",
                        Expect.Status(200).WithBody("[0].type", Json.Is(46)).WithBody("[0].webhook_id", Json.Present)
                    )
                    .Or("the result is not a webhook message", Expect.Status(200).WithBody("[0].type", Json.Is(46)))
                    .Or("no result message", Expect.Status(200))
            )
            .Observe("result of the webhook", "[0]")
            .OnRequest();
    }
}
