using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;
using static Enx.NetCord.Testing.Probe.Scenarios.ScenarioLabels;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-023: deleting a system message, <c>50021</c>. The expectation of a step is what Discord answered on 2026-12-10 (the "Réponse"
/// of the point), which the fake follows since PAR-REST-08A: deleting a system message of a type that is not deletable is 403
/// <c>50021</c> (observed for the type 21, extrapolated to 1 to 5), <c>bulk-delete</c> answers 204 and keeps such a message, the types
/// 6 and 24 are deleted. Step 5 (a bulk delete of non-deletable system messages alone) is still the hypothesis of the fake. The system
/// message of type 21 is the starter message of a thread the run creates from a message of its own channel, since a bot cannot create
/// a group DM; the second one of step 5 is the message of type 4 the renaming of that thread creates; the system message of type 6 is
/// the one the pin of a message creates.
/// </summary>
internal sealed class Ur023SystemMessageDelete : IProbeScenario
{
    /// <inheritdoc />
    public string Id => "UR-023";

    /// <inheritdoc />
    public string Title => "Deleting a system message: 50021";

    /// <inheritdoc />
    public void Describe(ScenarioBuilder scenario)
    {
        var g1 = scenario.Guild("G1");
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        // General substitution: the procedure's $CH1 is a temporary text channel of $G1. A second one holds the pin of step 4, so that the
        // newest message of the channel is the system message of that pin and nothing else.
        var channel = scenario.TempTextChannel(g1, "ur023", replaces: "CH1");
        var pinChannel = scenario.TempTextChannel(g1, "ur023-pin");
        var parent = scenario.TempMessage(channel, "probe message, parent of the thread of step 1");
        var pinned = scenario.TempMessage(pinChannel, "probe message to pin");

        scenario.Deviation(
            "1: the system message of type 21 is the starter message of a public thread the run creates from a message of the bot in $CH1 (1.a): a bot cannot create the group DM the point proposes; the thread is deleted at the end"
        );
        scenario.Deviation(
            "1.b reads the messages of the thread to find the starter message; if Discord lists none (or none of type 21), 1.c, 3 and 5 are inconclusive or deal with another message of the thread, which is a message of the bot only"
        );
        scenario.Deviation(
            "2: a system message whose author is the other party of a DM needs that party to act (a call, a pin by the operator in the DM): a human gesture (MP-04B)"
        );
        scenario.Deviation(
            "3: the system message that cannot be deleted is the starter message of the thread of 1.a, with an ordinary message of the bot sent in the thread by 3.a; 3.c reads what is left"
        );
        scenario.Deviation(
            "4: the message $M is pinned in a second temporary channel, whose newest message is then the system message of type 6"
        );
        scenario.Deviation(
            "5: the two system messages are of one thread, a bulk delete naming one channel: its starter message (type 21) and the message of type 4 that renaming it creates (5.a)"
        );
        scenario.Deviation(
            "the bot is connected (GUILDS, GUILD_MESSAGES) for the dispatches of 3.b, 5.a and 5.c; the MESSAGE_CREATE of type 4 of 5.a shows that the messages of the thread reach the bot: without it the absence of 5.c proves nothing"
        );
        scenario.Deviation("a partial rerun (--steps) must include 1.a and 1.b for 1.c, 3 and 5, and 4.a and 4.b for 4.c");

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        // Step 1: the starter message of a thread (type 21) is not deletable.
        scenario
            .Step("1.a", "create a public thread from a message of $CH1")
            .Rest(HttpMethod.Post, $"/channels/{channel}/messages/{parent}/threads")
            .Json($$"""{"name": "probe-ur023-thread-<run>"}""")
            .Capture("id", out var thread)
            .Cleanup(HttpMethod.Delete, $"/channels/{thread}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(11)));

        scenario
            .Step("1.b", "read the newest message of the thread: the starter message")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .Capture("[0].id", out var starter)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(21))
                    .Or("the thread lists no starter message", Expect.Status(200).WithBody("[0]", Json.Absent))
            )
            .Observe("starter message type", "[0].type");

        scenario
            .Step("1.c", "delete the starter message of the thread (type 21)")
            .Rest(HttpMethod.Delete, $"/channels/{thread}/messages/{starter}")
            .Expect(
                Expect
                    .Status(403)
                    .Code(50021)
                    .Or(FormerFake("50021 as a 400", "PAR-REST-08A"), Expect.Status(400).Code(50021))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
                    .Or("deleted", Expect.Status(204))
            )
            .Observe("error message", "message");

        // Step 2: a human step.
        scenario
            .Step("2", "delete a system message whose author is the other party, in a DM")
            .NotAutomated(
                "the other party must author a system message of the DM (a call, a pin made by the operator in the DM): a human gesture (MP-04B); the intended result is 403 50003"
            );

        // Step 3: bulk delete with an ordinary message and the starter message.
        scenario
            .Step("3.a", "send an ordinary message in the thread")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages")
            .Json($$"""{"content": "probe ordinary message"}""")
            .Capture("id", out var ordinary)
            .Expect(Expect.Status(200).WithBody("id", Json.Present));

        scenario
            .Step("3.b", "bulk delete the ordinary message and the starter message")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages/bulk-delete")
            .Json($$"""{"messages": [{{ordinary}}, {{starter}} ]}""")
            .Expect(
                Expect
                    .Status(204)
                    .Or("the system message is refused (50021)", Expect.Status(403).Code(50021))
                    .Or("refused for another reason", Expect.Status(400))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(thread)
                    .InOrder(Dispatch.Named("MESSAGE_DELETE_BULK").Where("ids", Json.Holds(ordinary)).Observing("ids"))
                    .Never(Dispatch.Named("MESSAGE_DELETE_BULK").Where("ids", Json.Holds(starter)))
                    .Or("the bulk event names the kept system message too", other =>
                        other.InOrder(Dispatch.Named("MESSAGE_DELETE_BULK").Where("ids", Json.Holds(starter)).Observing("ids"))
                    )
                    // One message only is deleted here.
                    .Or("a MESSAGE_DELETE is sent instead", other =>
                        other.InOrder(Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(ordinary))).Never("MESSAGE_DELETE_BULK")
                    )
            );

        scenario
            .Step("3.c", "read what the thread still holds")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(21))
                    .WithBody("[1]", Json.Absent)
                    .Or(FormerFake("both messages are deleted", "PAR-REST-08A"), Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or("nothing was deleted", Expect.Status(200).WithBody("[0].id", Json.Is(ordinary)).WithBody("[1].type", Json.Is(21)))
            )
            .Observe("messages left", "[0].type")
            .Observe("second message left", "[1].type");

        // Step 4: the system message of a pin (type 6) is deletable.
        scenario
            .Step("4.a", "pin the message $M")
            .Rest(HttpMethod.Put, $"/channels/{pinChannel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204));

        scenario
            .Step("4.b", "read the newest message of the channel: the system message of the pin (type 6)")
            .Rest(HttpMethod.Get, $"/channels/{pinChannel}/messages")
            .Query("limit", "1")
            .Capture("[0].id", out var system)
            .Expect(Expect.Status(200).WithBody("[0].type", Json.Is(6)))
            .Observe("system message type", "[0].type");

        scenario
            .Step("4.c", "delete the system message of the pin (type 6)")
            .Rest(HttpMethod.Delete, $"/channels/{pinChannel}/messages/{system}")
            .Expect(Expect.Status(204).Or("refused like the types that are not deletable", Expect.Status(403).Code(50021)));

        // Step 5: a bulk delete of non-deletable system messages alone (PAR-REST-08A).
        scenario
            .Step("5.a", "rename the thread: a system message of type 4")
            .Rest(HttpMethod.Patch, $"/channels/{thread}")
            .Json($$"""{"name": "probe-ur023-thread-<run>-renamed"}""")
            .Expect(Expect.Status(200).WithBody("id", Json.Is(thread)))
            // The witness of the silence of 5.c.
            .ExpectDispatches(bot, window =>
                window
                    .Scope(thread)
                    .InOrder(Dispatch.Named("MESSAGE_CREATE").Where("type", Json.Is(4)))
                    .Or("no MESSAGE_CREATE for the renaming", other => other.Never("MESSAGE_CREATE"))
            );

        scenario
            .Step("5.b", "read the newest message of the thread: the message of the renaming (type 4)")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "1")
            .CaptureIfMatched("[0].id", out var renamed)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].type", Json.Is(4))
                    .Or("the renaming created no message", Expect.Status(200).WithBody("[0].type", Json.Is(21)))
            )
            .Observe("renaming message type", "[0].type");

        scenario
            .Step("5.c", "bulk delete the two system messages, no ordinary message")
            .Rest(HttpMethod.Post, $"/channels/{thread}/messages/bulk-delete")
            .Json($$"""{"messages": [{{starter}}, {{renamed}} ]}""")
            .Expect(
                Expect
                    .Status(204)
                    .Or("the system messages are refused (50021)", Expect.Status(403).Code(50021))
                    .Or("refused for another reason", Expect.Status(400))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message")
            .ExpectDispatches(bot, window =>
                window
                    .Scope(thread)
                    .Never("MESSAGE_DELETE_BULK", "MESSAGE_DELETE")
                    .Or("a MESSAGE_DELETE_BULK is sent", other => other.InOrder(Dispatch.Named("MESSAGE_DELETE_BULK").Observing("ids")))
            );

        scenario
            .Step("5.d", "read the thread: both system messages are still there")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .Needs(renamed)
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0].id", Json.Is(renamed))
                    .WithBody("[1].id", Json.Is(starter))
                    .Or("both system messages are deleted", Expect.Status(200).WithBody("[0]", Json.Absent))
                    .Or(
                        "only the starter message (type 21) is deleted",
                        Expect.Status(200).WithBody("[0].id", Json.Is(renamed)).WithBody("[1]", Json.Absent)
                    )
                    .Or(
                        "only the message of the renaming (type 4) is deleted",
                        Expect.Status(200).WithBody("[0].id", Json.Is(starter)).WithBody("[1]", Json.Absent)
                    )
            )
            .Observe("messages left", "[0].type")
            .Observe("second message left", "[1].type");

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }
}
