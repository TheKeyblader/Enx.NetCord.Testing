using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-161: whether a reply still pings the author it cites after it is edited. The variant of ADR 0015, amendment 15G, section 4:
/// every reply cites a message of the bot itself, so that only the bot can be notified. The expectation of a step is the hypothesis
/// of the point ("as at the creation", which the fake follows); "never" and "always" are named alternatives. The witness with a human
/// (steps 1 to 3 of the point) and its step 8 stay manual. The mentions of the <c>MESSAGE_UPDATE</c> of each edit are observed in a
/// window of its own.
/// </summary>
internal sealed class Ur161ReplyPingAfterEdit : IProbeScenario
{
    private const string Ping = "the cited author is mentioned";
    private const string NoPing = "the cited author is not mentioned";

    /// <inheritdoc />
    public string Id => "UR-161";

    /// <inheritdoc />
    public string Title => "Ping of a reply after it is edited (the bot cites itself)";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var guild = scenario.Guild("G1");
        var channel = scenario.TempTextChannel(guild, "ur161", replaces: "CH1");
        var q1 = scenario.TempMessage(channel, "probe ur161 q1");
        var q2 = scenario.TempMessage(channel, "probe ur161 q2");
        var q3 = scenario.TempMessage(channel, "probe ur161 q3");
        var q4 = scenario.TempMessage(channel, "probe ur161 q4");
        var q5 = scenario.TempMessage(channel, "probe ur161 q5");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        DeclareDeviations(scenario);

        scenario.Step("0.connect", "connect the bot: it reads the dispatches of every step").Connect(bot);

        // Steps 1 and 2: the two replies.
        var r1 = Reply(scenario, bot, channel, "1", "reply $R1 to $Q1, without any allowed_mentions", q1, "r1", ping: true);
        var r2 = Reply(scenario, bot, channel, "2", "reply $R2 to $Q2, without a ping (replied_user false)", q2, "r2", ping: false);

        // Step 3: the targets exist.
        Edit(scenario, bot, channel, "3.a", "edit the content of $R1 (created with a ping)", r1, "a", null, true);
        Edit(scenario, bot, channel, "3.b", "edit the content of $R2 (created without a ping)", r2, "a", null, false);

        // Step 4: the targets are deleted.
        Delete(scenario, bot, channel, "4.a", "delete $Q1", q1);
        Delete(scenario, bot, channel, "4.b", "delete $Q2", q2);
        Edit(scenario, bot, channel, "4.c", "edit $R1, whose target is deleted", r1, "b", null, true);
        Edit(scenario, bot, channel, "4.d", "edit $R2, whose target is deleted", r2, "b", null, false);

        // Step 5: an explicit allowed_mentions, then an edit without one.
        Explicit(scenario, bot, channel, "5", r1, r2);

        // Step 6: the same on two new replies whose target exists.
        var r61 = Reply(scenario, bot, channel, "6.a", "reply $R6 to $Q3, without any allowed_mentions", q3, "r6", ping: true);
        var r62 = Reply(scenario, bot, channel, "6.b", "reply $R7 to $Q3, without a ping", q3, "r7", ping: false);
        Explicit(scenario, bot, channel, "6", r61, r62, offset: 'c');

        // Step 7: the callback of a button, targets deleted.
        var r3 = Reply(scenario, bot, channel, "7.a", "reply $R3 to $Q4, with a ping and a button", q4, "r3", ping: true, withButton: true);
        var r4 = Reply(
            scenario,
            bot,
            channel,
            "7.b",
            "reply $R4 to $Q5, without a ping and with a button",
            q5,
            "r4",
            false,
            withButton: true
        );
        Delete(scenario, bot, channel, "7.c", "delete $Q4", q4);
        Delete(scenario, bot, channel, "7.d", "delete $Q5", q5);
        ProbeText clickA = $"In {channel}, click the button \"Probe: A\" of a reply of the bot, once; the next step answers it.";
        ProbeText clickB = $"In {channel}, click the button \"Probe: B\" of a reply of the bot, once; the next step answers it.";
        Click(scenario, bot, channel, "7.e", "7.f", "A", "a", clickA, r3, expectPing: true);
        Click(scenario, bot, channel, "7.g", "7.h", "B", "b", clickB, r4, expectPing: false);

