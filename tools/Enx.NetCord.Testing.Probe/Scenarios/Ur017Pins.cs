using Enx.NetCord.Testing.Probe.Model;
using NetCord.Gateway;

namespace Enx.NetCord.Testing.Probe.Scenarios;

/// <summary>
/// UR-017: pins and typing, idempotence, the order of the facts, the codes. The expectation of a step is the hypothesis of the point
/// (M1-REST-05), which the fake follows; what the point says Discord might do instead is a named alternative. The order of the three
/// dispatches of a pin fixes the translation of M3-03; it is read on a NetCord client behind the capturing transport, in a window
/// that opens before the request and closes after 2 s without a dispatch of the channel.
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
        var bot = scenario.Gateway("bot", GatewayIntents.Guilds | GatewayIntents.GuildMessages);

        scenario.Costs(
            Cost.Quota("messages-create", 253, "5 messages per 5 s per channel: about 4 minutes of waits for the rate limit of the channel")
        );
        scenario.Deviation(
            "0.connect: the procedure's \"bot connected with GUILDS + GUILD_MESSAGES\" is a handle connected by the run, and closed by 9.disconnect"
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
            "4: $CAT is a category created by the run; $FORUM a forum channel created by the run, which needs a Community guild (4.d to 4.f are then inconclusive)"
        );
        scenario.Deviation("5: the query is before=yesterday as the procedure says (hier translated), not a date");

        scenario.Deviation(
            "a partial rerun (--steps) must include 0, which connects the bot: --steps 0,2 and not --steps 2, or the windows of dispatches are inconclusive; 3.c also needs 1.a and 1.d (the system message)"
        );

        scenario.Step("0.connect", "connect the bot (GUILDS, GUILD_MESSAGES)").Connect(bot);

        // Step 1: idempotence.
        scenario
            .Step("1.a", "pin $M for the first time (order of the three dispatches)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Updated(pinned, true), PinsUpdate(), SystemMessage(scenario, pinned))
                    .Or("the system message comes before CHANNEL_PINS_UPDATE", other =>
                        other.InOrder(Updated(pinned, true), SystemMessage(scenario, pinned), PinsUpdate())
                    )
                    .Or("CHANNEL_PINS_UPDATE comes first", other =>
                        other.InOrder(PinsUpdate(), Updated(pinned, true), SystemMessage(scenario, pinned))
                    )
                    .Or("no system message", other => other.InOrder(Updated(pinned, true), PinsUpdate()).Never("MESSAGE_CREATE"))
            );

        scenario
            .Step("1.b", "pin $M again (idempotent, no fact)")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(channel).Never("MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE", "MESSAGE_CREATE"));

        scenario
            .Step("1.c", "unpin a message that was never pinned (idempotent, no fact)")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{spare}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window => window.Scope(channel).Never("MESSAGE_UPDATE", "CHANNEL_PINS_UPDATE", "MESSAGE_CREATE"));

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

        // Step 2: unpin the only pin, then the timestamp of the channel.
        scenario
            .Step("2.a", "unpin the only pin (order of the dispatches)")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/pins/{pinned}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Updated(pinned, false), PinsUpdate())
                    .Never("MESSAGE_CREATE")
                    .Or("CHANNEL_PINS_UPDATE comes first", other => other.InOrder(PinsUpdate(), Updated(pinned, false)))
            );

        scenario
            .Step("2.b", "read the channel: last_pin_timestamp after the last unpin")
            .Rest(HttpMethod.Get, $"/channels/{channel}")
            .Expect(
                Expect
                    .Status(200)
                    .WithBody("last_pin_timestamp", Json.Null)
                    .Or("last_pin_timestamp absent", Expect.Status(200).WithBody("last_pin_timestamp", Json.Absent))
                    .Or("last_pin_timestamp kept", Expect.Status(200).WithBody("last_pin_timestamp", Json.Present))
            )
            .Observe("last_pin_timestamp", "last_pin_timestamp");

        scenario
            .Step("2.c", "pin $M2, which step 2.d will delete")
            .Rest(HttpMethod.Put, $"/channels/{channel}/messages/pins/{spare}")
            .Expect(Expect.Status(204));

        scenario
            .Step("2.d", "delete the pinned message: no CHANNEL_PINS_UPDATE")
            .Rest(HttpMethod.Delete, $"/channels/{channel}/messages/{spare}")
            .Expect(Expect.Status(204))
            .ExpectDispatches(bot, window =>
                window
                    .Scope(channel)
                    .InOrder(Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(spare)))
                    .Never("CHANNEL_PINS_UPDATE")
                    .Or("CHANNEL_PINS_UPDATE after the deletion", other =>
                        other.InOrder(Dispatch.Named("MESSAGE_DELETE").Where("id", Json.Is(spare)), PinsUpdate())
                    )
            );

        // Step 3: the limit, the system messages.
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
                "a message of type 20 only exists once a user ran a slash command: a human gesture (MP-04); the point asks to note whether it is accepted (the fake refuses, 50021)"
            );

        // Step 4: channels that take no pins and no typing.
        scenario
            .Step("4.a", "create $CAT, a category")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur017-category-<run>", "type": 4}""")
            .Capture("id", out var category)
            .Cleanup(HttpMethod.Delete, $"/channels/{category}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(4)));

        scenario
            .Step("4.b", "list the pins of the category")
            .Rest(HttpMethod.Get, $"/channels/{category}/messages/pins")
            .Expect(Expect.Status(400).Code(50024).Or("an empty list", Expect.Status(200)));

        scenario
            .Step("4.c", "trigger typing in the category")
            .Rest(HttpMethod.Post, $"/channels/{category}/typing")
            .Expect(Expect.Status(400).Code(50024).Or("accepted", Expect.Status(204)));

        scenario
            .Step("4.d", "create $FORUM, a forum channel (Community guild)")
            .Rest(HttpMethod.Post, $"/guilds/{g1}/channels")
            .Json($$"""{"name": "probe-ur017-forum-<run>", "type": 15}""")
            .CaptureIfCreated("id", out var forum)
            .Cleanup(HttpMethod.Delete, $"/channels/{forum}")
            .Expect(Expect.Status(201).WithBody("type", Json.Is(15)).Or("guild without the Community feature", Expect.Status(400)));

        scenario
            .Step("4.e", "list the pins of the forum")
            .Rest(HttpMethod.Get, $"/channels/{forum}/messages/pins")
            .Expect(Expect.Status(400).Code(50024).Or("an empty list", Expect.Status(200)));

        scenario
            .Step("4.f", "trigger typing in the forum")
            .Rest(HttpMethod.Post, $"/channels/{forum}/typing")
            .Expect(Expect.Status(400).Code(50024).Or("accepted", Expect.Status(204)));

        // Step 5: the date of `before`.
        scenario
            .Step("5", "list the pins with before=yesterday")
            .Rest(HttpMethod.Get, $"/channels/{channel}/messages/pins")
            .Query("before", "yesterday")
            .Expect(Expect.Status(400).Code(50035).FieldError("before", "DATE_TYPE_PARSE"))
            .Observe("errors tree", "errors");

        scenario.Step("9.disconnect", "close the bot").Disconnect(bot);
    }

    private static DispatchMatcher Updated(Ref message, bool pinned) =>
        Dispatch.Named("MESSAGE_UPDATE").Where("id", Json.Is(message)).Where("pinned", Json.Is(pinned));

    private static DispatchMatcher PinsUpdate() => Dispatch.Named("CHANNEL_PINS_UPDATE").Observing("last_pin_timestamp");

    private static DispatchMatcher SystemMessage(ScenarioBuilder scenario, Ref message) =>
        Dispatch
            .Named("MESSAGE_CREATE")
            .Where("type", Json.Is(6))
            .Where("author.id", Json.Is(scenario.Bot))
            .Where("message_reference.message_id", Json.Is(message));
}
