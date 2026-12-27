using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-128: what an application without the <c>MESSAGE_CONTENT</c> intent reads of a message. Cases a to j (the default run): the
/// intent is enabled in the portal and left out of the session, so that a REST read of each message is the witness of what the
/// dispatch emptied. Cases k to m (<c>--steps k,l,m</c>): the messages are made and read with the intent enabled, then the user
/// disables it in the portal for the reads of k and the forwards of l and m, and enables it again. Nothing of a content is compared
/// or recorded: only <c>empty</c>, <c>non-empty</c>, <c>absent</c> and the names of fields. The tool sends no mention: every message
/// with one is typed by the operator.
/// </summary>
internal sealed class Ur128MessageContent : IProbeScenario
{
    /// <summary><c>GATEWAY_MESSAGE_CONTENT</c>: the intent of an application in 100 guilds or more, granted by a review.</summary>
    private const long VerifiedIntentFlag = 1L << 18;

    /// <summary><c>GATEWAY_MESSAGE_CONTENT_LIMITED</c>: the intent of an application in less than 100 guilds, a toggle of the portal.</summary>
    private const long LimitedIntentFlag = 1L << 19;

    /// <summary>Both flags: the application has the intent when one of them is set.</summary>
    internal const long MessageContentFlags = VerifiedIntentFlag | LimitedIntentFlag;

    private const string Readable = "the content is readable";
    private const string Hidden = "the content is empty";

    // How long the run waits for a change of the portal to reach the flags, then the REST answers: nothing documents it.
    private static readonly TimeSpan BeforeReadingTheFlags = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BeforeReadingTheMessages = TimeSpan.FromSeconds(60);