        scenario
            .Step("8", "edit a reply to hold a mention and @everyone, then answer its button by a callback 7 with components only")
            .NotAutomated(
                "it writes @everyone in a text Discord could read again: never sent by the tool (ADR 0015, amendment 15G, section 4); do it by hand"
            );
        scenario
            .Step("witness", "steps 1 to 3 of the point with a human $U as the cited author")
            .NotAutomated(
                "it says whether the rule depends on the cited author; a reply to a human is never sent by the tool (ADR 0015, amendment 15G, section 4)"
            );
    }

    private static void DeclareDeviations(ScenarioBuilder scenario)
    {
        scenario.Deviation(
            "the cited author is the bot itself, not a human $U (ADR 0015, amendment 15G, section 4): every $Q is a message of the bot, sent before step 1; step 1 is a precondition, the run decides nothing if the bot is not in its own mentions"
        );
        scenario.Deviation(
            "2, 6.b and 7.b: allowed_mentions {\"parse\": [], \"replied_user\": false}, where the point writes parse [\"users\"]: the guard never sends a parse that is not empty"
        );
        scenario.Deviation("6: both new replies cite $Q3; 7: the callback sends content only, the button stays on the message");
        scenario.Deviation(
            "the expectation is on the REST response; the mentions of the MESSAGE_CREATE and MESSAGE_UPDATE of each step are observed in its window"
        );
        scenario.Costs(
            Cost.Note(
                "run alone: a message with a mention left by another scenario of the launch makes the guard refuse the callbacks 7.f and 7.h; a partial rerun takes 0 and the precondition 1: --steps 0,1,2,5, --steps 0,1,6 or --steps 0,1,7"
            )
        );
    }

    // A reply of the bot to its own message. With a ping, it needs the exception self-reply.
    private static Ref Reply(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref channel,
        string number,
        string title,
        Ref cited,
        string name,
        bool ping,
        bool withButton = false
    )
    {
        var step = scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(Body(cited, ping, withButton))
            .KeepAllowedMentions()
            .Capture("id", out var reply, name)
            .Expect(ping ? Created(scenario, cited) : CreatedWithoutPing(scenario, cited))
            .Observe("mentions", "mentions")
            // Named by the message it cites: a window cannot use the ID its own step captures.
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Dispatch.Named("MESSAGE_CREATE").Where("message_reference.message_id", Json.Is(cited)).Observing("mentions"))
            );
        if (ping)
        {
            step.SelfReply();
        }

        if (number == "1")
        {
            step.Precondition();
        }

        return reply;
    }

    // The point's bodies: no allowed_mentions at all with a ping, replied_user false without one. The two replies of step 7 carry a
    // button each.
    private static ProbeJson Body(Ref cited, bool ping, bool withButton) =>
        (ping, withButton) switch
        {
            (true, false) => $$$"""{"content": "probe ur161 ping", "message_reference": {"message_id": {{{cited}}} } }""",
            (false, false) =>
                $$$"""{"content": "probe ur161 silent", "message_reference": {"message_id": {{{cited}}} }, "allowed_mentions": {"parse": [], "replied_user": false} }""",
            (true, true) =>
                $$$"""{"content": "probe ur161 ping", "message_reference": {"message_id": {{{cited}}} }, "components": [{"type": 1, "components": [{"type": 2, "style": 1, "label": "Probe: A", "custom_id": "probe-ur161-a"} ] } ] }""",
            (false, true) =>
                $$$"""{"content": "probe ur161 silent", "message_reference": {"message_id": {{{cited}}} }, "allowed_mentions": {"parse": [], "replied_user": false}, "components": [{"type": 1, "components": [{"type": 2, "style": 1, "label": "Probe: B", "custom_id": "probe-ur161-b"} ] } ] }""",
        };

    private static RestExpectation Created(ScenarioBuilder scenario, Ref cited) =>
        Expect
            .Status(200)
            .WithBody("type", Json.Is(19))
            .WithBody("message_reference.message_id", Json.Is(cited))
            .WithBody("mentions[0].id", Json.Is(scenario.Bot))
            .Or(NoPing, Expect.Status(200).WithBody("mentions[0]", Json.Absent))
            .Or("the reply is refused", Expect.Status(400));

    private static RestExpectation CreatedWithoutPing(ScenarioBuilder scenario, Ref cited) =>
        Expect
            .Status(200)
            .WithBody("type", Json.Is(19))
            .WithBody("message_reference.message_id", Json.Is(cited))
            .WithBody("mentions[0]", Json.Absent)
            .Or(Ping, Expect.Status(200).WithBody("mentions[0].id", Json.Is(scenario.Bot)))
            .Or("the reply is refused", Expect.Status(400));

    // Mentioned or not, as the point expects of the fake; the other issue is named.
    private static RestExpectation Listed(ScenarioBuilder scenario, string path, bool listed, string otherwise) =>
        listed
            ? Expect
                .Status(200)
                .WithBody($"{path}[0].id", Json.Is(scenario.Bot))
                .Or(otherwise, Expect.Status(200).WithBody($"{path}[0]", Json.Absent))
            : Expect
                .Status(200)
                .WithBody($"{path}[0]", Json.Absent)
                .Or(otherwise, Expect.Status(200).WithBody($"{path}[0].id", Json.Is(scenario.Bot)));

    private static void Edit(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref channel,
        string number,
        string title,
        Ref reply,
        string content,
        string? allowed,
        bool listed,
        string? otherwise = null
    )
    {
        var mentions = allowed is null ? string.Empty : $$""", "allowed_mentions": {{allowed}}""";
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Patch, $"/channels/{channel}/messages/{reply}")
            .Json(ProbeJson.FromLiteral($$"""{"content": "{{content}}"{{mentions}}}"""))
            .KeepAllowedMentions()
            .Expect(Listed(scenario, "mentions", listed, otherwise ?? (listed ? "never listed" : "always listed")))
            .Observe("mentions", "mentions")
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(Updated(reply)));
    }

    // Steps 5 and 6: replied_user true on the reply created without a ping, false on the one created with one, each followed by an
    // edit without allowed_mentions.
    private static void Explicit(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref channel,
        string step,
        Ref pinging,
        Ref silent,
        char offset = 'a'
    )
    {
        string Number(int index) => $"{step}.{(char)(offset + index)}";

        const string On = """{"parse": [], "replied_user": true}""";
        const string Off = """{"parse": []}""";
        Edit(scenario, bot, channel, Number(0), "replied_user true on the reply without a ping", silent, "c", On, true, "not added");
        Edit(scenario, bot, channel, Number(1), "then edit it without allowed_mentions", silent, "d", null, false, "the last edit decides");
        Edit(scenario, bot, channel, Number(2), "replied_user false on the reply with a ping", pinging, "c", Off, false, "kept");
        Edit(scenario, bot, channel, Number(3), "then edit it without allowed_mentions", pinging, "d", null, true, "the last edit decides");
    }

    private static void Delete(ScenarioBuilder scenario, GatewayHandle bot, Ref channel, string number, string title, Ref message) =>
        scenario
            .Step(number, title)
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{message}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(message))));

    // The callback leaves right after the click, within the 3 s of the interaction.
    private static void Click(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref channel,
        string clickStep,
        string callbackStep,
        string label,
        string button,
        ProbeText instruction,
        Ref reply,
        bool expectPing
    )
    {
        scenario
            .Step(clickStep, $"click the button {label}")
            .Human(instruction, HumanCompletion.Component($"probe-ur161-{button}").In(channel))
            .Capture("id", out var interaction, $"interaction{label}")
            .CaptureSecret("token", "interaction-token", out var token, $"token{label}");

        scenario
            .Step(callbackStep, $"answer the click of button {label} with a callback type 7 that writes content")
            .Rest(HttpMethod.Post, $"/interactions/{interaction}/{token}/callback", ProbeAuth.None)
            .Query("with_response", "true")
            .Json($$$"""{"type": 7, "data": {"content": "x"}}""")
            .KeepAllowedMentions()
            .Expect(Listed(scenario, "resource.message.mentions", expectPing, expectPing ? "never listed" : "always listed"))
            .Observe("mentions", "resource.message.mentions")
            .ExpectDispatches(bot, window => window.Scope(channel).InOrder(Updated(reply)));
    }

    private static DispatchMatcher Updated(Ref message) =>
        Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(message)).Observing("mentions");
}
