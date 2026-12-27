using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-017: pins and typing, idempotence, the order of the facts, the codes, and the three points that complete it (UR-141, UR-142,
/// UR-143). The expectation of a step is what the fake does, aligned on the runs of 2026-12-06 and 2026-12-27; what the fake did
/// before, and what Discord might do instead, are named alternatives. The order of the dispatches is read on a NetCord client behind
/// the capturing transport, in a window that opens before the request and closes after 2 s without a dispatch of its scope. A step
/// whose dispatches a later window could take for its own has a window too.
/// <para>
/// Discord does not keep <c>MESSAGE_UPDATE</c> and <c>CHANNEL_PINS_UPDATE</c> in a stable order: each pin or unpin step with a
/// window requires both, in any order, and the order of each step is read in <c>observed_text</c>.
/// </para>
/// </summary>
internal sealed class Ur017Pins : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-017";

    /// <inheritdoc />
    public string Title => "Pins and typing: idempotence, order of the facts, codes";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1, and $M a message of the bot in it.
        var channel = scenario.TempTextChannel(g1, "ur017", replaces: "CH1");
        var pinned = scenario.TempMessage(channel, "probe message M");
        var spare = scenario.TempMessage(channel, "probe message, never pinned by step 1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildMessageTyping);

        // 259 in all: the two messages of the preparation, the 251 of step 3, then one per message sent by a step.
        const string ChannelRate = "5 messages per 5 s per channel";
        scenario.Costs(Cost.Quota("messages-create", 2, ChannelRate));
        scenario.CostsOf(Cost.Quota("messages-create", 251, ChannelRate), "3.a");
        scenario.CostsOf(Cost.Note("the 251 messages of step 3 take about 4 minutes of waits"), "3.a");
        scenario.CostsOf(Cost.Quota("messages-create", 1, ChannelRate), "6.b", "6.f", "6.o", "6.r", "6.v", "7.d");
        DeclareDeviations(scenario);

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES, GUILD_MESSAGE_TYPING)").Connect(bot);

        var system = Idempotence(scenario, bot, channel, pinned, spare);
        UnpinTheOnlyPin(scenario, bot, channel, pinned, spare);
        Limit(scenario, channel, system);
        ChannelsWithoutDiscussion(scenario, bot, g1, channel);

        // Step 5: the date of `before`.
        scenario
            .Step("5", "list the pins with before=yesterday")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/pins")
            .Query("before", "yesterday")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50035)
                    .FieldError("before", "DATE_TIME_TYPE_PARSE", "Could not parse yesterday. Should be ISO8601.")
                    .Or(Former("DATE_TYPE_PARSE"), Expect.Status(400).Code(50035).FieldError("before", "DATE_TYPE_PARSE"))
            )
            .Observe("errors tree", "errors");

        PinsReadBackAndDeleted(scenario, bot, g1);
        ChannelObjectsOfTheGateway(scenario, g1);

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static void DeclareDeviations(ScenarioBuilder scenario)
    {
        scenario.Deviation(
            "0.connect: the procedure's \"bot connected with GUILDS + GUILD_MESSAGES\" is a handle connected by the run, and closed by 9.disconnect; GUILD_MESSAGE_TYPING is added for UR-141 (4)"
        );
        scenario.Deviation(
            "1.a and 2.a: the first pin of the point's step 1 is also its step 2 (the dispatches of the pin are read there); step 2 then unpins that same message, the only pin of the channel"
        );
        scenario.Deviation(
            "1: the message that was never pinned is a second message of the bot ($M2, created before step 1); 1.d reads the channel to count the system messages"
        );
        scenario.Deviation(
            "2.c and 2.d are added from the last sentence of hypothesis 2 (deleting a pinned message removes the pin without CHANNEL_PINS_UPDATE)"
        );
        scenario.Deviation(
            "3.a and 3.b: the 251 messages are sent by the run and pinned one by one; 250 pins are expected, the 251st refused"
        );
        scenario.Deviation(
            "3.c: the system message pinned is the one of 1.a; 3.d (a message of type 20) needs a slash command run by a human"
        );
        scenario.Deviation(
            "4: $CAT is a category created by the run; $FORUM a forum channel created by the run, which needs a Community guild (4.d to 4.f are then inconclusive); 4.0 is the control of UR-141 (does the bot receive its own TYPING_START)"
        );
        scenario.Deviation("5: the query is before=yesterday as the procedure says (hier translated), not a date");
        scenario.Deviation(
            "6: UR-143, and the pins read back (GET channel, GET pins, a valid before), in a new channel of its own; 6.q reads the channel after the unpin of 6.p, and 6.r to 6.z, added to the point, pin two messages, delete the newest, unpin a message that is not pinned and read the channel again"
        );
        scenario.Deviation(
            "Discord has no stable order between MESSAGE_UPDATE and CHANNEL_PINS_UPDATE: each pin and unpin with a window requires both, in any order (the point writes one order); the order is read in observed_text"
        );
        scenario.Deviation("4.c: the absence of TYPING_START in a category only means something if 4.0 is a match");
        scenario.Deviation(
            "7: UR-142, on a second handle connected after its channels exist; GUILD_CREATE (7.connect) is read by the analysis in the journal, the tool cannot pick a channel of its channels array"
        );
        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which connects the bot: --steps 0,1,2 and not --steps 1,2, or the windows of dispatches are inconclusive (7 connects its own handle); 2.a needs 1.a, which pins $M (without it, 2.a unpins a message that is not pinned and shows a false instability of the order); step 3 is rerun with --steps 0,1.a,1.d,2.a,3: 3.c needs the system message, and 2.a unpins $M, or the 250th pin of 3.b is refused; group 6 is rerun as a whole (--steps 0,6), its steps build on each other"
        );
    }

    private static string Former(string label) => ScenarioLabels.FormerFake(label, "PAR-REST-06A");

    private static string Former06B(string label) => ScenarioLabels.FormerFake(label, "PAR-REST-06B");

    /// <summary>Step 1: pinning twice and unpinning what was never pinned. Returns the system message of the pin.</summary>
    private static Ref Idempotence(ScenarioBuilder scenario, GatewayHandle bot, Ref channel, Ref pinned, Ref spare)
    {
        scenario
            .Step("1.a", "pin $M for the first time (MESSAGE_UPDATE before the system message)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), pinned));

        scenario
            .Step("1.b", "pin $M again (idempotent, no fact)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(channel).Never("MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE", "MESSAGE_CREATE"));

        scenario
            .Step("1.c", "unpin a message that was never pinned (both facts are still sent)")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{spare}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                Unpin(window.Scope(channel), spare, Json.Present)
                    .Or("a null date although a pin is left", other => other.AnyOrder(Updated(spare, false), PinsUpdate(Json.Null)))
            );

        scenario
            .Step("1.d", "read the channel: a single system message")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages")
            .Query("limit", "10")
            .Capture("[0].id", out var system)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(6))
                    .WithBody("[1].type", Json.Is(0))
                    .WithBody("[2].type", Json.Is(0))
                    .WithBody("[3]", Json.Absent)
                    .Or("two system messages", Expect.Status(200).WithBody("[0].type", Json.Is(6)).WithBody("[1].type", Json.Is(6)))
            );

        return system;
    }

    /// <summary>Step 2: unpin the only pin, the timestamp of the channel, and the deletion of a pinned message.</summary>
    private static void UnpinTheOnlyPin(ScenarioBuilder scenario, GatewayHandle bot, Ref channel, Ref pinned, Ref spare)
    {
        scenario
            .Step("2.a", "unpin the only pin (CHANNEL_PINS_UPDATE with a null date)")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                Unpin(window.Scope(channel), pinned, Json.Null)
                    .Or("a date is sent although no pin is left", other => other.AnyOrder(Updated(pinned, false), PinsUpdate(Json.Present)))
            );

        scenario
            .Step("2.b", "read the channel: last_pin_timestamp after the last unpin")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("last_pin_timestamp", Json.Absent)
                    .Or(Former("last_pin_timestamp null"), Expect.Status(200).WithBody("last_pin_timestamp", Json.Null))
                    .Or("last_pin_timestamp kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
            )
            .Observe("last_pin_timestamp", "last_pin_timestamp");

        scenario
            .Step("2.c", "pin $M2, which step 2.d will delete")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{spare}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), spare));

        scenario
            .Step("2.d", "delete the pinned message: no CHANNEL_PINS_UPDATE")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{spare}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Deletion(window.Scope(channel), spare));
    }

    /// <summary>Step 3: the limit of pins and the system messages.</summary>
    private static void Limit(ScenarioBuilder scenario, Ref channel, Ref system)
    {
        scenario
            .Step("3.a", "send 251 messages to pin")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json($$"""{"content": "probe pin"}""")
            .Times(251)
            .CaptureEach("id", out var batch)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("3.b", "pin the 251 messages: the 251st is refused")
            .ForEach(HttpMethod.Put, batch, item => ProbeRoute.From("/channels/", channel, "/messages/pins/", item))
            .Expect(Expect.Status(204))
            .ExpectLast(
                Expect
                    .Status(400)
                    .Code(30003)
                    .Or("30003 as a 403", Expect.Status(403).Code(30003))
                    .Or("accepted: the limit is not 250", Expect.Status(204))
            );

        scenario
            .Step("3.c", "pin the system message \"pinned a message\" (type 6)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{system}")
            .Expect(
                Expect
                    .Status(400)
                    .Code(50021)
                    .Or("the limit is checked first", Expect.Status(400).Code(30003))
                    .Or("50021 as a 403", Expect.Status(403).Code(50021))
                    .Or("accepted", Expect.Status(204))
            );

        scenario
            .Step("3.d", "pin the message of a slash command (type 20)")
            .NotAutomated(
                "a message of type 20 only exists once a user ran a slash command: a human gesture (MP-04B); the point asks to note whether it is accepted (the fake refuses, 50021)"
            );
    }

    /// <summary>Step 4: channels without a discussion take a list of pins and a typing (UR-141: and dispatch the typing).</summary>
    private static void ChannelsWithoutDiscussion(ScenarioBuilder scenario, GatewayHandle bot, Ref guild, Ref channel)
    {
        scenario
            .Step("4.0", "control of UR-141: trigger typing in $CH1")
            .Rest(HttpMethod.Post, $"/channels/{channel}/typing")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Typing(scenario, channel))
                    .Or("no TYPING_START for the bot's own typing: UR-141 is not conclusive", other => other.Never("TYPING_START"))
            );

        scenario
            .Step("4.a", "create $CAT, a category")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        ListPinsAndType(scenario, bot, category, "4.b", "4.c", "category", window =>
            window
                .Scope(category)
                .Never("TYPING_START")
                .Or(Former06B("TYPING_START in a category"), other => other.InOrder(Typing(scenario, category)))
        );

        scenario
            .Step("4.d", "create $FORUM, a forum channel (Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-forum-<run>", "type": 15}""")
            .CaptureIfCreated("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));

        ListPinsAndType(scenario, bot, forum, "4.e", "4.f", "forum", window =>
            window.Scope(forum).InOrder(Typing(scenario, forum)).Or("no TYPING_START in a forum", other => other.Never("TYPING_START"))
        );
    }

    private static void ListPinsAndType(
        ScenarioBuilder scenario,
        GatewayHandle bot,
        Ref target,
        string listStep,
        string typingStep,
        string kind,
        Action<DispatchWindowBuilder> typing
    )
    {
        scenario
            .Step(listStep, $"list the pins of the {kind}")
            .Rest(HttpMethod.Get, $"/channels/{target}/messages/pins")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("items", Json.Present)
                    .WithBody("items[0]", Json.Absent)
                    .WithBody("has_more", Json.Is(false))
                    .Or(Former("50024"), Expect.Status(400).Code(50024))
            );

        scenario
            .Step(typingStep, $"trigger typing in the {kind}")
            .Rest(HttpMethod.Post, $"/channels/{target}/typing")
            .Expect(Expect.Status(204).Or(Former("50024"), Expect.Status(400).Code(50024)))
            .ExpectDispatches(bot, typing);
    }

    /// <summary>Step 6: the pins read back over REST, and <c>last_pin_timestamp</c> after deletions (UR-143).</summary>
    private static void PinsReadBackAndDeleted(ScenarioBuilder scenario, GatewayHandle bot, Ref guild)
    {
        scenario
            .Step("6.a", "create a new text channel")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-pins-<run>", "type": 0}""")
            .Capture("id", out var channel, "pinsChannel")
            .Cleanup(HttpMethod.Delete, $"/channels/{channel}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)));

        var first = Message(scenario, channel, "6.b", "send A", "probe pin A", "messageA");

        scenario
            .Step("6.c", "pin A")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{first}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), first));

        scenario
            .Step("6.d", "read the channel: last_pin_timestamp after A")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Capture("last_pin_timestamp", out var afterA)
            .Expect(Expect.Status(200).WithBody("last_pin_timestamp", Json.Present));

        scenario.Step("6.e", "B is pinned at least 2 s after A").Wait(TimeSpan.FromSeconds(2), "two distinct pin times");

        var second = Message(scenario, channel, "6.f", "send B", "probe pin B", "messageB");

        scenario
            .Step("6.g", "pin B")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{second}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), second));

        scenario
            .Step("6.h", "read the channel: REST format of last_pin_timestamp, after B")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Capture("last_pin_timestamp", out var afterB)
            .Expect(Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
            .Observe("last_pin_timestamp after B", "last_pin_timestamp");

        scenario
            .Step("6.i", "list the two pins: pinned_at, newest first")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/pins")
            .Capture("items[0].pinned_at", out var pinnedB)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("items[0].message.id", Json.Is(second))
                    .WithBody("items[0].message.pinned", Json.Is(true))
                    .WithBody("items[0].pinned_at", Json.Present)
                    .WithBody("items[1].message.id", Json.Is(first))
                    .WithBody("items[1].pinned_at", Json.Present)
                    .WithBody("items[2]", Json.Absent)
                    .WithBody("has_more", Json.Is(false))
                    .Or(
                        "oldest pin first",
                        Expect.Status(200).WithBody("items[0].message.id", Json.Is(first)).WithBody("items[1].message.id", Json.Is(second))
                    )
            )
            .Observe("pinned_at of A", "items[1].pinned_at");

        scenario
            .Step("6.j", "list the pins with a valid before, the pinned_at of B (exclusive)")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/pins")
            .Query("before", pinnedB)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("items[0].message.id", Json.Is(first))
                    .WithBody("items[1]", Json.Absent)
                    .WithBody("has_more", Json.Is(false))
                    .Or(
                        "before is inclusive",
                        Expect.Status(200).WithBody("items[0].message.id", Json.Is(second)).WithBody("items[1].message.id", Json.Is(first))
                    )
            );

        scenario
            .Step("6.k", "delete B: no CHANNEL_PINS_UPDATE")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{second}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Deletion(window.Scope(channel), second));

        scenario
            .Step("6.l", "read the channel: the date of the deleted pin of B is kept")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("last_pin_timestamp", Json.Is(afterB))
                    .Or(Former06B("the date of the pin of A again"), Expect.Status(200).WithBody("last_pin_timestamp", Json.Is(afterA)))
                    .Or("another date is kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
                    .Or("the key is gone with a pin left", Expect.Status(200).WithBody("last_pin_timestamp", Json.Absent))
            )
            .Observe("last_pin_timestamp after deleting B", "last_pin_timestamp");

        scenario
            .Step("6.m", "delete A, the last pinned message")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{first}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Deletion(window.Scope(channel), first));

        scenario
            .Step("6.n", "read the channel: the date of the deleted pin of B is still there")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("last_pin_timestamp", Json.Is(afterB))
                    .Or(Former06B("no last_pin_timestamp"), Expect.Status(200).WithBody("last_pin_timestamp", Json.Absent))
                    .Or("last_pin_timestamp null", Expect.Status(200).WithBody("last_pin_timestamp", Json.Null))
                    .Or("another date is kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
            )
            .Observe("last_pin_timestamp after deleting A", "last_pin_timestamp");

        // The window of 6.o keeps the creation of C out of the one of 6.p. It names C by its content: a window cannot use the ID its own
        // step captures.
        var third = Message(scenario, channel, "6.o", "send C, never pinned", "probe pin C", "messageC", step =>
            step.ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(
                        Dispatch.Named("MESSAGE_CREATE").Where("author.id", Json.Is(scenario.Bot)).Where("content", Json.Is("probe pin C"))
                    )
            )
        );

        scenario
            .Step("6.p", "unpin C in a channel whose pins were all deleted")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{third}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                Unpin(window.Scope(channel), third, Json.Null)
                    .Or("the date of a deleted pin is sent", other => other.AnyOrder(Updated(third, false), PinsUpdate(Json.Present)))
            );

        scenario
            .Step("6.q", "read the channel after 6.p: what the unpin left of the date")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("id", Json.Is(channel))
                    .WithBody("last_pin_timestamp", Json.Absent)
                    .Or("last_pin_timestamp null", Expect.Status(200).WithBody("last_pin_timestamp", Json.Null))
                    .Or("the date of a deleted pin is kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
            )
            .Observe("last_pin_timestamp after 6.p", "last_pin_timestamp");

        UnpinAfterTheNewestPinIsDeleted(scenario, bot, channel, third);
    }

    // Deleting the newest pin leaves its date; an unpin, even of a message that is not pinned, computes the date again.
    private static void UnpinAfterTheNewestPinIsDeleted(ScenarioBuilder scenario, GatewayHandle bot, Ref channel, Ref neverPinned)
    {
        var older = Message(scenario, channel, "6.r", "send D", "probe pin D", "messageD");

        scenario
            .Step("6.s", "pin D")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{older}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), older));

        scenario
            .Step("6.t", "read the channel: last_pin_timestamp after D")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Capture("last_pin_timestamp", out var afterD)
            .Expect(Expect.Status(200).WithBody("last_pin_timestamp", Json.Present));

        scenario.Step("6.u", "E is pinned at least 2 s after D").Wait(TimeSpan.FromSeconds(2), "two distinct pin times");

        var newer = Message(scenario, channel, "6.v", "send E", "probe pin E", "messageE");

        scenario
            .Step("6.w", "pin E")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{newer}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Pin(scenario, window.Scope(channel), newer));

        scenario
            .Step("6.w1", "read the channel: last_pin_timestamp after E")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Capture("last_pin_timestamp", out var afterE)
            .Expect(Expect.Status(200).WithBody("last_pin_timestamp", Json.Present));

        scenario
            .Step("6.x", "delete E, the newest pin")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{newer}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => Deletion(window.Scope(channel), newer));

        scenario
            .Step("6.y", "unpin C, which is not pinned, while D is the only pin left")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{neverPinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                Unpin(window.Scope(channel), neverPinned, Json.Present)
                    .Or("a null date although a pin is left", other => other.AnyOrder(Updated(neverPinned, false), PinsUpdate(Json.Null)))
            );

        scenario
            .Step("6.z", "read the channel: the date of the pin of D, the only one left")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("last_pin_timestamp", Json.Is(afterD))
                    .Or("the date of the deleted pin of E is kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Is(afterE)))
                    .Or("another date", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
                    .Or("the key is gone with a pin left", Expect.Status(200).WithBody("last_pin_timestamp", Json.Absent))
                    .Or("last_pin_timestamp null", Expect.Status(200).WithBody("last_pin_timestamp", Json.Null))
            )
            .Observe("last_pin_timestamp after the unpin of 6.y", "last_pin_timestamp");
    }

    /// <summary>Step 7: <c>last_pin_timestamp</c> in the channel objects of the Gateway, and <c>edited_timestamp</c> (UR-142).</summary>
    private static void ChannelObjectsOfTheGateway(ScenarioBuilder scenario, Ref guild)
    {
        var late = scenario.Gateway("late", GatewayIntents.Guilds | GatewayIntents.GuildMessages);
        var operatorUser = scenario.User("Operator");

        scenario
            .Step("7.a", "create a text channel that is never pinned")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-never-<run>", "type": 0}""")
            .Capture("id", out var never)
            .Cleanup(HttpMethod.Delete, $"/channels/{never}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)));

        scenario
            .Step("7.b", "create a text channel to pin and unpin")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-unpinned-<run>", "type": 0}""")
            .Capture("id", out var unpinned)
            .Cleanup(HttpMethod.Delete, $"/channels/{unpinned}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(0)));

        scenario
            .Step("7.c", "create a voice channel")
            .Rest(HttpMethod.Post, $"/guilds/{guild}/channels")
            .Json($$"""{"name": "probe-ur017-voice-<run>", "type": 2}""")
            .Capture("id", out var voice)
            .Cleanup(HttpMethod.Delete, $"/channels/{voice}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(2)));

        var message = Message(scenario, unpinned, "7.d", "send a message that is never edited", "probe never edited", "neverEdited");

        scenario
            .Step("7.e", "pin it before the connection")
            .Rest(HttpMethod.Put, $"/channels/{unpinned}/messages/pins/{message}")
            .Expect(Expect.Status(204));

        scenario
            .Step("7.f", "unpin it: the channel is entirely unpinned")
            .Rest(HttpMethod.Delete, $"/channels/{unpinned}/messages/pins/{message}")
            .Expect(Expect.Status(204));

        scenario
            .Step("7.connect", "connect a second handle: GUILD_CREATE arrives (its channels are read in the journal)")
            .Connect(late)
            .ExpectDispatches(late, window => window.Scope(guild).InOrder(Dispatch.Named("GUILD_CREATE").Where("id", Json.Is(guild))));

        scenario.Step("7.g", "read the voice channel without a pin").Rest(HttpMethod.Get, $"/channels/{voice}").Expect(NoPinDate(voice));

        scenario
            .Step("7.h", "open a 1:1 DM with the operator")
            .Rest(HttpMethod.Post, $"/users/@me/channels")
            .Json($$"""{"recipient_id": {{operatorUser}} }""")
            .Capture("id", out var dm)
            .Cleanup(HttpMethod.Delete, $"/channels/{dm}")
            .Expect(Expect.Status(200).WithBody("type", Json.Is(1)));

        scenario
            .Step("7.i", "read the DM, which has no pin")
            .Rest(HttpMethod.Get, $"/channels/{dm}")
            .Expect(NoPinDate(dm).Or("the DM has a last_pin_timestamp", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present)));

        scenario
            .Step("7.j", "pin the message: edited_timestamp in MESSAGE_UPDATE")
            .Rest(HttpMethod.Put, $"/channels/{unpinned}/messages/pins/{message}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(late, window => NotEdited(window.Scope(unpinned), message, true));

        scenario
            .Step("7.k", "unpin it: edited_timestamp in MESSAGE_UPDATE")
            .Rest(HttpMethod.Delete, $"/channels/{unpinned}/messages/pins/{message}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(late, window => NotEdited(window.Scope(unpinned), message, false));

        Rename(scenario, late, never, "7.l", "the never pinned channel", "a");
        Rename(scenario, late, unpinned, "7.m", "the unpinned channel", "b");
        Rename(scenario, late, voice, "7.n", "the voice channel", "c");

        scenario.Step("7.disconnect", "close the second handle").Disconnect(late);
    }

    private static Ref Message(
        ScenarioBuilder scenario,
        Ref channel,
        string number,
        string title,
        string content,
        string name,
        Action<StepBuilder>? also = null
    )
    {
        var step = scenario
            .Step(number, title)
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages")
            .Json(ProbeJson.FromLiteral(new System.Text.Json.Nodes.JsonObject { ["content"] = content }.ToJsonString()))
            .Capture("id", out var message, name)
            .Expect(Expect.Status(200));
        also?.Invoke(step);
        return message;
    }

    private static void Rename(ScenarioBuilder scenario, GatewayHandle late, Ref channel, string number, string what, string suffix)
    {
        scenario
            .Step(number, $"rename {what}: last_pin_timestamp in CHANNEL_UPDATE")
            .Rest(HttpMethod.Patch, $"/channels/{channel}")
            .Json(
                ProbeJson.FromLiteral(
                    new System.Text.Json.Nodes.JsonObject { ["name"] = $"probe-ur017-renamed-{suffix}-<run>" }.ToJsonString()
                )
            )
            .Expect(NoPinDate(channel))
            .ExpectDispatches(late, window =>
                window
                    .Scope(channel)
                    .InOrder(ChannelUpdate(channel, Json.Absent))
                    .Or("last_pin_timestamp is null in CHANNEL_UPDATE", other => other.InOrder(ChannelUpdate(channel, Json.Null)))
            );
    }

    private static RestExpectation NoPinDate(Ref channel) =>
        Expect
            .Status(200)
            .WithBody("id", Json.Is(channel))
            .WithBody("last_pin_timestamp", Json.Absent)
            .Or("last_pin_timestamp null", Expect.Status(200).WithBody("last_pin_timestamp", Json.Null));

    private static void NotEdited(DispatchWindowBuilder window, Ref message, bool pinned) =>
        window
            .AnyOrder(Updated(message, pinned).Where("edited_timestamp", Json.Null), PinsUpdate())
            .Or("edited_timestamp is set", other =>
                other.AnyOrder(Updated(message, pinned).Where("edited_timestamp", Json.Present), PinsUpdate())
            );

    // The two facts of a pin, in either order, then the system message, which follows both.
    private static void Pin(ScenarioBuilder scenario, DispatchWindowBuilder window, Ref message)
    {
        var update = Updated(message, true);
        var pins = PinsUpdate();
        var system = SystemMessage(scenario, message);
        window
            .AnyOrder(update, pins)
            .InOrder(system)
            .Or("the system message comes before both facts", other => other.InOrder(system).AnyOrder(update, pins))
            .Or("the system message comes between MESSAGE_UPDATE and CHANNEL_PINS_UPDATE", other => other.InOrder(update, system, pins))
            .Or("the system message comes between CHANNEL_PINS_UPDATE and MESSAGE_UPDATE", other => other.InOrder(pins, system, update))
            .Or("no system message", other => other.AnyOrder(update, pins).Never(AnySystemMessage()));
    }

    // The two facts of an unpin, pinned message or not, in either order; no system message.
    private static DispatchWindowBuilder Unpin(DispatchWindowBuilder window, Ref message, JsonExpectation pinDate) =>
        window
            .AnyOrder(Updated(message, false), PinsUpdate(pinDate))
            .Never(AnySystemMessage())
            .Or(Former("no dispatch"), other => other.Never("MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE").Never(AnySystemMessage()));

    // An unpin creates no system message; the creation of an ordinary message, dispatched late, is not one.
    private static DispatchMatcher AnySystemMessage() => Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(6));

    private static void Deletion(DispatchWindowBuilder window, Ref message) =>
        window
            .InOrder(Deleted(message))
            .Never("CHANNEL_PINS_UPDATE")
            .Or("CHANNEL_PINS_UPDATE after the deletion", other => other.InOrder(Deleted(message), PinsUpdate()));

    private static DispatchMatcher Deleted(Ref message) => Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(message));

    private static DispatchMatcher Updated(Ref message, bool pinned) =>
        Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(message)).Where("pinned", Json.Is(pinned)).Observing("edited_timestamp");

    private static DispatchMatcher PinsUpdate() => Dispatch.Named("CHANNEL_PINS_UPDATE").Observing("last_pin_timestamp");

    private static DispatchMatcher PinsUpdate(JsonExpectation pinDate) => PinsUpdate().Where("last_pin_timestamp", pinDate);

    private static DispatchMatcher ChannelUpdate(Ref channel, JsonExpectation pinDate) =>
        Dispatch.Named("CHANNEL_UPDATE").Where("id", Json.Is(channel)).Where("last_pin_timestamp", pinDate);

    private static DispatchMatcher Typing(ScenarioBuilder scenario, Ref channel) =>
        Dispatch.Named("TYPING_START").Where("channel_id", Json.Is(channel)).Where("user_id", Json.Is(scenario.Bot));

    private static DispatchMatcher SystemMessage(ScenarioBuilder scenario, Ref message) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("type", Json.Is(6))
            .Where("author.id", Json.Is(scenario.Bot))
            .Where("message_reference.message_id", Json.Is(message));
}