    private static readonly string[] ContentFields = ["content", "embeds", "attachments", "components", "poll"];
    private static readonly string[] CasesOfGroupA = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];
    private static readonly string[] CasesOfGroupB = ["k", "l", "m"];

    /// <inheritdoc />
    public string Id => "UR-128";

    /// <inheritdoc />
    public string Title => "MESSAGE_CONTENT: what an application reads without the intent";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(guild, "ur128", replaces: "CH1");
        var ordinary = scenario.TempMessage(channel, "probe ur128 ordinary message of the bot");
        var role = scenario.TempRole(guild, "ur128-role");
        var menu = scenario.TempMessageCommand(guild, "ur128-msg");
        var slash = scenario.TempGuildCommand(guild, "ur128-slash");
        var context = new Context(scenario, guild, channel, scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages));

        DeclareNotes(scenario);
        GroupA(context, ordinary, role, menu, slash);
        GroupB(context, role, menu);
    }

    private sealed record Context(ScenarioBuilder Scenario, Ref Guild, Ref Channel, GatewayHandle Bot)
    {
        public Ref Operator { get; } = Scenario.User("Operator");
    }

    private static void DeclareNotes(ScenarioBuilder scenario)
    {
        scenario.Deviation(
            "\"le tiers\" is the operator, also for the click of j, which the procedure gives to another account: the content rule reads the message, not who clicks"
        );
        scenario.Deviation("a and j share one reply of the bot, which carries the button; j is asked right after a");
        scenario.Deviation(
            "every reply and forward of the bot carries allowed_mentions {\"parse\": []} (the guard of the mentions): no case judges a ping of the bot"
        );
        scenario.Deviation(
            "each empty content is witnessed by a REST read made with the intent enabled (the POST of a reply of the bot is its own witness), which the procedure does not ask"
        );
        scenario.Deviation("h: the operator turns the ping of the reply off, so that only the typed mention names the bot");
        scenario.Deviation(
            "k to m do not read the messages of a to j (their channel is deleted): they make their own with the intent enabled, read them, then ask to disable it; e is one message with the role and @everyone; the forward of d by the bot is the case l"
        );
        scenario.Deviation(
            "m: the system message is the one of a pin made by the operator (type 6); the join message of the procedure (type 7) is m.2 to m.4, with the optional key Channels:Join"
        );
        scenario.Costs(
            Cost.Note(
                "the operator types @everyone (e.3; k.6 in the group k, l, m): every member of $G1 is notified. The operator needs the permissions Mention @everyone and Create Polls there, the bot Manage Roles"
            )
        );
        scenario.Deviation(
            "k.6 names the role of the bot and @everyone in one message: a readable content at k.r3 would not say which of them explains it"
        );
        scenario.CostsOf(
            Cost.Note(
                "--steps k,l,m asks twice for a change in the Developer Portal (Bot > Privileged Gateway Intents): have it open, the intent enabled at the start"
            ),
            "k.0"
        );
        scenario.CostsOf(
            Cost.Note(
                "k to m are for an unverified test application that nothing else runs: while the intent is off, every session of this application that asks for it is refused (close 4014), and on a verified application the access was granted by a review"
            ),
            "k.0"
        );
    }

    // Cases a to j: the session has no MESSAGE_CONTENT intent, the application has it.
    private static void GroupA(Context context, Ref ordinary, Ref role, Ref menu, Ref slash)
    {
        var (scenario, guild, channel, bot) = context;
        var user = context.Operator;

        scenario
            .Step("0.flags", "the application has the MESSAGE_CONTENT intent enabled in the portal (the witnesses of a to j need it)")
            .Rest(HttpMethod.Get, $"/applications/@me")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("flags", Json.AnyBit(MessageContentFlags))
                    .Or(
                        "MESSAGE_CONTENT is disabled in the portal: enable it and launch again",
                        Expect.Status(200).WithBody("flags", Json.NoBit(MessageContentFlags))
                    )
            )
            .Precondition(CasesOfGroupA);
        scenario.Step("0.connect", "connect the bot with GUILDS and GUILD_MESSAGES, without MESSAGE_CONTENT").Connect(bot);

        // a, and the reply that j clicks.
        var a = Gesture(
            context,
            "a.1",
            "the operator writes a message without any mention",
            $"In {channel}, send this message, with no mention and no reply: probe ur128 a",
            Plain(user),
            "content",
            hidden: true,
            "a"
        );
        Witness(context, "a.2", "witness: the message of a, read with the intent", a, Read("content").WithBody("mentions[0]", Json.Absent));
        scenario
            .Step("a.3", "the bot replies to it, with a button for j")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(
                $$$"""{"content": "probe ur128 a reply", "message_reference": {"message_id": {{{a}}} }, "components": [{"type": 1, "components": [{"type": 2, "style": 1, "label": "Probe: J", "custom_id": "probe-ur128-j"} ] } ] }"""
            )
            .Capture("id", out var replyA, "replyA")
            .Expect(Referenced(a))
            .ObserveShape("fields of the replied-to message, over REST", "referenced_message")
            .ExpectDispatches(bot, window =>
                Judged(window, channel, ReplyOfTheBot(context, a), "referenced_message.content", hidden: true)
            );

        scenario
            .Step("j.1", "the operator clicks the button of the reply")
            .Human(
                $"In {channel}, click the button \"Probe: J\" under the reply of the bot, once; the next step answers it.",
                HumanCompletion.Component("probe-ur128-j").In(channel)
            )
            .Capture("id", out var click, "click")
            .CaptureSecret("token", "interaction-token", out var clickToken, "clickToken")
            .ExpectDispatches(bot, window =>
                Judged(
                        window,
                        channel,
                        Dispatch.Named("INTERACTION_CREATE").Where("data.custom_id", Json.Is("probe-ur128-j")),
                        "message.referenced_message.content",
                        hidden: false,
                        given: replyA
                    )
                    .Window(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2))
            );
        scenario
            .Step("j.2", "answer the click (deferred update: nothing changes)")
            .Rest(HttpMethod.Post, $"/interactions/{click}/{clickToken}/callback", ProbeAuth.None)
            .Json($$"""{"type": 6}""")
            .Expect(Expect.Status(204));

        // b
        var b = Gesture(
            context,
            "b.1",
            "the operator writes a message that mentions the bot",
            $"In {channel}, send a new message that mentions the bot: type @, pick the bot user (not a role), then write probe ur128 b",
            Mentioning(context),
            "content",
            hidden: false,
            "b"
        );
        Witness(context, "b.2", "witness: the message of b", b, Read("content").WithBody("mentions[0].id", Json.Is(scenario.Bot)));
        scenario
            .Step("b.3", "the bot replies to it")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"content": "probe ur128 b reply", "message_reference": {"message_id": {{{b}}} } }""")
            .Expect(Referenced(b))
            .ExpectDispatches(bot, window =>
                Judged(window, channel, ReplyOfTheBot(context, b), "referenced_message.content", hidden: false)
            );

        // c
        var (command, commandToken) = MessageCommand(
            context,
            "c.1",
            $"In {channel}, right-click your message \"probe ur128 a\" > Apps > {menu}; the next step answers it.",
            menu,
            a
        );
        scenario
            .Step("c.2", "the bot answers the message command publicly (callback type 4)")
            .Rest(HttpMethod.Post, $"/interactions/{command}/{commandToken}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$"""{"type": 4, "data": {"content": "probe ur128 c response"} }""")
            .Needs(a)
            .Expect(TargetInResponse())
            .ObserveShape("fields of the replied-to message in the response", "resource.message.referenced_message")
            .ExpectDispatches(bot, window =>
                Judged(
                    window,
                    channel,
                    Dispatch.Named("MESSAGE_CREATE").Where("interaction_metadata.id", Json.Is(command)),
                    "referenced_message.content",
                    hidden: false
                )
            );

        // d
        var forwarded = Gesture(
            context,
            "d.1",
            "the operator forwards the message of a",
            $"Forward your message \"probe ur128 a\" to {channel}, the same channel (right-click > Forward), without adding a comment",
            Forward(context, a),
            "message_snapshots[0].message.content",
            hidden: true,
            "forward"
        );
        Witness(context, "d.2", "witness: the forward of the operator", forwarded, Read("message_snapshots[0].message.content"));
        scenario
            .Step("d.3", "the bot forwards the message of a")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "channel_id": {{{channel}}}, "message_id": {{{a}}} } }""")
            .Expect(
                Read("message_snapshots[0].message.content")
                    .WithBody("message_reference.type", Json.Is(1))
                    .Or("refused as unreadable although the application has the intent", Expect.Status(403).Code(160014))
                    .Or("refused otherwise", Expect.Status(400))
            )
            .ExpectDispatches(bot, window =>
                Judged(
                    window,
                    channel,
                    Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(scenario.Bot)).Where("message_reference.type", Json.Is(1)),
                    "message_snapshots[0].message.content",
                    hidden: false
                )
            );

        // e: what a role mention shows is judged only once the bot is read holding the role.
        GiveRole(context, "e.0", role);
        var holds = ReadRole(context, "e.held", role, "holder");
        var roleMention = Gesture(
            context,
            "e.1",
            "the operator mentions a role of the bot",
            $"In {channel}, send a message that mentions the role {role} (type @, pick the role), then write probe ur128 e role",
            Plain(user, roles: Json.Is(role)),
            "content",
            hidden: true,
            "roleMention",
            given: holds
        );
        Witness(context, "e.2", "witness: the role mention", roleMention, Read("content").WithBody("mention_roles[0]", Json.Is(role)))
            .Needs(holds);
        var everyone = Gesture(
            context,
            "e.3",
            "the operator mentions @everyone",
            $"In {channel}, send: @everyone probe ur128 e everyone (confirm the mention if Discord asks)",
            Plain(user, everyone: true),
            "content",
            hidden: true,
            "everyone"
        );
        Witness(context, "e.4", "witness: the @everyone mention", everyone, Read("content").WithBody("mention_everyone", Json.Is(true)));

        // f
        var reply = Gesture(
            context,
            "f.1",
            "control: the operator replies with a ping to an ordinary message of the bot",
            $"In {channel}, reply to the message \"probe ur128 ordinary message of the bot\", keeping the ping ON (@ ON), with: probe ur128 f",
            ReplyToTheBot(context, ordinary),
            "content",
            hidden: false,
            "replyToOrdinary"
        );
        Witness(context, "f.2", "witness: that reply", reply, Read("content").WithBody("mentions[0].id", Json.Is(scenario.Bot)));
        scenario
            .Step("f.3", "the operator uses the slash command")
            .Human($"In {channel}, send the command {slash}; the next step answers it.", HumanCompletion.Command(slash).In(channel))
            .Capture("id", out var used, "used")
            .CaptureSecret("token", "interaction-token", out var usedToken, "usedToken");
        scenario
            .Step("f.4", "the bot answers the slash command")
            .Rest(HttpMethod.Post, $"/interactions/{used}/{usedToken}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$"""{"type": 4, "data": {"content": "probe ur128 f response"} }""")
            .Capture("resource.message.id", out var response, "response")
            .Expect(Expect.Status(200).WithBody("resource.message.content", Json.NotEmpty));
        var replyToResponse = Gesture(
            context,
            "f.5",
            "control: the operator replies with a ping to the response of the slash command",
            $"In {channel}, reply to the answer of the bot \"probe ur128 f response\", keeping the ping ON (@ ON), with: probe ur128 f2",
            ReplyToTheBot(context, response),
            "content",
            hidden: true,
            "replyToResponse"
        );
        Witness(context, "f.6", "witness: that reply", replyToResponse, Read("content"));

        // h
        var naming = Gesture(
            context,
            "h.1",
            "the operator replies to that response and names the bot in the text",
            $"In {channel}, reply again to \"probe ur128 f response\", turn the ping OFF (@ OFF), and write a mention of the bot user (type @, pick it) followed by probe ur128 h",
            ReplyToTheBot(context, response),
            "content",
            hidden: false,
            "naming"
        );
        Witness(context, "h.2", "witness: that reply", naming, Read("content").WithBody("mentions[0].id", Json.Is(scenario.Bot)));

        // g
        var poll = Gesture(
            context,
            "g.1",
            "control: the operator sends a poll",
            $"In {channel}, create a poll (+ > Create Poll): question probe ur128 g, two answers, and post it",
            Plain(user),
            "poll",
            hidden: true,
            "poll",
            omitted: true
        );
        Witness(context, "g.2", "witness: the poll", poll, Read("poll"));

        scenario
            .Step("i", "the operator writes in a group DM the bot is part of")
            .NotAutomated(
                "it needs a group DM with the bot, which the tool cannot make without OAuth2 tokens of users; the group DM designated by the configuration is MP-UR022A, not delivered"
            );
    }

    // Cases k to m, on request: the messages are made and read with the intent, then read again without it.
    private static void GroupB(Context context, Ref role, Ref menu)
    {
        var (scenario, guild, channel, _) = context;
        var user = context.Operator;
        var undo = scenario.UndoByHand(
            "turn the MESSAGE CONTENT intent back ON (Developer Portal > Bot > Privileged Gateway Intents)",
            first: true
        );

        scenario
            .Step("k.0", "the application is an unverified one with the intent enabled: the messages of k to m are read with it first")
            .Rest(HttpMethod.Get, $"/applications/@me")
            .Expect(UnverifiedWithTheIntent())
            .OnRequest()
            .Precondition(CasesOfGroupB);
        GiveRole(context, "k.role", role).OnRequest();
        var holds = ReadRole(context, "k.held", role, "holderOfK", onRequest: true);

        var a = Gesture(
            context,
            "k.1",
            "the operator writes a message without any mention",
            $"In {channel}, send this message, with no mention and no reply: probe ur128 k",
            Plain(user),
            "content",
            hidden: true,
            "plain",
            onRequest: true
        );
        scenario
            .Step("k.2", "the bot replies to it")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"content": "probe ur128 k reply", "message_reference": {"message_id": {{{a}}} } }""")
            .Capture("id", out var replyOfK, "replyOfK")
            .Expect(Referenced(a))
            .OnRequest();
        var (command, commandToken) = MessageCommand(
            context,
            "k.3",
            $"In {channel}, right-click your message \"probe ur128 k\" > Apps > {menu}; the next step answers it.",
            menu,
            a,
            onRequest: true
        );
        scenario
            .Step("k.4", "the bot answers the message command publicly")
            .Rest(HttpMethod.Post, $"/interactions/{command}/{commandToken}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$"""{"type": 4, "data": {"content": "probe ur128 k response"} }""")
            .Capture("resource.message.id", out var responseOfK, "responseOfK")
            .Needs(a)
            .Expect(TargetInResponse())
            .OnRequest();
        var forwarded = Gesture(
            context,
            "k.5",
            "the operator forwards that message",
            $"Forward your message \"probe ur128 k\" to {channel}, the same channel (right-click > Forward), without adding a comment",
            Forward(context, a),
            "message_snapshots[0].message.content",
            hidden: true,
            "forwardOfK",
            onRequest: true
        );
        var mentions = Gesture(
            context,
            "k.6",
            "the operator mentions the role of the bot and @everyone",
            $"In {channel}, send one message that mentions the role {role} and @everyone, then probe ur128 k mentions",
            Plain(user, roles: Json.Is(role), everyone: true),
            "content",
            hidden: true,
            "mentions",
            onRequest: true,
            given: holds
        );
        scenario
            .Step("k.7", "the operator pins that message")
            .Human(
                $"In {channel}, pin your message \"probe ur128 k\" (right-click > Pin Message, confirm)",
                HumanCompletion
                    .Event(
                        Dispatch
                            .Named("MESSAGE_CREATE")
                            .Where("author.id", Json.Is(user))
                            .Where("type", Json.Is(6))
                            .Where("message_reference.message_id", Json.Is(a))
                    )
                    .In(channel)
            )
            .Capture("id", out var pinned, "pinned")
            .OnRequest();

        Witness(context, "k.w1", "witness: the plain message, with the intent", a, Read("content")).OnRequest();
        Witness(context, "k.w2", "witness: the forward, with the intent", forwarded, Read("message_snapshots[0].message.content"))
            .OnRequest();
        Witness(context, "k.w3", "witness: the mentions, with the intent", mentions, Read("content")).OnRequest();
        Witness(context, "k.w4", "witness: the reply of the bot, with the intent", replyOfK, Read("referenced_message.content"))
            .OnRequest();
        Witness(context, "k.w5", "witness: the response to the command, with the intent", responseOfK, Read("referenced_message.content"))
            .OnRequest();

        scenario
            .Step("k.off1", "the user disables the intent in the portal")
            .Human(
                $"In the Developer Portal, open the application of the probe (Bot > Privileged Gateway Intents), turn MESSAGE CONTENT INTENT OFF and save",
                HumanCompletion.Enter()
            )
            .Leaves(undo)
            .OnRequest();
        scenario
            .Step("k.wait1", "let the change of the portal reach the flags of the application")
            .Wait(BeforeReadingTheFlags, "a change of the portal may take a moment to show in the flags")
            .OnRequest();
        scenario
            .Step("k.off2", "the application no longer has the intent")
            .Rest(HttpMethod.Get, $"/applications/@me")
            .CaptureIfMatched("id", out var off, "intentOff")
            .Expect(
                IntentFlags(
                    enabled: false,
                    "MESSAGE_CONTENT still shows as enabled: make sure it is enabled, launch again, and turn it off (and save) when k.off1 asks"
                )
            )
            .OnRequest()
            .Precondition(CasesOfGroupB);
        scenario
            .Step("k.wait2", "let the change reach the REST answers, which nothing says follow the flags at once")
            .Wait(BeforeReadingTheMessages, "the REST answers may filter the content a moment after the flags")
            .OnRequest();

        Reread(context, "k.r1", "read the plain message, also the target of the command", a, off, Emptied("content"));
        Reread(context, "k.r2", "read the forward", forwarded, off, Emptied("message_snapshots[0].message.content"));
        Witness(context, "k.r3", "read the message with the mentions", mentions, Emptied("content"))
            .Needs(off, mentions, holds)
            .OnRequest();
        Reread(
            context,
            "k.r4",
            "read the reply of the bot",
            replyOfK,
            off,
            Emptied("referenced_message.content").WithBody("content", Json.NotEmpty)
        );
        Reread(context, "k.r5", "read the response to the message command again", responseOfK, off, Read("referenced_message.content"));
        scenario
            .Step("k.r6", "list the messages: the plain one")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "20")
            .Needs(off, a)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("$", Json.Item(a, "content", Json.Empty))
                    .Or(Readable, Expect.Status(200).WithBody("$", Json.Item(a, "content", Json.NotEmpty)))
            )
            .OnRequest();
        scenario
            .Step("k.r7", "read the pins: the plain message")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/pins")
            .Needs(off, pinned)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("items[0].message.id", Json.Is(a))
                    .WithBody("items[0].message.content", Json.Empty)
                    .Or(Readable, Expect.Status(200).WithBody("items[0].message.content", Json.NotEmpty))
            )
            .OnRequest();

        scenario
            .Step("l.1", "the bot forwards the plain message, which it cannot read")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "channel_id": {{{channel}}}, "message_id": {{{a}}} } }""")
            .Needs(off)
            .Expect(
                Expect
                    .Status(403)
                    .Code(160014)
                    .Or("160014 with the status 400", Expect.Status(400).Code(160014))
                    .Or("accepted, the copy empty", Expect.Status(200).WithBody("message_snapshots[0].message.content", Json.Empty))
                    .Or("accepted, the copy readable", Expect.Status(200).WithBody("message_snapshots[0].message.content", Json.NotEmpty))
                    .Or("accepted, without a readable copy", Expect.Status(200))
                    .Or("refused as forbidden with another code", Expect.Status(403))
                    .Or("refused with another code", Expect.Status(400))
            )
            .Observe("error code", "code")
            .Observe("error text", "message")
            .OnRequest();

        scenario
            .Step("m.1", "the bot forwards the system message of the pin (type 6, of the operator)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "channel_id": {{{channel}}}, "message_id": {{{pinned}}} } }""")
            .Needs(off)
            .Expect(ForwardOfSystemMessage())
            .Observe("error code", "code")
            .Observe("error text", "message")
            .OnRequest();

        JoinMessage(context, off);

        // The control of the propagation: the same read as k.r1, after the forwards.
        Reread(
            context,
            "k.r8",
            "read the plain message again: another result than k.r1 shows a change still spreading",
            a,
            off,
            Emptied("content")
        );

        scenario
            .Step("k.z1", "the user enables the intent again")
            .Human(
                $"In the Developer Portal, open the application of the probe (Bot > Privileged Gateway Intents), turn MESSAGE CONTENT INTENT back ON and save",
                HumanCompletion.Enter()
            )
            .OnRequest();
        scenario
            .Step("k.z2", "the application has the intent again")
            .Rest(HttpMethod.Get, $"/applications/@me")
            .Expect(
                IntentFlags(
                    enabled: true,
                    "MESSAGE_CONTENT still shows as disabled in the portal: enable it and save (nothing to launch again)"
                )
            )
            .Undoes(undo)
            .OnRequest();
    }

    // The join message of the procedure: a channel of the guild whose newest message is one, when the configuration names it.
    private static void JoinMessage(Context context, Ref off)
    {
        var (scenario, guild, channel, _) = context;
        var joins = scenario.OptionalChannel("Join");
        scenario
            .Step("m.2", "read $Join: a channel of $G1")
            .Rest(HttpMethod.Get, $"/channels/{joins}")
            .Needs(off)
            .CaptureIfMatched("id", out var joinsOfG1, "joinsOfG1")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(joins)).WithBody("guild_id", Json.Is(guild)))
            .OnRequest();
        scenario
            .Step("m.3", "read the newest message of $Join: a join message (type 7)")
            .Rest(HttpMethod.Get, $"/channels/{joinsOfG1}/messages")
            .Query("limit", "1")
            .CaptureIfMatched("[0].id", out var join, "join")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(7))
                    .Or("the newest message of $Join is not a join message: nothing is sent", Expect.Status(200))
            )
            .OnRequest();
        scenario
            .Step("m.4", "the bot forwards the join message (type 7)")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$$"""{"message_reference": {"type": 1, "channel_id": {{{joinsOfG1}}}, "message_id": {{{join}}} } }""")
            .Needs(off)
            .Expect(ForwardOfSystemMessage())
            .Observe("error code", "code")
            .Observe("error text", "message")
            .OnRequest();
    }

    private static StepBuilder GiveRole(Context context, string number, Ref role) =>
        context
            .Scenario.Step(number, "give the temporary role to the bot")
            .Rest(HttpMethod.Put, $"/guilds/{context.Guild}/members/{context.Scenario.Bot}/roles/{role}")
            .Expect(Expect.Status(204));

    // The proof that the bot holds the role: the reference has a value only then, and what judges a role mention needs it.
    private static Ref ReadRole(Context context, string number, Ref role, string name, bool onRequest = false)
    {
        var step = context
            .Scenario.Step(number, "read that the bot holds the role")
            .Rest(HttpMethod.Get, $"/guilds/{context.Guild}/members/{context.Scenario.Bot}")
            .CaptureIfMatched("user.id", out var holds, name)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("roles", Json.Holds(role))
                    .Or("the bot does not hold the role: what the role mention shows would prove nothing", Expect.Status(200))
            );
        if (onRequest)
        {
            step.OnRequest();
        }

        return holds;
    }

    // A message the operator makes: the gesture ends on it, and its content is judged in the window that holds that same dispatch.
    private static Ref Gesture(
        Context context,
        string number,
        string title,
        ProbeText instruction,
        DispatchMatcher identify,
        string path,
        bool hidden,
        string name,
        bool omitted = false,
        bool onRequest = false,
        Ref? given = null
    )
    {
        var step = context
            .Scenario.Step(number, title)
            .Human(instruction, HumanCompletion.Event(identify).In(context.Channel))
            .Capture("id", out var message, name)
            .ExpectDispatches(context.Bot, window => Judged(window, context.Channel, identify, path, hidden, omitted, given));
        if (onRequest)
        {
            step.OnRequest();
        }

        return message;
    }

    // The expected shape first, the other one named: both record the shape of every content field. The scope also names what the
    // window depends on (given): no frame is of it, but without its value (a skipped gesture) the window is inconclusive.
    private static DispatchWindowBuilder Judged(
        DispatchWindowBuilder window,
        Ref channel,
        DispatchMatcher identify,
        string path,
        bool hidden,
        bool omitted = false,
        Ref? given = null
    )
    {
        var empty = omitted ? Json.Omitted : Json.Empty;
        // The content of an interaction is that of the message of its component.
        string[] shapes =
            path.StartsWith("message.", StringComparison.Ordinal) ? ["message.content", path]
            : ContentFields.Contains(path) ? ContentFields
            : [.. ContentFields, path];
        return window
            .Scope(given is null ? [channel] : [channel, given])
            .InOrder(identify.Where(path, hidden ? empty : Json.NotEmpty).ObservingShape(shapes))
            .Or(hidden ? Readable : Hidden, other =>
                other.InOrder(identify.Where(path, hidden ? Json.NotEmpty : empty).ObservingShape(shapes))
            );
    }

    private static DispatchMatcher Plain(Ref author, JsonExpectation? roles = null, bool everyone = false) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("author.id", Json.Is(author))
            .Where("type", Json.Is(0))
            .Where("message_reference", Json.AbsentOrNull)
            .Where("mention_everyone", Json.Is(everyone))
            .Where("mentions[0]", Json.Absent)
            .Where("mention_roles[0]", roles ?? Json.Absent);

    private static DispatchMatcher Mentioning(Context context) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("author.id", Json.Is(context.Operator))
            .Where("type", Json.Is(0))
            .Where("message_reference", Json.AbsentOrNull)
            .Where("mentions[0].id", Json.Is(context.Scenario.Bot));

    private static DispatchMatcher ReplyToTheBot(Context context, Ref cited) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("author.id", Json.Is(context.Operator))
            .Where("message_reference.message_id", Json.Is(cited))
            .Where("mentions[0].id", Json.Is(context.Scenario.Bot));

    private static DispatchMatcher ReplyOfTheBot(Context context, Ref cited) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("author.id", Json.Is(context.Scenario.Bot))
            .Where("message_reference.message_id", Json.Is(cited));

    private static DispatchMatcher Forward(Context context, Ref source) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("author.id", Json.Is(context.Operator))
            .Where("message_reference.type", Json.Is(1))
            .Where("message_reference.message_id", Json.Is(source));

    // The gesture of a message command on a message: the answer must follow at once (3 s), so the window is short.
    private static (Ref Interaction, SecretRef Token) MessageCommand(
        Context context,
        string number,
        ProbeText instruction,
        Ref menu,
        Ref target,
        bool onRequest = false
    )
    {
        var name = number.Replace(".", string.Empty, StringComparison.Ordinal);
        var step = context
            .Scenario.Step(number, "the operator runs the message command on that message")
            .Human(instruction, HumanCompletion.Command(menu).In(context.Channel))
            .Capture("id", out var interaction, "command" + name)
            .CaptureSecret("token", "interaction-token", out var token, "token" + name)
            .ExpectDispatches(context.Bot, window =>
            {
                var used = Dispatch.Named("INTERACTION_CREATE").Where("data.target_id", Json.Is(target));
                window
                    .Scope(context.Channel, target)
                    .InOrder(used.Where("data.resolved.messages", Json.Entry(target, "content", Json.NotEmpty)))
                    .Or(Hidden, other => other.InOrder(used.Where("data.resolved.messages", Json.Entry(target, "content", Json.Empty))))
                    .Window(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2));
            });
        if (onRequest)
        {
            step.OnRequest();
        }

        return (interaction, token);
    }

    private static StepBuilder Witness(Context context, string number, string title, Ref message, RestExpectation expectation) =>
        context
            .Scenario.Step(number, title)
            .Rest(HttpMethod.Get, $"/channels/{context.Channel}/messages/{message}")
            .Expect(expectation)
            .ObserveShape("fields of the message, over REST", "$");

    private static void Reread(Context context, string number, string title, Ref message, Ref off, RestExpectation expectation) =>
        Witness(context, number, title, message, expectation).Needs(off, message).OnRequest();

    // The value is there for an application that has the intent.
    private static RestExpectation Read(string path) =>
        Expect.Status(200).WithBody(path, Json.NotEmpty).Or("empty or absent over REST", Expect.Status(200));

    // The value is emptied for an application that has no intent.
    private static RestExpectation Emptied(string path) =>
        Expect.Status(200).WithBody(path, Json.Empty).Or(Readable, Expect.Status(200).WithBody(path, Json.NotEmpty));

    // A reply of the bot, read with the intent: the witness of what the dispatch of the same reply may have emptied.
    private static RestExpectation Referenced(Ref cited) =>
        Expect
            .Status(200)
            .WithBody("type", Json.Is(19))
            .WithBody("message_reference.message_id", Json.Is(cited))
            .WithBody("referenced_message.content", Json.NotEmpty)
            .Or("the replied-to content is empty over REST", Expect.Status(200).WithBody("referenced_message.content", Json.Empty));

    private static RestExpectation TargetInResponse() =>
        Expect
            .Status(200)
            .WithBody("resource.message.referenced_message.content", Json.NotEmpty)
            .Or(
                "the target is empty in the response",
                Expect.Status(200).WithBody("resource.message.referenced_message.content", Json.Empty)
            )
            .Or("the response has no referenced_message", Expect.Status(200).WithBody("resource.message.referenced_message", Json.Omitted));

    private static RestExpectation IntentFlags(bool enabled, string otherwise) =>
        Expect
            .Status(200)
            .WithBody("flags", enabled ? Json.AnyBit(MessageContentFlags) : Json.NoBit(MessageContentFlags))
            .Or(
                otherwise,
                Expect.Status(200).WithBody("flags", enabled ? Json.NoBit(MessageContentFlags) : Json.AnyBit(MessageContentFlags))
            );

    private static RestExpectation UnverifiedWithTheIntent() =>
        Expect
            .Status(200)
            .WithBody("flags", Json.AnyBit(LimitedIntentFlag))
            .WithBody("flags", Json.NoBit(VerifiedIntentFlag))
            .Or(
                "the intent is that of a verified application: k to m are for an unverified test application",
                Expect.Status(200).WithBody("flags", Json.AnyBit(VerifiedIntentFlag))
            )
            .Or(
                "MESSAGE_CONTENT is disabled in the portal: enable it, leave it enabled, launch again, and turn it off when k.off1 asks",
                Expect.Status(200).WithBody("flags", Json.NoBit(MessageContentFlags))
            );

    private static RestExpectation ForwardOfSystemMessage() =>
        Expect
            .Status(400)
            .Code(50021)
            .Or("judged unreadable before its type (403 160014)", Expect.Status(403).Code(160014))
            .Or("accepted", Expect.Status(200))
            .Or("refused with another code", Expect.Status(400))
            .Or("refused as forbidden with another code", Expect.Status(403));
}
