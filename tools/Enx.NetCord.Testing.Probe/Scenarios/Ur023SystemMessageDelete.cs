using Enx.NetCord.Testing.Probe.Model;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-023: deleting a system message, <c>50021</c>. The expectation of a step is the hypothesis of the point (M1-REST-05B), which
/// the fake follows: the types of the column "Deletable" of the docs that say no (1 to 5, 21) are refused with 400 <c>50021</c>, the
/// types 6 and 24 are deleted, and <c>bulk-delete</c> never produces <c>50021</c>. The system message of type 21 is the starter message
/// of a thread the run creates from a message of its own channel, since a bot cannot create a group DM; the system message of
/// type 6 is the one the pin of a message creates.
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
            "1.b reads the messages of the thread to find the starter message; if Discord lists none (or none of type 21), 1.c and 3 are inconclusive or deal with another message of the thread, which is a message of the bot only"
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
        scenario.Deviation("a partial rerun (--steps) must include 1.a and 1.b for 1.c and 3, and 4.a and 4.b for 4.c");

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
                    .Status(400)
                    .Code(50021)
                    .Or("50021 as a 403", Expect.Status(403).Code(50021))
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
                    .Or("the system message is refused (50021)", Expect.Status(400).Code(50021))
                    .Or("refused for another reason", Expect.Status(400))
                    .Or("refused for lack of a permission", Expect.Status(403).Code(50013))
            )
            .Observe("error message", "message");

        scenario
            .Step("3.c", "read what the thread still holds")
            .Rest(HttpMethod.Get, $"/channels/{thread}/messages")
            .Query("limit", "10")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("[0]", Json.Absent)
                    .Or(
                        "the starter message is kept, the ordinary message is deleted",
                        Expect.Status(200).WithBody("[0].type", Json.Is(21)).WithBody("[1]", Json.Absent)
                    )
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
            .Expect(Expect.Status(204).Or("refused like the types that are not deletable", Expect.Status(400).Code(50021)));
    }
}
